using System.Runtime.Versioning;
using System.Security;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Win32;

namespace LumaFrame.Desktop;

public sealed partial class MainWindow
{
    private static readonly IReadOnlyList<WindowTransparencyLevel> MicaBackdrop =
        [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None];
    private static readonly IReadOnlyList<WindowTransparencyLevel> SolidBackdrop = [WindowTransparencyLevel.None];

    private void BindBackdrop()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            TryGetPlatformHandle()?.HandleDescriptor != "HWND") return;
        BindWindowsBackdrop();
    }

    [SupportedOSPlatform("windows10.0.22000")]
    private void BindWindowsBackdrop()
    {
        var settings = Application.Current?.PlatformSettings;
        Win32Properties.CustomWndProcHookCallback appearanceHook = OnAppearanceMessage;
        Win32Properties.AddWndProcHookCallback(this, appearanceHook);
        Activated += (_, _) => UpdateBackdrop();
        Opened += (_, _) => UpdateBackdrop();
        if (settings is not null) settings.ColorValuesChanged += OnSystemColorsChanged;
        Closed += (_, _) =>
        {
            if (settings is not null) settings.ColorValuesChanged -= OnSystemColorsChanged;
            Win32Properties.RemoveWndProcHookCallback(this, appearanceHook);
        };
        UpdateBackdrop();

        IntPtr OnAppearanceMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const uint SettingChanged = 0x001A;
            const uint ThemeChanged = 0x031A;
            if (message is SettingChanged or ThemeChanged)
                Dispatcher.UIThread.Post(UpdateBackdrop, DispatcherPriority.Background);
            return IntPtr.Zero;
        }

        void OnSystemColorsChanged(object? sender, PlatformColorValues colors) => UpdateBackdrop();
    }

    [SupportedOSPlatform("windows10.0.22000")]
    private void UpdateBackdrop()
    {
        if (_closing) return;
        var highContrast = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        var desired = !highContrast && WindowsTransparencyIsEnabled() ? MicaBackdrop : SolidBackdrop;
        if (!ReferenceEquals(TransparencyLevelHint, desired)) TransparencyLevelHint = desired;
        UpdateBackdropStyle();
    }

    private void UpdateBackdropStyle() => ViewerShell.Classes.Set("mica",
        ActualTransparencyLevel == WindowTransparencyLevel.Mica && WindowState != WindowState.FullScreen);

    [SupportedOSPlatform("windows")]
    private static bool WindowsTransparencyIsEnabled()
    {
        const string themeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try { return Registry.GetValue(themeKey, "EnableTransparency", 1) is not 0; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException) { return true; }
    }
}
