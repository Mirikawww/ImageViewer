using System.Runtime.InteropServices;
using SkiaSharp;

namespace LumaFrame.Core.Imaging;

internal sealed class SkiaRasterDocument : ImageDocument
{
    private readonly ImageSource _source;
    private readonly ImageKind _kind;
    private readonly SKEncodedOrigin _origin;
    private readonly SKCodecFrameInfo[] _frames;
    private CodecReader? _memoryCodec;
    private SKBitmap? _canvas;
    private int _canvasIndex = -1;

    private SkiaRasterDocument(ImageSource source, ImageKind kind, SKEncodedOrigin origin, SKCodecFrameInfo[] frames,
        ImageMetadata metadata, int[]? delays, CodecReader? memoryCodec) : base(metadata, delays)
    {
        _source = source;
        _kind = kind;
        _origin = origin;
        _frames = frames;
        _memoryCodec = memoryCodec;
    }

    internal static SkiaRasterDocument Open(ImageSource source, Stream file, ImageKind kind, CancellationToken token)
    {
        bool hasSnapshot = source.HasSnapshot;
        CodecReader? reader = null;
        try
        {
            var details = RasterMetadata.Empty;
            if (kind == ImageKind.WebP)
                details = AnimationHeaders.BoundWebP(file, includeMetadata: true, token);
            else
                AnimationHeaders.BoundGif(file, firstOnly: false, token);
            reader = new CodecReader(hasSnapshot ? source.Read(token) : file, kind, token, ownsSource: hasSnapshot);
            var codec = reader.Codec;
            int count = Math.Max(1, codec.FrameCount);
            DecodeLimits.Frames(count);
            var dimensions = codec.Info;
            bool animated = count > 1;
            if (animated)
                DecodeLimits.Dimensions(dimensions.Width, dimensions.Height, DecodeLimits.MaxAnimationPixels);
            var frames = animated ? codec.FrameInfo : [];
            token.ThrowIfCancellationRequested();
            if (animated && (frames.Length != count || frames.Any(frame => !frame.FullyRecieved)))
                throw new InvalidDataException($"The {RasterDocument.FormatName(kind)} animation contains an incomplete frame.");
            int[]? delays = animated ? frames.Select(frame => Math.Max(0, frame.Duration)).ToArray() : null;
            int loopCount = !animated ? 1 : codec.RepetitionCount < 0 ? 0 : (int)Math.Min((long)codec.RepetitionCount + 1, int.MaxValue);
            var oriented = SkiaPixels.OrientedSize(dimensions.Width, dimensions.Height, codec.EncodedOrigin);
            var metadata = new ImageMetadata(source.Path, RasterDocument.FormatName(kind), oriented.Width, oriented.Height,
                source.Length, count, animated, loopCount, details);
            token.ThrowIfCancellationRequested();
            var retained = animated && hasSnapshot ? reader : null;
            var document = new SkiaRasterDocument(source, kind, codec.EncodedOrigin, frames, metadata, delays, retained);
            if (retained is not null)
            {
                // The retained reader owns only an immutable memory stream.
                retained.Token = default;
                reader = null;
            }
            return document;
        }
        finally
        {
            reader?.Dispose();
        }
    }

    internal static PixelFrame Thumbnail(Stream file, ImageKind kind, int edge, CancellationToken token)
    {
        if (kind == ImageKind.WebP)
            AnimationHeaders.BoundWebP(file, includeMetadata: false, token);
        else
            AnimationHeaders.BoundGif(file, firstOnly: true, token);
        using var reader = new CodecReader(file, kind, token);
        return DecodeStill(reader.Codec, kind, edge, token);
    }

