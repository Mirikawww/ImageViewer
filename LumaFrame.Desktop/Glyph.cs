using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace LumaFrame.Desktop;

public sealed class Glyph : TemplatedControl
{
    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Glyph, string>(nameof(Kind), "Image");
    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    private static readonly IReadOnlyDictionary<string, StreamGeometry> Paths = new Dictionary<string, string>
    {
        ["Image"] = "M5 3 H19 Q21 3 21 5 V19 Q21 21 19 21 H5 Q3 21 3 19 V5 Q3 3 5 3 Z M3 17 L8 12 L13 17 L16 14 L21 19 M14.5 8 A1.4 1.4 0 1 0 17.3 8 A1.4 1.4 0 1 0 14.5 8 Z",
        ["Open"] = "M11 3 H5 Q3 3 3 5 V19 Q3 21 5 21 H19 Q21 21 21 19 V12 M3 17 L8 12 L13 17 L16 14 L21 19 M17 3 V9 M14 6 H20",
        ["Folder"] = "M3 7 Q3 5 5 5 H9 L11.2 7.5 H19 Q21 7.5 21 9.5 V18 Q21 20 19 20 H5 Q3 20 3 18 Z",
        ["Recent"] = "M3 12 A9 9 0 1 1 5.6 18.4 M3 6 V12 H9 M12 7 V12 L15.5 14.5",
        ["Left"] = "M15 5 L8 12 L15 19",
        ["Right"] = "M9 5 L16 12 L9 19",
        ["Down"] = "M6 9 L12 15 L18 9",
        ["Rotate"] = "M3 4 V10 H9 M3.9 10 A8.5 8.5 0 1 1 6.2 18.9",
        ["Flip"] = "M12 3 V21 M8.5 5 L3 19 H8.5 Z M15.5 5 L21 19 H15.5 Z",
        ["Play"] = "M8 5 L20 12 L8 19 Z",
        ["Pause"] = "M9 5 V19 M15 5 V19",
        ["Fullscreen"] = "M9 4 H4 V9 M15 4 H20 V9 M20 15 V20 H15 M9 20 H4 V15",
        ["ExitFullscreen"] = "M4 9 H9 V4 M20 9 H15 V4 M20 15 H15 V20 M4 15 H9 V20",
        ["Info"] = "M21 12 A9 9 0 1 1 3 12 A9 9 0 1 1 21 12 Z M12 11 V16.5 M12 7.4 V7.7",
        ["More"] = "M5 12 H5.15 M12 12 H12.15 M19 12 H19.15",
        ["CaptionMinimize"] = "M5 12 H19",
        ["CaptionMaximize"] = "M5 5 H19 V19 H5 Z",
        ["CaptionRestore"] = "M8 7 V4 H20 V16 H17 M4 8 H16 V20 H4 Z",
        ["Close"] = "M6 6 L18 18 M18 6 L6 18",
        ["Film"] = "M4 5 H20 Q21 5 21 6 V18 Q21 19 20 19 H4 Q3 19 3 18 V6 Q3 5 4 5 Z M8 5 V19 M16 5 V19 M3 10 H8 M16 10 H21 M3 14 H8 M16 14 H21",
        ["Plus"] = "M12 5 V19 M5 12 H19",
        ["Minus"] = "M5 12 H19",
        ["Fit"] = "M8 4 H4 V8 M16 4 H20 V8 M20 16 V20 H16 M8 20 H4 V16 M8 8 H16 V16 H8 Z",
        ["Check"] = "M5 12 L9 16 L19 6",
        ["Alert"] = "M12 8 V13 M12 16.1 V16.3 M21 12 A9 9 0 1 1 3 12 A9 9 0 1 1 21 12 Z",
        ["Stack"] = "M12 3 L21 8 L12 13 L3 8 Z M3 12 L12 17 L21 12 M3 16 L12 21 L21 16"
    }.ToDictionary(pair => pair.Key, pair => StreamGeometry.Parse(pair.Value));

    static Glyph()
    {
        AffectsRender<Glyph>(KindProperty, ForegroundProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<Glyph>(false);
        WidthProperty.OverrideDefaultValue<Glyph>(18);
        HeightProperty.OverrideDefaultValue<Glyph>(18);
    }

    public override void Render(DrawingContext context)
    {
        if (!Paths.TryGetValue(Kind, out var geometry)) return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24;
        if (scale <= 0) return;
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation((Bounds.Width - 24 * scale) / 2, (Bounds.Height - 24 * scale) / 2));
        context.DrawGeometry(null, new Pen(Foreground ?? Brushes.White, Kind == "More" ? 2.4 : 1.65,
            lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }
}
