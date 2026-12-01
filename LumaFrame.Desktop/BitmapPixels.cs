using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LumaFrame.Core.Imaging;
using SkiaSharp;

namespace LumaFrame.Desktop;

internal static class BitmapPixels
{
    public static unsafe Bitmap Create(PixelFrame frame)
    {
        var bitmap = new WriteableBitmap(new PixelSize(frame.Width, frame.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        try
        {
            using var buffer = bitmap.Lock();
            var sourceStride = frame.Width * 4;
            var target = (byte*)buffer.Address;
            if (buffer.RowBytes == sourceStride)
            {
                frame.Bgra.AsSpan().CopyTo(new Span<byte>(target, sourceStride * frame.Height));
            }
            else
            {
                for (var row = 0; row < frame.Height; row++)
                    frame.Bgra.AsSpan(row * sourceStride, sourceStride)
                        .CopyTo(new Span<byte>(target + row * buffer.RowBytes, sourceStride));
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    public static unsafe PixelFrame Transform(PixelFrame frame, int quarterTurns, bool flipX, CancellationToken token)
    {
        var turns = (quarterTurns % 4 + 4) % 4;
        if (turns == 0 && !flipX) return frame;
        var width = turns % 2 == 0 ? frame.Width : frame.Height;
        var height = turns % 2 == 0 ? frame.Height : frame.Width;
        var output = new byte[checked(width * height * 4)];
        var source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(frame.Bgra.AsSpan());
        var target = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(output.AsSpan());
        for (var y = 0; y < frame.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < frame.Width; x++)
            {
                var (xx, yy) = turns switch
                {
                    1 => (frame.Height - 1 - y, x),
                    2 => (frame.Width - 1 - x, frame.Height - 1 - y),
                    3 => (y, frame.Width - 1 - x),
                    _ => (x, y)
                };
                if (flipX) xx = width - 1 - xx;
                target[yy * width + xx] = source[y * frame.Width + x];
            }
        }
        return new(width, height, output);
    }

    public static unsafe void Save(PixelFrame frame, string path)
    {
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
            ".webp" => SKEncodedImageFormat.Webp,
            ".png" => SKEncodedImageFormat.Png,
            _ => throw new InvalidDataException("请选择 PNG、JPEG 或 WebP 文件。")
        };
        using var colorSpace = SKColorSpace.CreateSrgb();
        fixed (byte* pixels = frame.Bgra)
        {
            var type = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul, colorSpace);
            using var borrowed = new SKPixmap(type, (IntPtr)pixels, frame.Width * 4);
            using var flatten = format == SKEncodedImageFormat.Jpeg
                ? new SKBitmap(type.WithAlphaType(SKAlphaType.Opaque)) : null;
            if (flatten is not null)
            {
                using var answer = new SKCanvas(flatten);
                using var original = SKImage.FromPixels(borrowed);
                answer.Clear(SKColors.White);
                answer.DrawImage(original, 0, 0, new SKSamplingOptions());
            }
            using var exported = flatten?.PeekPixels();
            using var data = (exported ?? borrowed).Encode(format, format == SKEncodedImageFormat.Jpeg ? 94 : 100)
                ?? throw new InvalidDataException("无法编码到指定的格式。");
            var temp = Path.Combine(Path.GetDirectoryName(path)!, ".lumaframe-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) data.SaveTo(file);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}

internal sealed class DecodedSource(ImageDocument document)
{
    private bool _disposed;
    private readonly object _sync = new();
    public ImageMetadata Metadata { get; } = document.Metadata;

    public Task<PixelFrame> ReadAsync(int index, int edge, CancellationToken token) => Task.Run(() =>
    {
        lock (_sync)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return document.ReadFrame(index, edge, token);
        }
    }, token);

    public int Delay(int index) => document.DelayMilliseconds(index);
    public (int Width, int Height) Dimensions(int index) => document.FrameDimensions(index);

    public void Retire() => _ = Task.Run(() =>
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            document.Dispose();
        }
    });
}