    protected override PixelFrame ReadFrameCore(int index, int maxEdge, CancellationToken token)
    {
        if (_memoryCodec is null && _source.HasSnapshot && Metadata.Animated)
            _memoryCodec = new CodecReader(_source.Read(token), _kind, token, ownsSource: true);

        if (_memoryCodec is { } retained)
        {
            retained.Token = token;
            try
            {
                return Decode(retained.Codec, index, maxEdge, token);
            }
            catch (OperationCanceledException)
            {
                // A partial native stream read must not poison a later frame request.
                retained.Dispose();
                _memoryCodec = null;
                _canvasIndex = -1;
                throw;
            }
            finally
            {
                retained.Token = default;
            }
        }
        using var file = _source.Read(token);
        using var reader = new CodecReader(file, _kind, token);
        return Decode(reader.Codec, index, maxEdge, token);
    }

    private PixelFrame Decode(SKCodec codec, int index, int edge, CancellationToken token)
    {
        if (!Metadata.Animated)
            return DecodeStill(codec, _kind, edge, token);
        if (_canvasIndex != index)
        {
            using var color = SKColorSpace.CreateSrgb();
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, color);
            var canvas = _canvas ??= SkiaPixels.Allocate(info);
            int prior = _canvasIndex != -1 && _canvasIndex == _frames[index].RequiredFrame ? _canvasIndex : -1;
            _canvasIndex = -1;
            ReadPixels(codec, info, canvas, index, prior, _kind, token);
            _canvasIndex = index;
        }
        return SkiaPixels.Export(_canvas!, edge, _origin, token);
    }

    private static PixelFrame DecodeStill(SKCodec codec, ImageKind kind, int edge, CancellationToken token)
    {
        var info = codec.Info;
        var fitted = DecodeLimits.Fit(info.Width, info.Height, edge);
        using var color = SKColorSpace.CreateSrgb();
        // WebP can resample its first image in the decoder. GIF's codec only supports native dimensions.
        if (kind == ImageKind.WebP && (fitted.Width != info.Width || fitted.Height != info.Height))
        {
            var scaled = new SKImageInfo(fitted.Width, fitted.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, color);
            using var compact = SkiaPixels.Allocate(scaled);
            SKCodecResult result = codec.GetPixels(scaled, compact.GetPixels(), compact.RowBytes, new SKCodecOptions(0));
            token.ThrowIfCancellationRequested();
            if (result == SKCodecResult.Success)
                return SkiaPixels.Export(compact, 0, codec.EncodedOrigin, token);
        }
        var full = new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, color);
        using var bitmap = SkiaPixels.Allocate(full);
        ReadPixels(codec, full, bitmap, 0, -1, kind, token);
        return SkiaPixels.Export(bitmap, edge, codec.EncodedOrigin, token);
    }

    private static void ReadPixels(SKCodec codec, SKImageInfo info, SKBitmap bitmap, int index, int prior,
        ImageKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = codec.GetPixels(info, bitmap.GetPixels(), bitmap.RowBytes, new SKCodecOptions(index, prior));
        token.ThrowIfCancellationRequested();
        if (result != SKCodecResult.Success)
            throw new InvalidDataException($"The {RasterDocument.FormatName(kind)} decoder could not read frame {index + 1} ({result}).");
    }

    protected override void DisposeCore()
    {
        _canvas?.Dispose();
        _memoryCodec?.Dispose();
        _memoryCodec = null;
        _source.ReleaseSnapshot();
    }

    private sealed class CodecReader : IDisposable
    {
        private readonly DecodeInput _input;
        private readonly Stream? _ownedSource;

        internal CodecReader(Stream file, ImageKind kind, CancellationToken token, bool ownsSource = false)
        {
            _input = new DecodeInput(file, token);
            _ownedSource = ownsSource ? file : null;
            SKCodec? codec = null;
            try
            {
                token.ThrowIfCancellationRequested();
                file.Position = 0;
                // SKCodec owns the wrapper. The caller owns the file stream.
                codec = SKCodec.Create(_input, out var result);
                token.ThrowIfCancellationRequested();
                if (codec is null)
                    throw new InvalidDataException($"The {RasterDocument.FormatName(kind)} header is invalid ({result}).");
                var expected = kind == ImageKind.Gif ? SKEncodedImageFormat.Gif : SKEncodedImageFormat.Webp;
                if (codec.EncodedFormat != expected)
                    throw new InvalidDataException($"The file is not a valid {RasterDocument.FormatName(kind)} image.");
                DecodeLimits.Dimensions(codec.Info.Width, codec.Info.Height);
                Codec = codec;
            }
            catch
            {
                codec?.Dispose();
                _input.Dispose();
                _ownedSource?.Dispose();
                throw;
            }
        }

        internal SKCodec Codec { get; }
        internal CancellationToken Token { set => _input.Token = value; }
        public void Dispose()
        {
            Codec.Dispose();
            _ownedSource?.Dispose();
        }
    }
}

