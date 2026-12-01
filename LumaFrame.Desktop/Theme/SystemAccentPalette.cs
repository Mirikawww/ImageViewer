using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace LumaFrame.Desktop.Theme;

internal static class SystemAccentPalette
{
    public static void Apply(IResourceDictionary resources, Color systemColor)
    {
        var supplied = systemColor.A == 0 ? Color.FromRgb(0, 120, 215) : systemColor;
        var baseAccent = Color.FromRgb(supplied.R, supplied.G, supplied.B);
        ApplyVariant(ThemeVariant.Light, Colors.Black, 0.11);
        ApplyVariant(ThemeVariant.Dark, Colors.White, 0.15);

        void ApplyVariant(ThemeVariant variant, Color contrastExtreme, double tint)
        {
            if (!resources.ThemeDictionaries.TryGetValue(variant, out var theme) ||
                !theme.TryGetResource("Surface", variant, out var background) ||
                background is not ISolidColorBrush surface || theme is not IResourceDictionary palette) return;

            // Keep the Windows hue, adjusting its tone only when the selected text would be hard to read.
            var accent = baseAccent;
            var wash = Blend(surface.Color, accent, tint);
            for (var step = 1; step <= 20 && Contrast(accent, wash) < 4.5; step++)
            {
                accent = Blend(baseAccent, contrastExtreme, step / 20d);
                wash = Blend(surface.Color, accent, tint);
            }
            var whiteText = Contrast(accent, Colors.White) > Contrast(accent, Colors.Black);
            var buttonShade = whiteText ? Colors.Black : Colors.White;
            Update("Accent", accent);
            Update("AccentWash", wash);
            Update("OnAccent", whiteText ? Colors.White : Colors.Black);
            Update("AccentHover", Blend(accent, buttonShade, 0.10));
            Update("AccentPressed", Blend(accent, buttonShade, 0.18));

            void Update(string key, Color color)
            {
                if (!theme.TryGetResource(key, variant, out var resource) ||
                    resource is not ISolidColorBrush existing || existing.Color != color)
                    palette[key] = new SolidColorBrush(color);
            }
        }
    }

    private static Color Blend(Color from, Color to, double amount) => Color.FromRgb(
        BlendChannel(from.R, to.R, amount), BlendChannel(from.G, to.G, amount), BlendChannel(from.B, to.B, amount));

    private static byte BlendChannel(byte from, byte to, double amount) => (byte)Math.Round(from + (to - from) * amount);

    internal static double Contrast(Color a, Color b)
    {
        var aLuminance = Luminance(a);
        var bLuminance = Luminance(b);
        return (Math.Max(aLuminance, bLuminance) + 0.05) / (Math.Min(aLuminance, bLuminance) + 0.05);
    }

    private static double Luminance(Color color) =>
        Linear(color.R) * 0.2126 + Linear(color.G) * 0.7152 + Linear(color.B) * 0.0722;

    private static double Linear(byte channel)
    {
        var srgb = channel / 255d;
        return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
    }
}
