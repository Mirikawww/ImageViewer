using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using LumaFrame.Desktop;

internal static class AppearanceProbe
{
    public static int Run(string reportPath)
    {
        var result = 1;
        var thread = new Thread(() =>
        {
            try
            {
                File.WriteAllText(reportPath, Verify(reportPath + ".settings.json"));
                result = 0;
            }
            catch (Exception failure) { File.WriteAllText(reportPath, failure.ToString()); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static string Verify(string preferencesPath)
    {
        LumaFrame.Desktop.Program.BuildAvaloniaApp().SetupWithoutStarting();
        var window = new MainWindow(new PreferencesStore(preferencesPath), []);
        window.Show();
        try
        {
            ProcessFrames();
            var shell = window.FindControl<Grid>("ViewerShell")!;
            var stage = window.FindControl<Border>("Stage")!;
            var initial = window.ActualTransparencyLevel;
            var system = Application.Current!.PlatformSettings!.GetColorValues();
            var expectedTheme = system.ThemeVariant == PlatformThemeVariant.Dark ? ThemeVariant.Dark : ThemeVariant.Light;
            Require(window.ActualThemeVariant == expectedTheme, "Window did not follow Windows app mode.");
            Require(initial == WindowTransparencyLevel.Mica && shell.Classes.Contains("mica") &&
                ((ISolidColorBrush)shell.Background!).Color.A == 0 && ((ISolidColorBrush)stage.Background!).Color.A < 255,
                $"Native Mica was not visible through the window layers (actual level: {initial}).");

            window.WindowState = WindowState.FullScreen;
            ProcessFrames();
            Require(!shell.Classes.Contains("mica") && ((ISolidColorBrush)stage.Background!).Color.A == 255,
                "Fullscreen does not have a solid canvas.");
            window.WindowState = WindowState.Normal;
            ProcessFrames();
            Require(shell.Classes.Contains("mica"), "Failed to restore Mica after fullscreen.");

            window.TransparencyLevelHint = [WindowTransparencyLevel.None];
            ProcessFrames();
            Require(!shell.Classes.Contains("mica") && ((ISolidColorBrush)shell.Background!).Color.A == 255 &&
                ((ISolidColorBrush)stage.Background!).Color.A == 255, "The solid fallback has a transparent layer.");
            return $"PASS native Windows Mica, {system.ThemeVariant} mode, and opaque fullscreen and fallback";
        }
        finally { window.Close(); }
    }

    private static void ProcessFrames()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.UIThread.PushFrame(frame);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
