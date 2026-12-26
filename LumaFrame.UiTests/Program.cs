using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using LumaFrame.Desktop;
using LumaFrame.Desktop.Controls;
using LumaFrame.Core.Imaging;
using LumaFrame.Desktop.Theme;

if (args.Length is < 1 or > 3) throw new ArgumentException("Supply fixtures, optional screenshot directory and preview image directory.");
var fixtures = Path.GetFullPath(args[0]);
var output = args.Length > 1 ? Path.GetFullPath(args[1]) : null;
var photos = args.Length > 2 ? Path.GetFullPath(args[2]) : null;
if (output is not null) Directory.CreateDirectory(output);
var scratch = Path.Combine(Path.GetTempPath(), "LumaFrame.UiTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
var settings = new PreferencesStore(Path.Combine(scratch, "settings.json"));
using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
session.Dispatch<int>(async () =>
{
    var window = new MainWindow(settings, []);
    window.Show();
    try
    {
        var app = Application.Current!;
        var colors = (TestPlatformColors)app.PlatformSettings!;
        var button = window.FindControl<Button>("EmptyOpenButton")!;
        Assert(window.ActualThemeVariant == ThemeVariant.Dark, "follows initial Windows dark mode");
        var darkBlue = ((ISolidColorBrush)button.Background!).Color;
        Assert(darkBlue.B > darkBlue.R && darkBlue.B > darkBlue.G, "button reflects Windows blue accent");
        colors.Set(PlatformThemeVariant.Dark, Color.FromRgb(189, 56, 175));
        await WaitFor(() => ((ISolidColorBrush)button.Background!).Color is var color && color.R > color.G && color.B > color.G && color != darkBlue,
            "existing button updates when Windows accent changes");
        colors.Set(PlatformThemeVariant.Light, Color.FromRgb(189, 56, 175));
        await WaitFor(() => window.ActualThemeVariant == ThemeVariant.Light, "existing window updates when Windows mode changes");
        colors.Set(PlatformThemeVariant.Dark, Color.FromRgb(0, 120, 215));
        await WaitFor(() => window.ActualThemeVariant == ThemeVariant.Dark && ((ISolidColorBrush)button.Background!).Color == darkBlue,
            "Windows dark mode and accent both restore");
        var stage = window.FindControl<Border>("Stage")!;
        var shell = window.FindControl<Grid>("ViewerShell")!;
        Assert(!shell.Classes.Contains("mica") && ((ISolidColorBrush)stage.Background!).Color.A == 255,
            "without native Mica the image stage is opaque");
        Assert(PaletteHasContrast(app), "system accent preserves text contrast in both variants, including extremes");
        colors.Set(PlatformThemeVariant.Dark, Color.FromRgb(0, 120, 215));
        SystemAccentPalette.Apply(app.Resources, colors.GetColorValues().AccentColor1);
        Assert(window.FindControl<StackPanel>("EmptyCard")!.IsVisible, "empty state visible");
        Assert(!window.FindControl<Button>("RotateButton")!.IsEnabled, "empty state disables transform");
        var titleFilename = window.FindControl<TextBlock>("TitleFilename")!;
        Assert(string.IsNullOrEmpty(titleFilename.Text), "empty viewer has no filename in title bar");
        Shot(window, output, "empty");
        await window.OpenPathsAsync([fixtures]);
        Assert(window.CurrentPath is not null, "open directory");
        var firstPicture = Path.Combine(fixtures, "progressive-oriented.jpeg");
        await window.OpenPathsAsync([firstPicture]);
        Assert(window.IsImageReady && window.CurrentPath == firstPicture, "open JPEG in app");
        Assert(!window.FindControl<Border>("FilmBand")!.IsVisible, "single-file open does not load its folder by default");
        var viewport = window.FindControl<ImageViewport>("Viewport")!;
        Assert(viewport.FitMode && viewport.Zoom > 0, "fit initial");
        Assert(!settings.Current.LoadFolder, "single-file folder loading is disabled by default");
        Assert(ImageViewportMath.OnePercentZoom(.02, -1, .01) == .01, "1% zoom reaches the 1% minimum");
        Assert(Math.Abs(ImageViewportMath.OnePercentZoom(1, 1, .01) - 1.01) < 1e-9,
            "1% zoom advances by one percentage point");
        Assert(ImageViewportMath.ZoomAcceleration(300, 7) == 1 && ImageViewportMath.ZoomAcceleration(100, 2) == 3,
            "fine zoom acceleration resets after a pause and grows during rapid input");
        Assert(viewport.OnePercentZoom, "1% zoom is enabled by default");
        viewport.AnimationOverride = true;
        viewport.ActualSize();
        viewport.ZoomStep(1);
        viewport.ZoomStep(1);
        Assert(viewport.Zoom == 1.5, "rapid steps accumulate on target");
        Assert(viewport.DisplayZoom < viewport.Zoom, "zoom starts without jumping to target");
        await WaitFor(() => viewport.DisplayZoom == 1.5, "zoom settles exactly");
        viewport.Fit();
        Assert(viewport.DisplayZoom == 1.5, "fit starts from visible scale");
        viewport.AnimationOverride = false;
        viewport.ZoomStep(1);
        Assert(viewport.DisplayZoom == viewport.Zoom, "reduced motion skips animation");
        viewport.Fit();
        viewport.AnimationOverride = null;
        Assert(window.Title == "图片查看器" && window.FindControl<TextBlock>("StatusFilename") is null,
            "window identity and status bar stay unchanged");
        Assert(titleFilename.Text == Path.GetFileName(firstPicture), "title bar shows the current filename with extension");
        var titlebar = window.FindControl<Border>("WindowDragRegion")!;
        window.UpdateLayout();
        Assert(titleFilename.Bounds.Width > 0 && Math.Abs(titleFilename.Bounds.Center.X - titlebar.Bounds.Width / 2) <= 1,
            "filename is centered in the remaining space between toolbar controls");
        Assert(Avalonia.Controls.Chrome.WindowDecorationProperties.GetElementRole(titlebar) == WindowDecorationsElementRole.TitleBar
            && !titleFilename.IsHitTestVisible, "filename leaves the title bar draggable");
        var maximize = window.FindControl<Button>("MaximizeWindowButton")!;
        maximize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert(window.WindowState == WindowState.Maximized && window.FindControl<TextBlock>("MaximizeWindowIcon")!.Text == "",
            "caption maximize and restore icon");
        maximize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert(window.WindowState == WindowState.Normal, "caption restore");
        var single = Path.Combine(scratch, Path.GetFileName(firstPicture));
        File.Copy(firstPicture, single);
        await window.OpenPathsAsync([single]);
        Assert(window.IsImageReady && !window.FindControl<Border>("FilmBand")!.IsVisible && !window.FindControl<Button>("FilmToggle")!.IsVisible,
            "single image uses space without a filmstrip");
        settings.Current.LoadFolder = true;
        settings.Save();
        await window.OpenPathsAsync([firstPicture]);
        viewport.Focus();
        window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.None);
        Assert(viewport.QuarterTurns == 1, "keyboard rotate");
        window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.None);
        Assert(viewport.FlipX, "keyboard flip");
        window.KeyPressQwerty(PhysicalKey.Digit1, RawInputModifiers.None);
        Assert(!viewport.FitMode && Math.Abs(viewport.Zoom - 1) < 0.001, "keyboard actual size");
        window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.None);
        Assert(viewport.FitMode, "keyboard fit");
        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.None);
        Assert(!window.FindControl<Border>("FilmBand")!.IsVisible, "hide filmstrip");
        window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.None);
        Assert(window.FindControl<Border>("FilmBand")!.IsVisible, "show filmstrip");
        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert(window.FindControl<Border>("DetailsPane")!.IsVisible, "details sidebar");
        window.KeyPressQwerty(PhysicalKey.F11, RawInputModifiers.None);
        Assert(window.WindowState == WindowState.FullScreen && !window.FindControl<Border>("Toolbar")!.IsVisible, "full screen chrome");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert(window.WindowState != WindowState.FullScreen && window.FindControl<Border>("Toolbar")!.IsVisible, "exit full screen");
        window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        Assert(!window.FindControl<Border>("DetailsPane")!.IsVisible, "dismiss details");
        window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        await WaitFor(() => window.IsImageReady && window.CurrentPath != firstPicture, "navigate right");
        Assert(titleFilename.Text == Path.GetFileName(window.CurrentPath), "title filename follows navigation");
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        await WaitFor(() => window.IsImageReady && window.CurrentPath == firstPicture, "navigate left");

        var slow = window.OpenPathsAsync([Path.Combine(fixtures, "large-landscape.png")]);
        var latest = window.OpenPathsAsync([firstPicture]);
        await Task.WhenAll(slow, latest);
        Assert(window.IsImageReady && window.CurrentPath == firstPicture, "superseded loads cannot overwrite selection");

        await window.OpenPathsAsync([Path.Combine(fixtures, "different-pages.tiff")]);
        Assert(window.IsImageReady, "open TIFF in viewer");
        Assert(window.FindControl<Border>("PlaybackBar")!.IsVisible && !window.FindControl<Button>("PlayPauseButton")!.IsVisible, "TIFF page controls");
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        await WaitFor(() => window.FindControl<TextBlock>("FrameCountText")!.Text?.Contains("2 /") == true, "next TIFF page");

        await window.OpenPathsAsync([Path.Combine(fixtures, "disposal.gif")]);
        Assert(window.IsImageReady && window.FindControl<Button>("PlayPauseButton")!.IsVisible, "GIF playback controls");
        var play = window.FindControl<Button>("PlayPauseButton")!;
        Assert(window.FindControl<Glyph>("PlayPauseIcon")!.Kind == "Pause", "GIF autoplays on initial load");
        play.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(140);
        window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
        await WaitFor(() => window.FindControl<TextBlock>("FrameCountText")!.Text?.Contains("1 /") == false, "step GIF frame");

        await window.OpenPathsAsync([Path.Combine(fixtures, "invalid.avif")]);
        Assert(!window.IsImageReady && window.FindControl<StackPanel>("FileError")!.IsVisible, "corrupt image visible error without crash");
        await window.OpenPathsAsync([firstPicture]);
        Assert(window.IsImageReady && !window.FindControl<StackPanel>("FileError")!.IsVisible, "recover after corrupted file");
        window.FindControl<Button>("MoreButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(90);
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

        var exportPixels = new PixelFrame(2, 3,
        [0, 0, 255, 255, 0, 0, 0, 0,
         0, 255, 0, 255, 0, 0, 0, 0,
         255, 0, 0, 255, 0, 0, 0, 0]);
        var transformed = BitmapPixels.Transform(exportPixels, 1, true, CancellationToken.None);
        Assert(transformed.Width == 3 && transformed.Height == 2 && transformed.Bgra.SequenceEqual(exportPixels.Bgra
            .Chunk(4).Where((_, i) => i % 2 == 0).Concat(exportPixels.Bgra.Chunk(4).Where((_, i) => i % 2 == 1)).SelectMany(x => x)), "export orientation equals visual rotation then horizontal flip");
        var decoder = new ImageDecoder();
        foreach (var extension in new[] { "png", "webp", "jpg" })
        {
            var destination = Path.Combine(scratch, "export." + extension);
            BitmapPixels.Save(transformed, destination);
            using var exported = decoder.Open(destination);
            var pixels = exported.ReadFrame(0, 0);
            Assert(pixels.Width == 3 && pixels.Height == 2 && pixels.Bgra[15] == (extension == "jpg" ? 255 : 0), $"export {extension} pixel data and alpha");
        }

        var primaryPreview = photos is null ? null : Directory.EnumerateFiles(photos).OrderBy(x => x)
            .FirstOrDefault(path => ImageDecoder.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        await window.OpenPathsAsync([primaryPreview ?? firstPicture]);
        await Task.Delay(360);
        Assert(window.FindControl<ListBox>("FilmList")!.Items.Count > 0, "filmstrip is populated");
        var imageThumbs = window.FindControl<ListBox>("FilmList")!.Items.OfType<ThumbItem>();
        Assert(imageThumbs.Any(thumb => thumb.HasImage), "visible filmstrip decoded a thumbnail");
        if (primaryPreview is not null && window.FindControl<Border>("DetailsPane")!.IsVisible)
            window.FindControl<Button>("DetailsButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Shot(window, output, "viewer-dark");
        viewport.Focus();
        if (!window.FindControl<Border>("DetailsPane")!.IsVisible) window.KeyPressQwerty(PhysicalKey.I, RawInputModifiers.None);
        window.RequestedThemeVariant = ThemeVariant.Light;
        await Task.Delay(200);
        Shot(window, output, "viewer-light-details");
        window.Width = 666;
        window.Height = 470;
        window.SetRenderScaling(1.5);
        await Task.Delay(200);
        Assert(viewport.Bounds.Width > 100 && viewport.Bounds.Height > 100, "compact HiDPI remains usable");
        Shot(window, output, "compact-hidpi");
        var longName = new string('W', 120) + ".jpeg";
        var longPath = Path.Combine(scratch, longName);
        File.Copy(firstPicture, longPath);
        await window.OpenPathsAsync([longPath]);
        window.UpdateLayout();
        Assert(window.IsImageReady && titleFilename.Text == longName && titleFilename.TextTrimming == TextTrimming.CharacterEllipsis
            && titleFilename.Bounds.Width > 0 && titleFilename.Bounds.Width <= titlebar.Bounds.Width - titlebar.Padding.Left - titlebar.Padding.Right + 1
            && Math.Abs(titleFilename.Bounds.Center.X - titlebar.Bounds.Width / 2) <= 1,
            "long filenames stay centered and trim inside the compact HiDPI title bar");
        Shot(window, output, "compact-long-filename");
    }
    finally { window.Close(); }
    return 0;
}, timeout.Token).GetAwaiter().GetResult();
try { Directory.Delete(scratch, true); } catch (IOException) { }
Console.WriteLine("All headless viewer workflow assertions passed.");

