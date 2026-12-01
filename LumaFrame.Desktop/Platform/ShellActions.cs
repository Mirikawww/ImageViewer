using System.ComponentModel;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LumaFrame.Desktop.Platform;

public static class ShellActions
{
    /// <summary>Selects an existing file or folder in File Explorer.</summary>
    public static void Reveal(string fullPath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("资源管理器操作仅支持 Windows。");
        var path = NormalizePath(fullPath);
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException ex) { throw new FileNotFoundException("找不到要定位的项目。", path, ex); }
        catch (DirectoryNotFoundException ex) { throw new DirectoryNotFoundException("找不到要定位的目录。", ex); }

        OnSta(() =>
        {
            var hr = SHParseDisplayName(path, 0, out var item, 0, out _);
            try
            {
                ThrowIfFailed(hr, "资源管理器无法识别此路径。");
                if (item == 0) throw new IOException("资源管理器无法识别此路径。");
                ThrowIfFailed(SHOpenFolderAndSelectItems(item, 0, 0, 0), "无法在资源管理器中定位此项目。");
            }
            finally { Marshal.FreeCoTaskMem(item); }
        });
    }

    /// <summary>Moves a regular file on a local fixed disk to the Windows Recycle Bin.</summary>
    /// <remarks>Throws if Windows cannot recycle the file. Call from a worker for UI responsiveness.</remarks>
    public static void Recycle(string fullPath)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("回收站操作仅支持 Windows。");
        RecycleWindows(NormalizePath(fullPath));
    }

    [SupportedOSPlatform("windows")]
    private static void RecycleWindows(string path)
    {
        var localPath = ResolveLocalFile(path);
        OnSta(() => ShellRecycleOperation.Run(localPath));
    }

    private static string NormalizePath(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        var path = fullPath.Replace('/', '\\');
        // Accept ordinary DOS/UNC paths, including their extended-length spellings.
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && IsDosPath(path.AsSpan(4))) path = path[4..];
        var drivePath = IsDosPath(path);
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            (!drivePath && (!path.StartsWith(@"\\", StringComparison.Ordinal) || parts.Length < 2 ||
                parts[0] is "." or ".." || parts[1] is "." or "..")) ||
            path.AsSpan(drivePath ? 2 : 0).IndexOfAny("\0*?:\"<>|") >= 0)
            throw new ArgumentException("请提供有效的完整文件路径。", nameof(fullPath));

        // The Win32 and extended path parsers can resolve trailing dots or spaces differently.
        foreach (var part in parts)
        {
            if (part is not ("." or "..") && (part.EndsWith(' ') || part.EndsWith('.')))
                throw new ArgumentException("Windows 无法可靠识别名称以空格或句点结尾的路径。", nameof(fullPath));
        }
        return Path.GetFullPath(path);
    }

    private static bool IsDosPath(ReadOnlySpan<char> path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    private const uint DriveFixed = 3;
    private const string UnsupportedVolume = "只能将本机固定磁盘中的文件移到回收站。";

    private static string ResolveLocalFile(string path)
    {
        if (!IsDosPath(path) || GetDriveTypeW(path[..3]) != DriveFixed)
            throw new IOException(UnsupportedVolume);

        // A metadata-only handle opens the leaf itself and resolves any directory junctions above it.
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        const uint shareAll = 7;
        using var file = CreateFileW(@"\\?\" + path, 0, shareAll, 0, openExisting, backupSemantics | openReparsePoint, 0);
        if (file.IsInvalid) throw LastWin32Error("无法访问要回收的文件。");

        const int fileAttributeTagInfo = 9;
        if (!GetFileInformationByHandleEx(file, fileAttributeTagInfo, out var metadata, 8))
            throw LastWin32Error("无法读取要回收的文件信息。");
        if ((metadata.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw new IOException("只能将文件移到回收站，不能使用此操作移除文件夹或设备。");
        const uint nameSurrogateTag = 0x20000000;
        if ((metadata.Attributes & FileAttributes.ReparsePoint) != 0 && (metadata.ReparseTag & nameSurrogateTag) != 0)
            throw new IOException("此文件是链接，无法安全地将它移到回收站。");

        // The resolved path may lead to a network share or another mounted volume.
        var capacity = Math.Max(path.Length + 5, 512);
        var finalPath = new StringBuilder(capacity);
        var count = GetFinalPathNameByHandleW(file, finalPath, (uint)capacity, 0);
        if (count >= capacity && count <= 32_768)
        {
            capacity = (int)count + 1;
            finalPath = new StringBuilder(capacity);
            count = GetFinalPathNameByHandleW(file, finalPath, (uint)capacity, 0);
        }
        if (count == 0) throw LastWin32Error("无法确认文件所在的磁盘。");
        if (count >= capacity) throw new IOException("文件路径过长，无法确认所在的磁盘。");

        var devicePath = finalPath.ToString();
        if (!devicePath.StartsWith(@"\\?\", StringComparison.Ordinal) || !IsDosPath(devicePath.AsSpan(4)))
            throw new IOException(UnsupportedVolume);
        var volumePath = new StringBuilder(capacity);
        if (!GetVolumePathNameW(devicePath, volumePath, (uint)capacity))
            throw LastWin32Error("无法确认文件所在的磁盘。");
        if (GetDriveTypeW(volumePath.ToString()) != DriveFixed)
            throw new IOException(UnsupportedVolume);
        return NormalizePath(devicePath);
    }

    [SupportedOSPlatform("windows")]
    private static void OnSta(Action action)
    {
        static void Run(Action work)
        {
            const uint apartmentThreaded = 2;
            ThrowIfFailed(CoInitializeEx(0, apartmentThreaded), "无法启动 Windows 文件操作。");
            try { work(); }
            finally { CoUninitialize(); }
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            Run(action);
            return;
        }

        ExceptionDispatchInfo? failure = null;
        var sta = new Thread(() =>
        {
            try { Run(action); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        }) { IsBackground = true };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();
        failure?.Throw();
    }

    internal static void ThrowIfFailed(int hr, string message)
    {
        if (hr < 0) throw new IOException(message, Marshal.GetExceptionForHR(hr, new nint(-1)));
    }

    private static IOException LastWin32Error(string message) => new(message, new Win32Exception(Marshal.GetLastWin32Error()));

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo
    {
        public FileAttributes Attributes;
        public uint ReparseTag;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint item, uint mask, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint relativeItems, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint concurrencyModel);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, nint security,
        uint disposition, uint flags, nint templateFile);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        out AttributeTagInfo info, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volumeRoot, uint capacity);
}
