using System.Globalization;
using System.Xml;
using LumaFrame.Core.Imaging;

namespace LumaFrame.Tests;

internal static class Program
{
    private static readonly ImageDecoder Decoder = new();
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    private static readonly Rgba Red = new(200, 40, 10);
    private static readonly Rgba Teal = new(30, 150, 160);
    private static readonly Rgba Gold = new(245, 220, 30);
    private static readonly Rgba TranslucentBlue = new(36, 140, 231, 64);

    public static int Main(string[] args)
    {
        (string Name, Action Run)[] tests =
        [
            ("JPEG progressive EXIF orientation + thumbnail", JpegOrientation),
            ("JPEG linear RGB ICC conversion", JpegIcc),
            ("PNG straight BGRA alpha", PngStraightAlpha),
            ("PNG indexed tRNS", PngIndexedAlpha),
            ("PNG 16-bit grayscale", Png16Bit),
            ("APNG hidden poster, finite plays, blend + disposal", ApngPoster),
            ("APNG included default frame, infinite plays", ApngDefaultFrame),
            ("GIF transparency + restore-previous, finite repeats", GifDisposal),
            ("GIF no loop extension plays once", () => GifLoop("play-once.gif", 1)),
            ("GIF zero repeat count plays indefinitely", () => GifLoop("infinite.gif", 0)),
            ("WebP lossless alpha", WebpLossless),
            ("WebP lossy still", WebpLossy),
            ("WebP local frames, finite plays, blend + disposal", WebpAnimation),
            ("AVIF animated colors, timing and infinite playback", () => AvifSequence("sequence.avif", 0)),
            ("AVIFS finite repeating edit list", () => AvifSequence("finite-sequence.avifs", 3)),
            ("AVIF straight alpha", AvifAlpha),
            ("HEIC still and HEIF extension alias", HeicStill),
            ("BMP 24-bit row order/padding and indexed pixels", Bmp),
            ("TIFF independent pages and straight alpha", TiffPages),
            ("ICO chooses 256px variant after small variants", IconVariants),
            ("SVG fragments, alpha and viewBox-only dimensions", SvgSafe),
            ("SVG rejects executable script element", () => RejectFixture("unsafe-script.svg")),
            ("SVG rejects inline event handlers", () => RejectFixture("unsafe-event.svg")),
            ("SVG rejects remote references", () => RejectFixture("unsafe-external.svg")),
            ("SVG rejects foreignObject", () => RejectFixture("unsafe-foreign-object.svg")),
            ("SVG rejects remote stylesheet imports", () => RejectFixture("unsafe-css-import.svg")),
            ("SVG rejects DTD/internal entities", () => RejectFixture("unsafe-dtd.svg")),
            ("Truncated JPEG is rejected", () => RejectFixture("truncated.jpg")),
            ("Truncated PNG is rejected", () => RejectFixture("truncated.png")),
            ("Invalid AVIF container is rejected", () => RejectFixture("invalid.avif")),
            ("Raster frame and thumbnail dimensions are bounded", BoundedOutput),
            ("Open, ReadFrame and Thumbnail observe cancellation", Cancellation),
            ("Raster, SVG and animation leave image files unlocked", FileUnlock),
        ];

        if (args.Length > 1)
        {
            Console.Error.WriteLine("Usage: LumaFrame.Tests [name filter]");
            return 2;
        }

        var selected = tests.Where(test => args.Length == 0 ||
            test.Name.Contains(args[0], StringComparison.OrdinalIgnoreCase)).ToArray();
        if (selected.Length == 0)
        {
            Console.Error.WriteLine($"No tests match '{args[0]}'.");
            return 2;
        }

        int failures = 0;
        foreach (var (name, run) in selected)
        {
            try
            {
                run();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}\n{error}");
            }
        }

