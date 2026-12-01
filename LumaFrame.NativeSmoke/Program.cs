using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

if (args is ["--probe-appearance", var reportPath]) return AppearanceProbe.Run(reportPath);

if (args.Length is < 3 or > 4 || (args.Length == 4 && args[3] != "--appearance"))
{
    Console.Error.WriteLine("Usage: LumaFrame.NativeSmoke <published EXE> <image file> <workspace profile directory> [--appearance]");
    return 2;
}

var exe = Path.GetFullPath(args[0]);
var file = Path.GetFullPath(args[1]);
var profile = Path.GetFullPath(args[2]);
Directory.CreateDirectory(profile);
Environment.SetEnvironmentVariable("LUMAFRAME_SETTINGS_DIR", profile);
var desktopName = "LumaFrame-qa-" + Guid.NewGuid().ToString("N");
var desktop = Native.CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x1FF, IntPtr.Zero);
if (desktop == IntPtr.Zero) throw new Win32Exception();

Exception? failure = null;
var tester = new Thread(() =>
{
    try
    {
        if (!Native.SetThreadDesktop(desktop)) throw new Win32Exception();
        var watch = Stopwatch.StartNew();
        var startup = new Native.StartupInfo { Size = (uint)Marshal.SizeOf<Native.StartupInfo>(), Desktop = desktopName };
        var commandLine = new StringBuilder($"\"{exe}\" \"{file}\"");
        if (!Native.CreateProcess(exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0,
                IntPtr.Zero, Path.GetDirectoryName(exe)!, ref startup, out var process))
            throw new Win32Exception();
        try
        {
            var window = IntPtr.Zero;
            var displayed = false;
            const string expectedTitle = "图片查看器";
            var search = new PropertyCondition(AutomationElement.NameProperty, "全屏");
            while (watch.Elapsed < TimeSpan.FromSeconds(20))
            {
                if (Native.WaitForSingleObject(process.Process, 0) == 0)
                {
                    Native.GetExitCodeProcess(process.Process, out var exit);
                    throw new InvalidOperationException($"Viewer exited before initializing its first frame (0x{exit:X8}).");
                }
                Native.EnumDesktopWindows(desktop, (candidate, _) =>
                {
                    Native.GetWindowThreadProcessId(candidate, out var pid);
                    if (pid != process.ProcessId) return true;
                    var text = new StringBuilder(1024);
                    Native.GetWindowText(candidate, text, text.Capacity);
                    if (text.ToString() != expectedTitle) return true;
                    window = candidate;
                    return false;
                }, IntPtr.Zero);
                if (window != IntPtr.Zero)
                {
                    var element = AutomationElement.FromHandle(window);
                    var fullscreen = element?.FindFirst(TreeScope.Descendants, search);
                    if (fullscreen?.Current.IsEnabled == true) { displayed = true; break; }
                }
                Thread.Sleep(90);
            }
            if (!displayed)
                throw new InvalidOperationException("The native Avalonia window did not reach the image-ready state.");
            Console.WriteLine($"PASS Win32 launch, Explorer-style argument and visible image state ({watch.Elapsed.TotalMilliseconds:0} ms)");
            var root = AutomationElement.FromHandle(window);
            var minimize = FindButton("最小化窗口");
            var maximize = FindButton("最大化窗口");
            var close = FindButton("关闭窗口");
            var open = FindButton("打开图片");
            AssertHit(minimize, 8, "minimize");
            AssertHit(maximize, 9, "maximize and snap layouts");
            AssertHit(close, 20, "close");
            AssertHit(open, 1, "file toolbar remains interactive");
            var rootBounds = root.Current.BoundingRectangle;
            var captionBounds = maximize.Current.BoundingRectangle;
            AssertHitAt(rootBounds.Left + rootBounds.Width * 0.40, captionBounds.Top + captionBounds.Height / 2, 2, "blank area drags the window");
            Console.WriteLine("PASS actual Win32 caption hit testing and toolbar hit testing");

            AutomationElement FindButton(string name) => root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, name))
                ?? throw new InvalidOperationException($"Native caption control not found: {name}.");

            void AssertHit(AutomationElement button, int expected, string label)
            {
                var bounds = button.Current.BoundingRectangle;
                AssertHitAt(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2, expected, label);
            }

            void AssertHitAt(double x, double y, int expected, string label)
            {
                var position = new IntPtr(unchecked((int)((uint)(ushort)(int)x | (uint)(ushort)(int)y << 16)));
                if (Native.SendMessageTimeout(window, 0x84, IntPtr.Zero, position, 2, 3000, out var result) == IntPtr.Zero || result.ToInt64() != expected)
                    throw new InvalidOperationException($"Native caption hit test for {label}: expected {expected}, got {result} at ({x}, {y}).");
            }
            Native.PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE for this test process only.
            if (Native.WaitForSingleObject(process.Process, 6000) != 0) throw new TimeoutException("Viewer did not exit normally.");
            if (!Native.GetExitCodeProcess(process.Process, out var code) || code != 0)
                throw new InvalidOperationException($"Viewer closed with exit code 0x{code:X8}.");
            if (!File.Exists(Path.Combine(profile, "settings.json"))) throw new IOException("Isolated profile was not written.");
            Console.WriteLine("PASS clean Win32 close and isolated preference write");
        }
        finally
        {
            if (Native.WaitForSingleObject(process.Process, 0) != 0) Native.TerminateProcess(process.Process, 1);
            Native.CloseHandle(process.Thread);
            Native.CloseHandle(process.Process);
        }
        if (args.Length == 4) CheckAppearance();
    }
    catch (Exception error) { failure = error; }
});
tester.SetApartmentState(ApartmentState.MTA);
tester.Start();
tester.Join();
Native.CloseDesktop(desktop);
if (failure is null) return 0;
Console.Error.WriteLine(failure);
return 1;

void CheckAppearance()
{
    var helper = Path.Combine(AppContext.BaseDirectory, "LumaFrame.NativeSmoke.exe");
    var report = Path.Combine(profile, "appearance-result.txt");
    var startup = new Native.StartupInfo { Size = (uint)Marshal.SizeOf<Native.StartupInfo>(), Desktop = desktopName };
    var command = new StringBuilder($"\"{helper}\" --probe-appearance \"{report}\"");
    if (!Native.CreateProcess(helper, command, IntPtr.Zero, IntPtr.Zero, false, 0,
            IntPtr.Zero, AppContext.BaseDirectory, ref startup, out var process)) throw new Win32Exception();

    try
    {
        if (Native.WaitForSingleObject(process.Process, 12000) != 0) throw new TimeoutException("The Mica test did not exit.");
        Native.GetExitCodeProcess(process.Process, out var code);
        var result = File.Exists(report) ? File.ReadAllText(report) : "No Mica test report.";
        if (code != 0) throw new InvalidOperationException(result);
        Console.WriteLine(result);
    }
    finally
    {
        if (Native.WaitForSingleObject(process.Process, 0) != 0) Native.TerminateProcess(process.Process, 1);
        Native.CloseHandle(process.Thread);
        Native.CloseHandle(process.Process);
    }
}

internal static class Native
{
    internal delegate bool EnumWindow(IntPtr window, IntPtr data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct StartupInfo
    {
        internal uint Size;
        internal string? Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedCount;
        internal IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern IntPtr CreateDesktop(string desktop, IntPtr device, IntPtr deviceMode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] internal static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] internal static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindow callback, IntPtr data);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(IntPtr window, StringBuilder text, int maxLength);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    internal static extern IntPtr SendMessageTimeout(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] internal static extern bool PostMessage(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string workingDirectory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] internal static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll")] internal static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
}

