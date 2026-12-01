using ImageMagick;

namespace LumaFrame.Core.Imaging;

internal sealed class RasterDocument : ImageDocument
{
    private readonly ImageSource _source;
    private readonly ImageKind _kind;
    private readonly Page[] _pages;
    private readonly int _batchSize;
    private MagickImageCollection? _frameBatch;
    private int _batchStart;
    private bool _batchFailed;

    private RasterDocument(ImageSource source, ImageKind kind, Page[] pages, ImageMetadata metadata, int[]? delays)
        : base(metadata, delays, pages.Select(page => (page.Width, page.Height)).ToArray())
    {
        _source = source;
        _kind = kind;
        _pages = pages;
        if (metadata.Animated)
        {
            long pixelBytesPerFrame = pages.Max(page => (long)page.Width * page.Height * 4);
            _batchSize = (int)Math.Min(pages.Length, Math.Min(64, (64L * 1024 * 1024) / pixelBytesPerFrame));
        }
    }

    internal static RasterDocument Open(ImageSource source, Stream file, ImageKind kind, CancellationToken token)
    {
        using var images = new MagickImageCollection();
        Read(images, file, kind, ping: true, token: token);
        DecodeLimits.Frames(images.Count);
        var pages = new Page[images.Count];
        var delays = new int[pages.Length];
        for (int i = 0; i < pages.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            pages[i] = Page.FromImage(images[i], i);
            delays[i] = Milliseconds(images[i]);
        }
        if (kind == ImageKind.Ico)
            OrderIcons(pages);

        int? isoLoopCount = null;
        if (pages.Length > 1 && kind is ImageKind.Avif or ImageKind.Heic or ImageKind.Heif)
            isoLoopCount = IsoImageInfo.SequenceLoopCount(file, token);
        bool animated = pages.Length > 1 && (isoLoopCount.HasValue ||
            (kind is ImageKind.Avif or ImageKind.Heic or ImageKind.Heif && delays.Any(delay => delay > 0)));
        if (animated)
        {
            foreach (var page in pages)
                DecodeLimits.Dimensions(page.Width, page.Height, DecodeLimits.MaxAnimationPixels);
        }
        int loops = animated ? isoLoopCount ?? 1 : 1;
        var first = pages[0];
        var details = RasterMetadata.Details(images[first.NativeIndex]);
        token.ThrowIfCancellationRequested();
        var metadata = new ImageMetadata(source.Path, FormatName(kind), first.Width, first.Height, source.Length,
            pages.Length, animated, loops, details);
        return new RasterDocument(source, kind, pages, metadata, animated ? delays : null);
    }

    internal static PixelFrame Thumbnail(Stream file, ImageKind kind, int edge, CancellationToken token)
    {
        using var headers = new MagickImageCollection();
        Read(headers, file, kind, ping: true, frame: kind == ImageKind.Ico ? null : 0, token: token);
        var pages = headers.Select((image, index) => Page.FromImage(image, index)).ToArray();
        if (kind == ImageKind.Ico)
            OrderIcons(pages);
        return Decode(file, kind, pages[0], edge, token);
    }

    protected override PixelFrame ReadFrameCore(int index, int maxEdge, CancellationToken token)
    {
        var page = _pages[index];
        if (TryGetBatchFrame(index, token) is { } original)
        {
            using var frame = original.Clone();
            return Export(frame, DecodeLimits.Fit(page.Width, page.Height, maxEdge), orient: true, token);
        }
        using var file = _source.Read(token);
        return Decode(file, _kind, page, maxEdge, token);
    }