internal static class SkiaPixels
{
    internal static SKBitmap Allocate(SKImageInfo info)
    {
        var bitmap = new SKBitmap();
        if (bitmap.TryAllocPixels(info))
            return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("The image exceeds the available pixel memory.");
    }

    internal static (int Width, int Height) OrientedSize(int width, int height, SKEncodedOrigin origin) =>
        origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
        ? (height, width) : (width, height);

    internal static PixelFrame Export(SKBitmap bitmap, int edge, SKEncodedOrigin origin, CancellationToken token)
    {
        var size = DecodeLimits.Fit(bitmap.Width, bitmap.Height, edge);
        token.ThrowIfCancellationRequested();
        using var source = bitmap.PeekPixels();
        return Orient(Export(source, size, token), origin, token);
    }

    internal static PixelFrame Scale(byte[] bgra, int width, int height, int edge, CancellationToken token)
    {
        var size = DecodeLimits.Fit(width, height, edge);
        if (size == (width, height))
            return new(width, height, (byte[])bgra.Clone());
        using var color = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul, color);
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, pin.AddrOfPinnedObject(), width * 4);
            return Export(pixmap, size, token);
        }
        finally
        {
            pin.Free();
        }
    }

    private static PixelFrame Export(SKPixmap source, (int Width, int Height) size, CancellationToken token)
    {
        byte[] data = GC.AllocateUninitializedArray<byte>(checked(size.Width * size.Height * 4));
        if (source.Width == size.Width && source.Height == size.Height && source.RowBytes == size.Width * 4 &&
            source.AlphaType == SKAlphaType.Unpremul)
        {
            Marshal.Copy(source.GetPixels(), data, 0, data.Length);
        }
        else
        {
            using var color = SKColorSpace.CreateSrgb();
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, color);
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                using var target = new SKPixmap(info, pin.AddrOfPinnedObject(), info.RowBytes);
                if (!source.ScalePixels(target, new SKSamplingOptions(SKCubicResampler.Mitchell)))
                    throw new InvalidDataException("The image decoder could not resize the pixels.");
            }
            finally
            {
                pin.Free();
            }
        }
        token.ThrowIfCancellationRequested();
        return new(size.Width, size.Height, data);
    }

    private static PixelFrame Orient(PixelFrame input, SKEncodedOrigin origin, CancellationToken token)
    {
        if (origin == SKEncodedOrigin.TopLeft)
            return input;
        var (width, height) = OrientedSize(input.Width, input.Height, origin);
        byte[] data = GC.AllocateUninitializedArray<byte>(input.Bgra.Length);
        var src = MemoryMarshal.Cast<byte, uint>(input.Bgra.AsSpan());
        var dst = MemoryMarshal.Cast<byte, uint>(data.AsSpan());
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                var (sx, sy) = origin switch
                {
                    SKEncodedOrigin.TopRight => (input.Width - 1 - x, y),
                    SKEncodedOrigin.BottomRight => (input.Width - 1 - x, input.Height - 1 - y),
                    SKEncodedOrigin.BottomLeft => (x, input.Height - 1 - y),
                    SKEncodedOrigin.LeftTop => (y, x),
                    SKEncodedOrigin.RightTop => (y, input.Height - 1 - x),
                    SKEncodedOrigin.RightBottom => (input.Width - 1 - y, input.Height - 1 - x),
                    SKEncodedOrigin.LeftBottom => (input.Width - 1 - y, x),
                    _ => (x, y),
                };
                dst[y * width + x] = src[sy * input.Width + sx];
            }
        }
        return new(width, height, data);
    }
}
