using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Styling;
using LumaFrame.Desktop.Theme;

namespace LumaFrame.Desktop;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine($"{App.DisplayName} {App.DisplayVersion}");
            return 0;
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseWin32().UseSkia().UseHarfBuzz();
}

public sealed partial class App : Application
{
    public const string DisplayName = "图片查看器";
    public static string DisplayVersion { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (PlatformSettings is { } platform)
        {
            OnSystemColorsChanged(platform, platform.GetColorValues());
            platform.ColorValuesChanged += OnSystemColorsChanged;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new PreferencesStore();
            RequestedThemeVariant = settings.Current.Theme.Variant();
            desktop.MainWindow = new MainWindow(settings, desktop.Args ?? []);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void OnSystemColorsChanged(object? sender, PlatformColorValues colors) =>
        SystemAccentPalette.Apply(Resources, colors.AccentColor1);
}

internal static class ThemeChoiceExtensions
{
    public static ThemeVariant Variant(this ThemeChoice choice) => choice switch
    {
        ThemeChoice.Light => ThemeVariant.Light,
        ThemeChoice.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
}

