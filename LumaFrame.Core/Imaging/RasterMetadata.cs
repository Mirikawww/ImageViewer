using System.Collections.ObjectModel;
using System.Globalization;
using ImageMagick;

namespace LumaFrame.Core.Imaging;

internal static class RasterMetadata
{
    internal static IReadOnlyDictionary<string, string> Empty { get; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    private static readonly HashSet<string> ExifTags = new(StringComparer.Ordinal)
    {
        "Make", "Model", "LensMake", "LensModel", "DateTimeOriginal", "DateTimeDigitized", "DateTime",
        "OffsetTimeOriginal", "OffsetTimeDigitized", "OffsetTime", "Orientation", "ExposureTime", "FNumber",
        "ISOSpeedRatings", "PhotographicSensitivity", "ISOSpeed", "FocalLength", "FocalLengthIn35mmFilm",
        "ExposureBiasValue", "ExposureProgram", "MeteringMode", "Flash", "WhiteBalance", "ColorSpace",
        "Artist", "Copyright", "Software", "ImageDescription", "GPSLatitude", "GPSLatitudeRef",
        "GPSLongitude", "GPSLongitudeRef", "GPSAltitude", "GPSAltitudeRef",
    };

    internal static IReadOnlyDictionary<string, string> Details(IMagickImage<byte> image) =>
        ReadDetails(image.GetExifProfile, image.GetColorProfile);

    internal static IReadOnlyDictionary<string, string> Details(byte[]? exif, byte[]? icc) =>
        exif is null && icc is null ? Empty : ReadDetails(
            () => exif is null ? null : new ExifProfile(exif),
            () => icc is null ? null : new ColorProfile(icc));

    private static IReadOnlyDictionary<string, string> ReadDetails(Func<IExifProfile?> exifProfile, Func<IColorProfile?> colorProfile)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (exifProfile() is { } exif)
            {
                foreach (var value in exif.Values)
                {
                    string key = value.Tag.ToString();
                    if (!ExifTags.Contains(key)) continue;
                    if (FormatValue(value.GetValue()) is { Length: > 0 } display)
                        values.TryAdd(key, display);
                }
            }
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or FormatException or OverflowException)
        {
            // Invalid optional metadata must not prevent viewing valid pixels.
        }
        try
        {
            if (colorProfile()?.Description is { Length: > 0 } description)
                values["ColorProfile"] = Clean(description);
        }
        catch (Exception ex) when (ex is MagickException or ArgumentException or FormatException)
        {
        }
        return values.Count == 0 ? Empty : new ReadOnlyDictionary<string, string>(values);
    }

    internal static void ConvertToSrgb(IMagickImage<byte> image)
    {
        if (image.ProfileNames.Any(name => name.Equals("icc", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("icm", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (image.TransformColorSpace(ColorProfiles.SRGB))
                    return;
            }
            catch (MagickException)
            {
                // Recover the embedded pixels if the optional profile cannot be interpreted.
            }
            image.RemoveProfile("icc");
            image.RemoveProfile("icm");
        }
        if (image.ColorSpace != ColorSpace.sRGB)
            image.ColorSpace = ColorSpace.sRGB;
    }

    private static string FormatValue(object? value) => value switch
    {
        Array items => Clean(string.Join(", ", items.Cast<object>().Take(8)
            .Select(item => Convert.ToString(item, CultureInfo.InvariantCulture)))),
        _ => Clean(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
    };

    private static string Clean(string value)
    {
        if (value.Length > 2_048)
            value = value[..2_048];
        return new string(value.Where(ch => !char.IsControl(ch) || ch is '\r' or '\n' or '\t').ToArray()).Trim();
    }
}