    private IMagickImage<byte>? TryGetBatchFrame(int index, CancellationToken token)
    {
        if (_frameBatch is { } cached && index >= _batchStart && index - _batchStart < cached.Count)
            return cached[index - _batchStart];
        if (_batchSize < 2 || _batchFailed || (index == 0 && _frameBatch is null && _pages.Length > 12))
            return null;

        // For inter-frame codecs, requesting just frame N repeatedly decodes frames 0..N each time.
        // Retain one bounded block of native frames for playback, without attaching it to a file handle.
        _frameBatch?.Dispose();
        _frameBatch = null;
        int start = index / _batchSize * _batchSize;
        int count = Math.Min(_pages.Length - start, _batchSize);
        using var file = _source.Read(token);
        var batch = new MagickImageCollection();
        try
        {
            Read(batch, file, _kind, ping: false, token: token, frame: start, frameCount: count);
            if (batch.Count != count)
                throw new InvalidDataException("The image decoder returned an incomplete frame range.");
            _frameBatch = batch;
            _batchStart = start;
            return batch[index - start];
        }
        catch (InvalidDataException)
        {
            // A future frame may be damaged, or the process may have too little memory to cache it.
            // Retry the requested frame alone so it can still be viewed on its own.
            _batchFailed = true;
            return null;
        }
        finally
        {
            if (!ReferenceEquals(_frameBatch, batch))
                batch.Dispose();
        }
    }

    protected override void DisposeCore()
    {
        _frameBatch?.Dispose();
        _frameBatch = null;
        _source.ReleaseSnapshot();
    }

    private static PixelFrame Decode(Stream file, ImageKind kind, Page page, int edge, CancellationToken token)
    {
        var size = DecodeLimits.Fit(page.Width, page.Height, edge);
        using var images = new MagickImageCollection();
        (int Width, int Height)? jpegHint = null;
        if (kind == ImageKind.Jpeg && Math.Max(size.Width, size.Height) * 2 <= Math.Max(page.Width, page.Height))
            jpegHint = page.Transposed ? (size.Height, size.Width) : size;
        Read(images, file, kind, ping: false, frame: page.NativeIndex, jpegHint: jpegHint, token: token);
        return Export(images[0], size, orient: true, token);
    }

    internal static PixelFrame DecodePng(Stream file, int width, int height, CancellationToken token)
    {
        using var images = new MagickImageCollection();
        Read(images, file, ImageKind.Png, ping: false, frame: 0, token: token);
        if (images[0].Width != width || images[0].Height != height)
            throw new InvalidDataException("An APNG frame does not have the declared dimensions.");
        return Export(images[0], (width, height), orient: false, token);
    }

    private static PixelFrame Export(IMagickImage<byte> image, (int Width, int Height) size, bool orient, CancellationToken token)
    {
        DecodeLimits.Dimensions(image.Width, image.Height);
        token.ThrowIfCancellationRequested();
        image.Progress += CancelIfRequested;
        try
        {
            if (orient && image.Orientation is not (Orientation.Undefined or Orientation.TopLeft))
                image.AutoOrient();
            RasterMetadata.ConvertToSrgb(image);
            if (image.Width != size.Width || image.Height != size.Height)
            {
                var geometry = new MagickGeometry((uint)size.Width, (uint)size.Height) { IgnoreAspectRatio = true };
                image.Resize(geometry, FilterType.Lanczos);
            }
            token.ThrowIfCancellationRequested();
            using var pixels = image.GetPixelsUnsafe();
            byte[]? bgra = pixels.ToByteArray(PixelMapping.BGRA);
            token.ThrowIfCancellationRequested();
            if (bgra is null || bgra.Length != checked(size.Width * size.Height * 4))
                throw new InvalidDataException("The decoder returned incomplete image pixels.");
            return new(size.Width, size.Height, bgra);
        }
        catch (MagickException ex)
        {
            token.ThrowIfCancellationRequested();
            throw Failure(image.Format.ToString(), ex);
        }
        finally
        {
            image.Progress -= CancelIfRequested;
        }

        void CancelIfRequested(object? sender, ProgressEventArgs args) => args.Cancel = token.IsCancellationRequested;
    }