static async Task WaitFor(Func<bool> predicate, string message)
{
    for (var i = 0; i < 120; i++)
    {
        if (predicate()) { Console.WriteLine("PASS " + message); return; }
        await Task.Delay(25);
    }
    Assert(false, message);
}

static void Assert(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}

static bool PaletteHasContrast(Application app)
{
    foreach (var color in new[] { Colors.Black, Colors.White, Colors.Yellow, Colors.Purple, Colors.Blue, Colors.Lime, Colors.Red })
    {
        SystemAccentPalette.Apply(app.Resources, color);
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Color Resource(string key) => app.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush
                ? brush.Color : throw new InvalidOperationException($"Missing theme brush {key}");
            if (SystemAccentPalette.Contrast(Resource("Accent"), Resource("AccentWash")) < 4.5) return false;
            foreach (var background in new[] { "Accent", "AccentHover", "AccentPressed" })
                if (SystemAccentPalette.Contrast(Resource(background), Resource("OnAccent")) < 4.5) return false;
        }
    }
    return true;
}

static void Shot(Window window, string? directory, string name)
{
    if (directory is null) return;
    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No render frame for " + name);
    frame.Save(Path.Combine(directory, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
}

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterPlatformServicesSetup(_ => AvaloniaLocator.CurrentMutable.Bind<IPlatformSettings>().ToConstant(new TestPlatformColors()));
}

internal sealed class TestPlatformColors : DefaultPlatformSettings
{
    private PlatformColorValues _values = new() { ThemeVariant = PlatformThemeVariant.Dark };

    public override PlatformColorValues GetColorValues() => _values;

    public void Set(PlatformThemeVariant variant, Color accent)
    {
        _values = new() { ThemeVariant = variant, AccentColor1 = accent };
        OnColorValuesChanged(_values);
    }
}





