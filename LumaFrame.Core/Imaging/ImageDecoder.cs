using System.Buffers.Binary;

namespace LumaFrame.Core.Imaging;

/// <summary>A top-down, tightly packed BGRA8888 image in sRGB with straight alpha.</summary>
public sealed record PixelFrame(int Width, int Height, byte[] Bgra);

/// <summary>Dimensions are oriented; a loop count of zero means infinite playback.</summary>
public sealed record ImageMetadata(string Path, string Format, int Width, int Height, long FileBytes,
    int FrameCount, bool Animated, int LoopCount, IReadOnlyDictionary<string, string> Details);

public abstract class ImageDocument : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int[]? _delays;
    private readonly (int Width, int Height)[]? _dimensions;
    private bool _disposed;

    protected ImageDocument(ImageMetadata metadata, int[]? delays = null, (int Width, int Height)[]? dimensions = null)
    {
        Metadata = metadata;
        _delays = delays;
        _dimensions = dimensions;
    }

    public ImageMetadata Metadata { get; }

    /// <summary>Reads a zero-based frame, fitting inside maxEdge without upscaling. Zero requests native size.</summary>
    public PixelFrame ReadFrame(int index, int maxEdge, CancellationToken token = default)
    {
        ValidateIndex(index);
        ArgumentOutOfRangeException.ThrowIfNegative(maxEdge);
        _gate.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var result = ReadFrameCore(index, maxEdge, token);
            token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public int DelayMilliseconds(int index)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        ValidateIndex(index);
        return _delays?[index] ?? 0;
    }

    public virtual (int Width, int Height) FrameDimensions(int index)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        ValidateIndex(index);
        return _dimensions?[index] ?? (Metadata.Width, Metadata.Height);
    }

    protected abstract PixelFrame ReadFrameCore(int index, int maxEdge, CancellationToken token);

    protected virtual void DisposeCore() { }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            if (_disposed)
                return;
            Volatile.Write(ref _disposed, true);
            DisposeCore();
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    private void ValidateIndex(int index)
    {
        if ((uint)index >= (uint)Metadata.FrameCount)
            throw new ArgumentOutOfRangeException(nameof(index));
    }
}

public sealed class ImageDecoder
{
    public static IReadOnlyList<string> Extensions { get; } = Array.AsReadOnly(new[]
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".apng", ".gif", ".webp", ".avif", ".avifs",
        ".heic", ".heif", ".heics", ".heifs", ".hif", ".bmp", ".tif", ".tiff", ".ico", ".svg"
    });

    public ImageDocument Open(string path, CancellationToken token = default)
    {
        using var file = ImageSource.OpenFile(path, token);
        var kind = Detect(file);
        var source = new ImageSource(file, token, snapshot: kind != ImageKind.Svg);
        return kind switch
        {
            ImageKind.Png => (ImageDocument?)ApngDocument.TryOpen(source, file, token) ?? RasterDocument.Open(source, file, kind, token),
            ImageKind.Gif or ImageKind.WebP => SkiaRasterDocument.Open(source, file, kind, token),
            ImageKind.Svg => SvgDocument.Open(source, file, token),
            _ => RasterDocument.Open(source, file, kind, token),
        };
    }

    public PixelFrame Thumbnail(string path, int edge, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(edge);
        using var file = ImageSource.OpenFile(path, token);
        var kind = Detect(file);
        var source = new ImageSource(file, token, snapshot: false);
        // In both PNG and APNG the default IDAT stream is the still preview (possibly a separate poster).
        return kind switch
        {
            ImageKind.Gif or ImageKind.WebP => SkiaRasterDocument.Thumbnail(file, kind, edge, token),
            ImageKind.Svg => SvgThumbnail(source, file, edge, token),
            _ => RasterDocument.Thumbnail(file, kind, edge, token),
        };
    }

    private static PixelFrame SvgThumbnail(ImageSource source, Stream file, int edge, CancellationToken token)
    {
        using var svg = SvgDocument.Open(source, file, token);
        return svg.ReadFrame(0, edge, token);
    }

    private static ImageKind Detect(FileStream file)
    {
        Span<byte> header = stackalloc byte[16];
        int read = file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        file.Position = 0;
        header = header[..read];
        if (header.StartsWith(ApngData.Signature)) return ImageKind.Png;
        if (header.Length >= 3 && header[0] == 0xff && header[1] == 0xd8 && header[2] == 0xff) return ImageKind.Jpeg;
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return ImageKind.Gif;
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8)) return ImageKind.WebP;
        if (header.StartsWith("BM"u8)) return ImageKind.Bmp;
        if (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8) ||
            header.StartsWith("II+\0"u8) || header.StartsWith("MM\0+"u8)) return ImageKind.Tiff;
        if (header.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(header) == 0x0001_0000) return ImageKind.Ico;
        if (header.Length >= 8 && header[4..].StartsWith("ftyp"u8) && IsoImageInfo.Detect(file) is { } iso)
        {
            file.Position = 0;
            return iso;
        }
        if (Path.GetExtension(file.Name).Equals(".svg", StringComparison.OrdinalIgnoreCase)) return ImageKind.Svg;
        if (file.Length == 0)
            throw new InvalidDataException("The image file is empty.");
        throw new NotSupportedException("The file is not a recognized LumaFrame image format.");
    }
}