    private static void Read(MagickImageCollection images, Stream file, ImageKind kind, bool ping,
        CancellationToken token, int? frame = null, (int Width, int Height)? jpegHint = null, int frameCount = 1)
    {
        _ = NativeLimits.Value;
        token.ThrowIfCancellationRequested();
        file.Position = 0;
        var settings = new MagickReadSettings
        {
            Format = Format(kind),
            FrameIndex = (uint?)frame,
            FrameCount = frame.HasValue ? (uint)frameCount : null,
        };
        if (jpegHint is { } hint)
            settings.SetDefine(MagickFormat.Jpeg, "size", $"{hint.Width}x{hint.Height}");

        using var cancellable = new DecodeInput(file, token);
        Stream input = token.CanBeCanceled ? cancellable : file;
        MagickWarningException? corrupt = null;
        images.Warning += OnWarning;
        try
        {
            if (ping)
                images.Ping(input, settings);
            else
                images.Read(input, settings);
            token.ThrowIfCancellationRequested();
            if (corrupt is not null)
                throw Failure(FormatName(kind), corrupt);
            if (images.Count == 0)
                throw new InvalidDataException($"The {FormatName(kind)} file contains no readable images.");
        }
        catch (MagickException ex)
        {
            token.ThrowIfCancellationRequested();
            throw Failure(FormatName(kind), ex);
        }
        finally
        {
            images.Warning -= OnWarning;
        }

        void OnWarning(object? sender, WarningEventArgs args)
        {
            if (args.Exception is MagickCorruptImageWarningException or MagickResourceLimitWarningException)
                corrupt ??= args.Exception;
        }
    }

    private static InvalidDataException Failure(string format, MagickException ex) => ex is MagickResourceLimitErrorException
        ? new InvalidDataException($"The {format} image exceeds the available decoding resources.", ex)
        : new InvalidDataException($"The {format} image is damaged or uses an unsupported encoding.", ex);

    private static void OrderIcons(Page[] pages) => Array.Sort(pages, (a, b) =>
    {
        int area = (b.Width * b.Height).CompareTo(a.Width * a.Height);
        if (area != 0) return area;
        int bpp = b.Depth.CompareTo(a.Depth);
        return bpp != 0 ? bpp : a.NativeIndex.CompareTo(b.NativeIndex);
    });

    private static int Milliseconds(IMagickImage<byte> image)
    {
        ulong ticks = (ulong)Math.Max(0, image.AnimationTicksPerSecond);
        if (ticks == 0)
            ticks = 100;
        ulong value = ((ulong)image.AnimationDelay * 1000 + ticks / 2) / ticks;
        return (int)Math.Min(value, int.MaxValue);
    }

    private static MagickFormat Format(ImageKind kind) => kind switch
    {
        ImageKind.Jpeg => MagickFormat.Jpeg,
        ImageKind.Png => MagickFormat.Png,
        ImageKind.Avif => MagickFormat.Avif,
        ImageKind.Heic => MagickFormat.Heic,
        ImageKind.Heif => MagickFormat.Heif,
        ImageKind.Bmp => MagickFormat.Bmp,
        ImageKind.Tiff => MagickFormat.Tiff,
        ImageKind.Ico => MagickFormat.Ico,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    internal static string FormatName(ImageKind kind) => kind == ImageKind.WebP ? "WebP" : kind.ToString().ToUpperInvariant();

    private static readonly Lazy<bool> NativeLimits = new(() =>
    {
        // ImageMagick's pixel cache limits are process-wide. Do not spill untrusted decodes to disk.
        ResourceLimits.Width = DecodeLimits.MaxEdge;
        ResourceLimits.Height = DecodeLimits.MaxEdge;
        ResourceLimits.Area = DecodeLimits.MaxPixels;
        ResourceLimits.ListLength = DecodeLimits.MaxFrames;
        ResourceLimits.Memory = 768UL * 1024 * 1024;
        ResourceLimits.Disk = 0;
        ResourceLimits.MaxMemoryRequest = 512UL * 1024 * 1024;
        ResourceLimits.MaxProfileSize = 16UL * 1024 * 1024;
        ResourceLimits.Thread = (ulong)Math.Min(4, Environment.ProcessorCount);
        return true;
    });

    private readonly record struct Page(int NativeIndex, int Width, int Height, bool Transposed, uint Depth)
    {
        internal static Page FromImage(IMagickImage<byte> image, int index)
        {
            DecodeLimits.Dimensions(image.Width, image.Height);
            bool transposed = image.Orientation is Orientation.LeftTop or Orientation.RightTop or
                Orientation.RightBottom or Orientation.LeftBottom;
            uint depth = image.Depth * (image.HasAlpha ? 4U : 3U);
            return transposed
                ? new(index, (int)image.Height, (int)image.Width, true, depth)
                : new(index, (int)image.Width, (int)image.Height, false, depth);
        }
    }
}