        Console.WriteLine($"{selected.Length - failures}/{selected.Length} passed, {failures} failed.");
        return failures == 0 ? 0 : 1;
    }

    private static void JpegOrientation()
    {
        const string name = "progressive-oriented.jpeg";
        using var image = Open(name);
        Metadata(image, name, 24, 48, 1, false, "JPEG", "JPG");
        var frame = Frame(image, 0, 24, 48);
        Color(frame, 8, 6, new(28, 78, 211), 3);
        Color(frame, 8, 42, new(205, 43, 29), 3);
        var thumbnail = Decoder.Thumbnail(Fixture(name), 16);
        FrameSize(thumbnail, 8, 16);
        Color(thumbnail, 3, 2, new(28, 78, 211), 6);
        Color(thumbnail, 3, 13, new(205, 43, 29), 6);
    }

    private static void JpegIcc()
    {
        const string name = "linear-icc.jpg";
        using var image = Open(name);
        Metadata(image, name, 24, 16, 1, false, "JPEG", "JPG");
        // Source sample (48, 96, 160) is linear RGB. Its sRGB conversion is (120, 165, 208).
        Color(Frame(image, 0, 24, 16), 12, 8, new(120, 165, 208), 3);
        var thumbnail = Decoder.Thumbnail(Fixture(name), 12);
        FrameSize(thumbnail, 12, 8);
        Color(thumbnail, 5, 4, new(120, 165, 208), 3);
    }

    private static void PngStraightAlpha()
    {
        const string name = "straight-alpha.png";
        using var image = Open(name);
        Metadata(image, name, 18, 10, 1, false, "PNG");
        var frame = Frame(image, 0, 18, 10);
        Alpha(frame, 0, 0, 0);
        Color(frame, 4, 4, TranslucentBlue);
        Color(frame, 12, 4, Gold);
    }

    private static void PngIndexedAlpha()
    {
        const string name = "indexed-alpha.png";
        using var image = Open(name);
        Metadata(image, name, 16, 8, 1, false, "PNG");
        var frame = Frame(image, 0, 16, 8);
        Color(frame, 3, 4, Red);
        Color(frame, 12, 4, Teal with { A = 96 });
    }

    private static void Png16Bit()
    {
        const string name = "grayscale16.png";
        using var image = Open(name);
        Metadata(image, name, 11, 9, 1, false, "PNG");
        Color(Frame(image, 0, 11, 9), 5, 4, new(128, 128, 128), 1);
    }

    private static void ApngPoster()
    {
        const string name = "poster-disposal.apng";
        using var image = Open(name);
        Metadata(image, name, 12, 8, 4, true, "APNG", "PNG");
        Timing(image, 2, 70, 110, 170, 230);
        Color(Frame(image, 0, 12, 8), 0, 0, Red);
        var poster = Decoder.Thumbnail(Fixture(name), 6);
        FrameSize(poster, 6, 4);
        Color(poster, 3, 2, Gold);

        // Exercise a backward seek too: frame 3 can be decoded before frames 1 and 2.
        var cleared = Frame(image, 3, 12, 8);
        Alpha(cleared, 5, 2, 0);
        Color(cleared, 2, 2, Red);
        Color(cleared, 9, 5, new(10, 150, 100));

        var composited = Frame(image, 1, 12, 8);
        BlendedColor(composited, 2, 2, new(100, 70, 125), new(146, 77, 177));
        Color(composited, 0, 0, Red);

        var sourceReplacement = Frame(image, 2, 12, 8);
        Color(sourceReplacement, 2, 2, Red);
        Color(sourceReplacement, 5, 2, new(40, 210, 80, 128));
    }

    private static void ApngDefaultFrame()
    {
        const string name = "first-frame.png";
        using var image = Open(name);
        Metadata(image, name, 12, 8, 3, true, "APNG", "PNG");
        Timing(image, 0, 60, 120, 180);
        Color(Frame(image, 0, 12, 8), 3, 3, Red);
        Color(Frame(image, 1, 12, 8), 3, 3, Teal);
        Color(Frame(image, 2, 12, 8), 3, 3, Gold);
    }

    private static void GifDisposal()
    {
        const string name = "disposal.gif";
        using var image = Open(name);
        Metadata(image, name, 12, 8, 3, true, "GIF");
        // The Netscape extension encodes two repeats after the first play.
        Timing(image, 3, 80, 140, 210);
        var first = Frame(image, 0, 12, 8);
        Color(first, 3, 3, Red);
        Alpha(first, 9, 3, 0);
        var overlay = Frame(image, 1, 12, 8);
        Color(overlay, 3, 3, Teal);
        Color(overlay, 1, 3, Red);
        Alpha(overlay, 9, 3, 0);
        var restored = Frame(image, 2, 12, 8);
        Color(restored, 3, 3, Red);
        Color(restored, 9, 3, Gold);
        Alpha(restored, 6, 3, 0);
        Color(Frame(image, 1, 12, 8), 3, 3, Teal);
    }

    private static void GifLoop(string name, int plays)
    {
        using var image = Open(name);
        Metadata(image, name, 12, 8, 3, true, "GIF");
        Timing(image, plays, 80, 140, 210);
    }

    private static void WebpLossless()
    {
        const string name = "lossless.webp";
        using var image = Open(name);
        Metadata(image, name, 18, 10, 1, false, "WebP");
        var frame = Frame(image, 0, 18, 10);
        Alpha(frame, 0, 0, 0);
        Color(frame, 4, 4, TranslucentBlue);
        Color(frame, 12, 4, Gold);
    }

    private static void WebpLossy()
    {
        const string name = "lossy.webp";
        using var image = Open(name);
        Metadata(image, name, 40, 32, 1, false, "WebP");
        Color(Frame(image, 0, 40, 32), 10, 16, new(174, 63, 193), 4);
    }

    private static void WebpAnimation()
    {
        const string name = "partial.webp";
        using var image = Open(name);
        Metadata(image, name, 12, 8, 3, true, "WebP");
        Timing(image, 3, 90, 110, 170);
        Rgba background = new(46, 89, 149);
        Color(Frame(image, 0, 12, 8), 3, 3, background);
        var blended = Frame(image, 1, 12, 8);
        BlendedColor(blended, 3, 3, new(138, 64, 79), new(172, 70, 108));
        Color(blended, 1, 1, background);
        var cleared = Frame(image, 2, 12, 8);
        Color(cleared, 3, 3, new(75, 150, 220, 128));
        Alpha(cleared, 5, 3, 0);
        Color(cleared, 1, 1, background);
        Color(Frame(image, 0, 12, 8), 3, 3, background);
    }

    private static void AvifSequence(string name, int plays)
    {
        using var image = Open(name);
        Metadata(image, name, 40, 32, 3, true, "AVIF");
        Timing(image, plays, 80, 130, 210);
        Color(Frame(image, 0, 40, 32), 20, 16, Red, 5);
        Color(Frame(image, 2, 40, 32), 20, 16, Gold, 5);
        Color(Frame(image, 1, 40, 32), 20, 16, Teal, 5);
    }

    private static void AvifAlpha()
    {
        const string name = "alpha.avif";
        using var image = Open(name);
        Metadata(image, name, 18, 10, 1, false, "AVIF");
        var frame = Frame(image, 0, 18, 10);
        Alpha(frame, 0, 0, 0);
        Color(frame, 5, 5, TranslucentBlue, 5);
        Color(frame, 12, 4, Gold, 5);
    }

    private static void HeicStill()
    {
        const string name = "two-colors.heic";
        using (var image = Open(name))
        {
            Metadata(image, name, 48, 32, 1, false, "HEIC", "HEIF");
            VerifyHeicColors(image);
        }

        WithCopy(name, "same-image.heif", path =>
        {
            using var alias = Decoder.Open(path);
            MetadataAt(alias, path, 48, 32, 1, false, "HEIC", "HEIF");
            VerifyHeicColors(alias);
        });
    }

    private static void VerifyHeicColors(ImageDocument image)
    {
        var frame = Frame(image, 0, 48, 32);
        Color(frame, 10, 16, new(45, 105, 190), 6);
        Color(frame, 38, 16, new(186, 69, 40), 6);
    }

    private static void Bmp()
    {
        const string rgb = "rows-24bit.bmp";
        using var image = Open(rgb);
        Metadata(image, rgb, 19, 13, 1, false, "BMP", "BMP3", "DIB");
        var frame = Frame(image, 0, 19, 13);
        Color(frame, 0, 0, Red);
        Color(frame, 18, 12, Gold);

        const string palette = "indexed.bmp";
        using var indexed = Open(palette);
        Metadata(indexed, palette, 16, 8, 1, false, "BMP", "BMP3", "DIB");
        var indexedFrame = Frame(indexed, 0, 16, 8);
        Color(indexedFrame, 3, 4, Red);
        Color(indexedFrame, 12, 4, Teal);
    }

    private static void TiffPages()
    {
        const string name = "different-pages.tiff";
        using var image = Open(name);
        Metadata(image, name, 40, 28, 3, false, "TIFF", "TIF");
        Color(Frame(image, 0, 40, 28), 20, 14, Red);
        Color(Frame(image, 2, 31, 21), 15, 10, Teal);
        Color(Frame(image, 1, 23, 17), 11, 8, TranslucentBlue);
    }

    private static void IconVariants()
    {
        const string name = "small-first.ico";
        using var image = Open(name);
        int variants = image.Metadata.FrameCount;
        if (variants is not (1 or 3))
            throw new AssertionFailure($"Expected the default icon alone or all three variants. Actual {variants} variants.");
        Metadata(image, name, 256, 256, variants, false, "ICO", "ICON");
        Color(Frame(image, 0, 256, 256), 128, 128, Teal);
        if (variants > 1)
        {
            var sizes = new HashSet<int>();
            for (int index = 1; index < variants; index++)
            {
                var variant = image.ReadFrame(index, 0);
                int edge = variant.Width;
                if (edge is not (16 or 32) || !sizes.Add(edge))
                    throw new AssertionFailure($"Unexpected icon variant {index}: {edge}px.");
                FrameSize(variant, edge, edge);
                Color(variant, edge / 2, edge / 2, edge == 16 ? Red : Gold);
            }
        }
        var thumbnail = Decoder.Thumbnail(Fixture(name), 128);
        FrameSize(thumbnail, 128, 128);
        Color(thumbnail, 64, 64, Teal);
    }

    private static void SvgSafe()
    {
        const string name = "shapes.svg";
        using var image = Open(name);
        Metadata(image, name, 42, 26, 1, false, "SVG");
        var frame = Frame(image, 0, 42, 26);
        Alpha(frame, 0, 0, 0);
        Color(frame, 8, 8, new(48, 130, 208, 128), 2);
        Color(frame, 28, 8, new(208, 96, 32));
        FrameSize(Decoder.Thumbnail(Fixture(name), 21), 21, 13);

        const string viewBoxName = "viewbox.svg";
        using var viewBox = Open(viewBoxName);
        Metadata(viewBox, viewBoxName, 36, 20, 1, false, "SVG");
        Color(Frame(viewBox, 0, 36, 20), 18, 10, new(33, 135, 85));
    }

    private static void RejectFixture(string name)
    {
        string path = Fixture(name);
        try
        {
            using var image = Decoder.Open(path);
            image.ReadFrame(0, 64);
        }
        catch (Exception error) when (IsImageRejection(error))
        {
            return;
        }

        throw new AssertionFailure($"Invalid or unsafe image '{name}' decoded successfully.");
    }

    private static bool IsImageRejection(Exception error) => error is InvalidDataException or
        NotSupportedException or FormatException or XmlException or ArgumentException or System.Security.SecurityException ||
        error.InnerException is { } cause && IsImageRejection(cause);

    private static void BoundedOutput()
    {
        const string name = "large-landscape.png";
        using var image = Open(name);
        Metadata(image, name, 1536, 1024, 1, false, "PNG");
        Rgba blue = new(24, 108, 178);
        Color(Frame(image, 0, 1536, 1024), 768, 512, blue);
        var scaled = image.ReadFrame(0, 300);
        FrameSize(scaled, 300, 200);
        Color(scaled, 150, 100, blue);
        FrameSize(image.ReadFrame(0, 1), 1, 1);
        FrameSize(image.ReadFrame(0, 2048), 1536, 1024);
        var thumbnail = Decoder.Thumbnail(Fixture(name), 96);
        FrameSize(thumbnail, 96, 64);
        Color(thumbnail, 40, 24, blue);
    }

    private static void Cancellation()
    {
        const string name = "large-landscape.png";
        string path = Fixture(name);
        using var image = Decoder.Open(path);
        var initial = image.ReadFrame(0, 96);
        FrameSize(initial, 96, 64);
        using var source = new CancellationTokenSource();
        source.Cancel();

        Canceled(() => Decoder.Open(path, source.Token).Dispose(), "Open");
        Canceled(() => image.ReadFrame(0, 96, source.Token), "ReadFrame");
        Canceled(() => Decoder.Thumbnail(path, 96, source.Token), "Thumbnail");
        Color(image.ReadFrame(0, 96), 40, 24, new(24, 108, 178));
    }

    private static void Canceled(Action action, string operation)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        throw new AssertionFailure($"{operation} completed with a cancelled token.");
    }

    private static void FileUnlock()
    {
        foreach (var name in new[] { "straight-alpha.png", "shapes.svg", "partial.webp", "two-colors.heic", "sequence.avif" })
        {
            WithCopy(name, $"图片 样本-{name}", path =>
            {
                long bytes = new FileInfo(path).Length;
                using (var image = Decoder.Open(path))
                {
                    Equal(path, image.Metadata.Path, "Unicode path");
                    ExclusiveOpen(path, bytes);
                    image.ReadFrame(0, 0);
                    ExclusiveOpen(path, bytes);
                }

                Decoder.Thumbnail(path, 8);
                ExclusiveOpen(path, bytes);
                // Rename and reopen the original image bytes under a different filename.
                string moved = Path.Combine(Path.GetDirectoryName(path)!, $"renamed-{Path.GetFileName(path)}");
                File.Move(path, moved);
                using var renamed = Decoder.Open(moved);
                renamed.ReadFrame(0, 0);
            });
        }
    }

    private static void ExclusiveOpen(string path, long expectedBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Equal(expectedBytes, stream.Length, "File preserved and opened exclusively");
    }

    private static void WithCopy(string fixture, string fileName, Action<string> action)
    {
        string tempRoot = Environment.GetEnvironmentVariable("LUMAFRAME_TEST_TEMP") ?? Path.GetTempPath();
        Directory.CreateDirectory(tempRoot);
        var dir = Directory.CreateDirectory(Path.Combine(tempRoot, $"LumaFrame.Tests-{Guid.NewGuid():N}"));
        try
        {
            string path = Path.Combine(dir.FullName, fileName);
            File.Copy(Fixture(fixture), path);
            action(path);
        }
        finally
        {
            // This run owns the files created directly inside its freshly made directory.
            foreach (var file in dir.EnumerateFiles())
                file.Delete();
            dir.Delete();
        }
    }

    private static string Fixture(string name)
    {
        string path = Path.Combine(Fixtures, name);
        if (!File.Exists(path))
            throw new AssertionFailure($"Fixture file is missing at '{path}'.");
        return path;
    }

    private static ImageDocument Open(string name) => Decoder.Open(Fixture(name));

    private static void Metadata(ImageDocument image, string name, int width, int height,
        int frameCount, bool animated, params string[] formats) =>
        MetadataAt(image, Fixture(name), width, height, frameCount, animated, formats);

    private static void MetadataAt(ImageDocument image, string path, int width, int height,
        int frameCount, bool animated, params string[] formats)
    {
        var metadata = image.Metadata;
        Equal(Path.GetFullPath(path), metadata.Path, "Metadata path");
        Equal(new FileInfo(path).Length, metadata.FileBytes, "Metadata encoded length");
        Equal((width, height), (metadata.Width, metadata.Height), "Metadata size");
        Equal(frameCount, metadata.FrameCount, "Metadata frame count");
        Equal(animated, metadata.Animated, "Metadata animation flag");
        if (!formats.Contains(metadata.Format, StringComparer.OrdinalIgnoreCase))
            throw new AssertionFailure($"Expected format {string.Join(" or ", formats)}. Actual '{metadata.Format}'.");
        if (metadata.Details is null)
            throw new AssertionFailure("Metadata details must be a readable dictionary.");
        _ = metadata.Details.Count;
    }

    private static void Timing(ImageDocument image, int plays, params int[] delays)
    {
        Equal(plays, image.Metadata.LoopCount, "Total play count (0 denotes infinite)");
        for (int index = 0; index < delays.Length; index++)
            Equal(delays[index], image.DelayMilliseconds(index), $"Delay of frame {index} in milliseconds");
    }

    private static PixelFrame Frame(ImageDocument image, int index, int width, int height)
    {
        var frame = image.ReadFrame(index, 0);
        FrameSize(frame, width, height);
        return frame;
    }

    private static void FrameSize(PixelFrame frame, int width, int height)
    {
        Equal((width, height), (frame.Width, frame.Height), "Decoded size");
        Equal(checked(width * height * 4), frame.Bgra.Length, "Tightly packed BGRA buffer length");
    }

    private static void Color(PixelFrame frame, int x, int y, Rgba expected, int rgbTolerance = 0)
    {
        Rgba actual = Pixel(frame, x, y);
        if (!Matches(actual, expected, rgbTolerance))
        {
            throw new AssertionFailure(FormattableString.Invariant(
                $"Pixel RGBA ({x}, {y}) expected {expected} (RGB tolerance {rgbTolerance}). Actual {actual}."));
        }
    }

    private static void BlendedColor(PixelFrame frame, int x, int y, Rgba componentBlend, Rgba linearLightBlend)
    {
        // Both the reference decoders' component blend and linear-light composition are
        // valid display choices here. Require the expected opacity and the chosen blend color.
        Rgba actual = Pixel(frame, x, y);
        if (!Matches(actual, componentBlend, 1) && !Matches(actual, linearLightBlend, 1))
            throw new AssertionFailure($"Blended pixel RGBA ({x}, {y}) expected {componentBlend} or {linearLightBlend}. Actual {actual}.");
    }

    private static bool Matches(Rgba actual, Rgba expected, int tolerance) => actual.A == expected.A &&
        Math.Abs(actual.R - expected.R) <= tolerance && Math.Abs(actual.G - expected.G) <= tolerance &&
        Math.Abs(actual.B - expected.B) <= tolerance;

    private static void Alpha(PixelFrame frame, int x, int y, byte expected) =>
        Equal(expected, Pixel(frame, x, y).A, $"Alpha at ({x}, {y})");

    private static Rgba Pixel(PixelFrame frame, int x, int y)
    {
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height)
            throw new AssertionFailure($"Pixel ({x}, {y}) is outside {frame.Width}×{frame.Height}.");
        int offset = checked((y * frame.Width + x) * 4);
        byte[] bytes = frame.Bgra;
        return new Rgba(bytes[offset + 2], bytes[offset + 1], bytes[offset], bytes[offset + 3]);
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertionFailure($"{label}. Expected {expected}. Actual {actual}.");
    }

    private readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"({R}, {G}, {B}, {A})");
    }

    private sealed class AssertionFailure(string message) : Exception(message);
}