internal enum ImageKind { Jpeg, Png, Gif, WebP, Avif, Heic, Heif, Bmp, Tiff, Ico, Svg }

internal static class DecodeLimits
{
    internal const int MaxEdge = 32_768;
    internal const int MaxPixels = 96_000_000;
    internal const int MaxAnimationPixels = 32_000_000;
    internal const int MaxFrames = 4_096;
    internal const long MaxFileBytes = 512L * 1024 * 1024;

    internal static void Dimensions(long width, long height, int maxPixels = MaxPixels)
    {
        if (width <= 0 || height <= 0 || width > MaxEdge || height > MaxEdge || width * height > maxPixels)
            throw new InvalidDataException($"Image dimensions {width}×{height} exceed the decoding limit ({maxPixels:N0} pixels, {MaxEdge:N0} per side).");
    }

    internal static void Frames(int count)
    {
        if (count < 1 || count > MaxFrames)
            throw new InvalidDataException($"The image has an invalid frame count or exceeds the {MaxFrames:N0}-frame limit.");
    }

    internal static (int Width, int Height) Fit(int width, int height, int edge)
    {
        if (edge == 0 || Math.Max(width, height) <= edge)
            return (width, height);
        if (width >= height)
            return (edge, Math.Max(1, (int)(((long)height * edge + width / 2) / width)));
        return (Math.Max(1, (int)(((long)width * edge + height / 2) / height)), edge);
    }
}

// Small documents survive rename or recycle without keeping a file handle. Larger files are opened
// only for each read. The stamp prevents offsets or frame indices being reused against a changed file.
internal sealed class ImageSource
{
    private readonly DateTime _lastWriteTime;
    private byte[]? _snapshot;

    internal ImageSource(FileStream file, CancellationToken token, bool snapshot = true)
    {
        Path = file.Name;
        Length = file.Length;
        _lastWriteTime = File.GetLastWriteTimeUtc(file.SafeFileHandle);
        if (!snapshot || Length > 8 * 1024 * 1024)
            return;

        _snapshot = GC.AllocateUninitializedArray<byte>((int)Length);
        for (int i = 0; i < _snapshot.Length; i += 128 * 1024)
        {
            token.ThrowIfCancellationRequested();
            file.ReadExactly(_snapshot.AsSpan(i, Math.Min(128 * 1024, _snapshot.Length - i)));
        }
        file.Position = 0;
    }

    internal string Path { get; }
    internal long Length { get; }
    internal bool HasSnapshot => _snapshot is not null;

    internal static FileStream OpenFile(string path, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        token.ThrowIfCancellationRequested();
        var file = new FileStream(System.IO.Path.GetFullPath(path), FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete);
        try
        {
            if (file.Length > DecodeLimits.MaxFileBytes)
                throw new InvalidDataException("The image file exceeds the 512 MiB input limit.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal Stream Read(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_snapshot is { } bytes)
            return new MemoryStream(bytes, writable: false);

        var file = OpenFile(Path, token);
        try
        {
            if (file.Length != Length || File.GetLastWriteTimeUtc(file.SafeFileHandle) != _lastWriteTime)
                throw new IOException("The image file changed after it was opened. Open it again to reload the image.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal void ReleaseSnapshot() => _snapshot = null;
}

// Codec reads can run through native callbacks. Signal EOF on cancellation and let the
// managed entry point translate it into OperationCanceledException after the callback returns.
internal sealed class DecodeInput(Stream source, CancellationToken token) : Stream
{
    internal CancellationToken Token { get; set; } = token;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Length;
    public override long Position { get => source.Position; set => source.Position = value; }
    public override int Read(byte[] buffer, int offset, int count) => Token.IsCancellationRequested ? 0 : source.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => Token.IsCancellationRequested ? 0 : source.Read(buffer);
    public override long Seek(long offset, SeekOrigin origin) => source.Seek(offset, origin);
    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}