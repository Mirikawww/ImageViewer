using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml;
using SkiaSharp;
using Svg.Skia;

namespace LumaFrame.Core.Imaging;

internal sealed partial class SvgDocument : ImageDocument
{
    private const int MaxSvgBytes = 8 * 1024 * 1024;
    private const int MaxSvgPixels = 32_000_000;
    private const string Namespace = "http://www.w3.org/2000/svg";
    private readonly SKSvg _drawing;

    private SvgDocument(SKSvg drawing, ImageMetadata metadata) : base(metadata) => _drawing = drawing;

    internal static SvgDocument Open(ImageSource source, Stream file, CancellationToken token)
    {
        if (source.Length > MaxSvgBytes)
            throw new InvalidDataException("The SVG exceeds the 8 MiB document limit.");

        var drawing = new SKSvg();
        drawing.Settings.EnableJavaScript = false;
        drawing.Settings.EnableExternalJavaScript = false;
        try
        {
            Validate(file, token);
            _ = OfflineResolvers.Value;
            file.Position = 0;
            using var reader = SafeReader(file);
            var picture = drawing.Load(reader) ?? throw new InvalidDataException("The SVG could not be rendered.");
            var bounds = picture.CullRect;
            if (!float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) ||
                bounds.Width <= 0 || bounds.Height <= 0 || bounds.Width > DecodeLimits.MaxEdge || bounds.Height > DecodeLimits.MaxEdge)
                throw new InvalidDataException("The SVG viewport has invalid or excessive dimensions.");
            int width = (int)Math.Ceiling(bounds.Width);
            int height = (int)Math.Ceiling(bounds.Height);
            DecodeLimits.Dimensions(width, height, MaxSvgPixels);
            token.ThrowIfCancellationRequested();
            source.ReleaseSnapshot();
            return new SvgDocument(drawing, new ImageMetadata(source.Path, "SVG", width, height,
                source.Length, 1, false, 1, RasterMetadata.Empty));
        }
        catch (Exception ex)
        {
            drawing.Dispose();
            token.ThrowIfCancellationRequested();
            if (ex is XmlException or FormatException or ArgumentException or InvalidOperationException)
                throw new InvalidDataException("The SVG contains invalid or unsupported markup.", ex);
            throw;
        }
    }

    protected override PixelFrame ReadFrameCore(int index, int maxEdge, CancellationToken token)
    {
        var size = DecodeLimits.Fit(Metadata.Width, Metadata.Height, maxEdge);
        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul, srgb);
        using var surface = SKSurface.Create(info) ?? throw new InvalidDataException("The SVG exceeds the available pixel memory.");
        var picture = _drawing.Picture ?? throw new InvalidDataException("The SVG drawing is unavailable.");
        var bounds = picture.CullRect;
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(size.Width / bounds.Width, size.Height / bounds.Height);
        surface.Canvas.Translate(-bounds.Left, -bounds.Top);
        surface.Canvas.DrawPicture(picture);
        token.ThrowIfCancellationRequested();

        var data = GC.AllocateUninitializedArray<byte>(checked(info.RowBytes * size.Height));
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            if (!surface.ReadPixels(info.WithAlphaType(SKAlphaType.Unpremul), pin.AddrOfPinnedObject(), info.RowBytes, 0, 0))
                throw new InvalidDataException("The SVG pixels could not be read.");
        }
        finally
        {
            pin.Free();
        }
        return new(size.Width, size.Height, data);
    }

    protected override void DisposeCore() => _drawing.Dispose();

    private static XmlReader SafeReader(Stream input) => XmlReader.Create(input, new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxSvgBytes,
        MaxCharactersFromEntities = 256,
        IgnoreComments = true,
        CloseInput = false,
    });

    private static void Validate(Stream input, CancellationToken token)
    {
        input.Position = 0;
        using var reader = SafeReader(input);
        bool hasRoot = false;
        int nodes = 0;
        int styleDepth = -1;
        System.Text.StringBuilder? css = null;
        long embeddedPixels = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (++nodes > 150_000 || reader.Depth > 128 || reader.AttributeCount > 128)
                throw Unsafe("the document is too complex");
            switch (reader.NodeType)
            {
                case XmlNodeType.ProcessingInstruction:
                    throw Unsafe("processing instructions are disabled");
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when css is not null:
                    css.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when reader.Depth == styleDepth:
                    ValidateCss(css!.ToString());
                    css = null;
                    styleDepth = -1;
                    break;
                case XmlNodeType.Element:
                    string element = reader.LocalName;
                    if (!hasRoot)
                    {
                        if (element != "svg" || (reader.NamespaceURI.Length != 0 && reader.NamespaceURI != Namespace))
                            throw Unsafe("the root element is not SVG");
                        hasRoot = true;
                    }
                    if (element.Equals("script", StringComparison.OrdinalIgnoreCase) ||
                        element.Equals("foreignObject", StringComparison.OrdinalIgnoreCase) ||
                        element.Equals("link", StringComparison.OrdinalIgnoreCase))
                        throw Unsafe($"<{element}> is disabled");
                    if (css is not null)
                        throw Unsafe("elements inside a stylesheet are disabled");
                    if (element.Equals("style", StringComparison.OrdinalIgnoreCase) && !reader.IsEmptyElement)
                    {
                        styleDepth = reader.Depth;
                        css = new System.Text.StringBuilder();
                    }
                    while (reader.MoveToNextAttribute())
                    {
                        if (reader.NamespaceURI == "http://www.w3.org/2000/xmlns/")
                            continue;
                        string name = reader.LocalName;
                        string value = reader.Value;
                        if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                            name.Equals("base", StringComparison.OrdinalIgnoreCase))
                            throw Unsafe($"attribute '{name}' is disabled");
                        if (name.Equals("href", StringComparison.OrdinalIgnoreCase) || name.Equals("src", StringComparison.OrdinalIgnoreCase))
                        {
                            var reference = value.AsSpan().Trim();
                            if (reference.IsEmpty || Fragment(reference))
                                continue;
                            if (!(element is "image" or "feImage") || !reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                                throw Unsafe("external references are disabled");
                            embeddedPixels += ValidateEmbeddedImage(reference, token);
                            if (embeddedPixels > 24_000_000)
                                throw Unsafe("embedded raster images exceed the pixel limit");
                            continue;
                        }
                        // SMIL must not be allowed to replace a checked URI with an unchecked value.
                        if (name.Equals("attributeName", StringComparison.OrdinalIgnoreCase) && IsReferenceAttribute(value))
                            throw Unsafe("animated resource references are disabled");
                        if (name.Equals("style", StringComparison.OrdinalIgnoreCase) || value.Contains('(') ||
                            value.Contains('@') || value.Contains('\\'))
                            ValidateCss(value);
                    }
                    reader.MoveToElement();
                    break;
            }
        }
        if (!hasRoot)
            throw Unsafe("there is no SVG root element");
    }

    private static bool IsReferenceAttribute(string value)
    {
        var name = value.AsSpan().Trim();
        name = name[(name.LastIndexOf(':') + 1)..];
        return name.Equals("href", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("src", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("base", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Fragment(ReadOnlySpan<char> reference) => reference.Length > 1 && reference[0] == '#' &&
        reference[1..].IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.:%".AsSpan()) < 0;

    private static void ValidateCss(string value)
    {
        if (value.Contains('\\'))
            throw Unsafe("CSS escapes are disabled");
        if (value.Contains("/*", StringComparison.Ordinal))
            value = CssComments().Replace(value, string.Empty);
        if (value.Contains("@import", StringComparison.OrdinalIgnoreCase))
            throw Unsafe("external style imports are disabled");
        int index = 0;
        while ((index = value.IndexOf("url", index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            index += 3;
            int start = index;
            while (start < value.Length && char.IsWhiteSpace(value[start])) start++;
            if (start >= value.Length || value[start] != '(') continue;
            int end = value.IndexOf(')', start + 1);
            if (end < 0)
                throw Unsafe("a CSS URL is invalid");
            var reference = value.AsSpan(start + 1, end - start - 1).Trim();
            if (reference.Length >= 2 && reference[0] is '\'' or '"' && reference[0] == reference[^1])
                reference = reference[1..^1].Trim();
            if (!Fragment(reference))
                throw Unsafe("external CSS URLs are disabled");
            index = end + 1;
        }
    }

    private static long ValidateEmbeddedImage(ReadOnlySpan<char> reference, CancellationToken token)
    {
        int comma = reference.IndexOf(',');
        if (comma < 0 || comma > 40 || reference.Length - comma > 3 * 1024 * 1024)
            throw Unsafe("an embedded raster image exceeds its data limit or is malformed");
        var mediaType = reference[..comma];
        var expected = mediaType switch
        {
            _ when mediaType.Equals("data:image/png;base64", StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Png,
            _ when mediaType.Equals("data:image/jpeg;base64", StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Jpeg,
            _ when mediaType.Equals("data:image/gif;base64", StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Gif,
            _ when mediaType.Equals("data:image/webp;base64", StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Webp,
            _ => throw Unsafe("only embedded PNG, JPEG, GIF, and WebP raster images are supported"),
        };
        var encoded = reference[(comma + 1)..];
        byte[] data = GC.AllocateUninitializedArray<byte>(encoded.Length / 4 * 3 + 3);
        if (!Convert.TryFromBase64Chars(encoded, data, out int length))
            throw Unsafe("embedded image data is invalid base64");
        using var memory = new MemoryStream(data, 0, length, writable: false);
        using var codec = SKCodec.Create(memory);
        if (codec is null || codec.EncodedFormat != expected)
            throw Unsafe("embedded image bytes do not match the declared raster format");
        token.ThrowIfCancellationRequested();
        DecodeLimits.Dimensions(codec.Info.Width, codec.Info.Height, 8_000_000);
        return (long)codec.Info.Width * codec.Info.Height;
    }

    private static InvalidDataException Unsafe(string reason) => new($"Invalid or unsafe SVG: {reason}.");

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex CssComments();

    private static readonly Lazy<bool> OfflineResolvers = new(() =>
    {
        // Defense in depth for runtime paths that resolve resources after parsing.
        SKSvg.CacheOriginalStream = false;
        Svg.SvgDocument.DisableDtdProcessing = true;
        Svg.SvgDocument.ResolveExternalXmlEntites = Svg.ExternalType.None;
        Svg.SvgDocument.ResolveExternalImages = Svg.ExternalType.None;
        Svg.SvgDocument.ResolveExternalElements = Svg.ExternalType.None;
        return true;
    });
}
