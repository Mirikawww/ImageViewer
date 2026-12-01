using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace LumaFrame.Desktop.Platform;

[SupportedOSPlatform("windows")]
internal static class ShellRecycleOperation
{
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private static readonly Guid ShellItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    internal static unsafe void Run(string path)
    {
        const uint inProcessServer = 1;
        const uint silent = 0x0004;
        const uint noConfirmation = 0x0010;
        const uint noErrorUi = 0x0400;
        const uint noRecursion = 0x1000;
        const uint noConnectedElements = 0x2000;
        const uint earlyFailure = 0x0010_0000;
        const uint recycleOnDelete = 0x0008_0000;
        const uint noCopyHooks = 0x0080_0000;
        const string failureMessage = "Windows 无法将此文件移到回收站。文件可能正被其他程序使用，或回收站不可用。";
        var operationId = typeof(IFileOperation).GUID;
        var createResult = CoCreateInstance(in FileOperationClass, 0, inProcessServer, in operationId, out var operation);
        try
        {
            ShellActions.ThrowIfFailed(createResult, "无法启动 Windows 回收站操作。");
            if (operation is null) throw new IOException("无法启动 Windows 回收站操作。");
            ShellActions.ThrowIfFailed(operation.SetOperationFlags(silent | noConfirmation | noErrorUi | noRecursion | noConnectedElements |
                earlyFailure | recycleOnDelete | noCopyHooks), failureMessage);
            var itemResult = SHCreateItemFromParsingName(path, 0, in ShellItemId, out var item);
            try
            {
                ShellActions.ThrowIfFailed(itemResult, "资源管理器无法识别要回收的文件。");
                if (item == 0) throw new IOException("资源管理器无法识别要回收的文件。");
                var sink = new RecycleOnlyProgressSink();
                var callback = ComInterfaceMarshaller<IFileOperationProgressSink>.ConvertToUnmanaged(sink);
                try
                {
                    ShellActions.ThrowIfFailed(operation.DeleteItem(item, (nint)callback), failureMessage);
                    var result = operation.PerformOperations();
                    if (sink.Blocked) throw new IOException("Windows 无法回收此文件，已取消操作。");
                    ShellActions.ThrowIfFailed(result, failureMessage);
                    ShellActions.ThrowIfFailed(operation.GetAnyOperationsAborted(out var aborted), failureMessage);
                    ShellActions.ThrowIfFailed(sink.Result, failureMessage);
                    if (aborted != 0 || !sink.Recycled) throw new IOException(failureMessage);
                }
                finally { ComInterfaceMarshaller<IFileOperationProgressSink>.Free(callback); }
            }
            finally { if (item != 0) Marshal.Release(item); }
        }
        finally { if (operation is not null) Marshal.ReleaseComObject(operation); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IFileOperation? instance);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out nint item);

    // Native IFileOperation slot order. Unused slots retain their native signatures.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint window);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint newName, nint sink);
        [PreserveSig] int RenameItems(nint items, nint newName);
        [PreserveSig] int MoveItem(nint item, nint destination, nint newName, nint sink);
        [PreserveSig] int MoveItems(nint items, nint destination);
        [PreserveSig] int CopyItem(nint item, nint destination, nint copyName, nint sink);
        [PreserveSig] int CopyItems(nint items, nint destination);
        [PreserveSig] int DeleteItem(nint item, nint sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted(out int aborted);
    }
}

[GeneratedComInterface]
[Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
internal partial interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint newName);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint newName, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint newName);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint newName, int result, nint created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint newName);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
    [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint soFar);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[GeneratedComClass]
internal sealed partial class RecycleOnlyProgressSink : IFileOperationProgressSink
{
    private const uint DeleteRecycleIfPossible = 0x0080;
    private const int Abort = unchecked((int)0x80004004);

    internal bool Blocked { get; private set; }
    internal bool Recycled { get; private set; }
    internal int Result { get; private set; }

    int IFileOperationProgressSink.PreDeleteItem(uint flags, nint item)
    {
        // FOFX_RECYCLEONDELETE requests recycling. The per-item callback vetoes a permanent delete.
        if ((flags & DeleteRecycleIfPossible) != 0) return 0;
        Blocked = true;
        return Abort;
    }

    int IFileOperationProgressSink.PostDeleteItem(uint flags, nint item, int result, nint created)
    {
        Result = result;
        Recycled = result >= 0 && created != 0;
        return 0;
    }

    int IFileOperationProgressSink.StartOperations() => 0;
    int IFileOperationProgressSink.FinishOperations(int result) => 0;
    int IFileOperationProgressSink.PreRenameItem(uint flags, nint item, nint newName) => 0;
    int IFileOperationProgressSink.PostRenameItem(uint flags, nint item, nint newName, int result, nint created) => 0;
    int IFileOperationProgressSink.PreMoveItem(uint flags, nint item, nint folder, nint newName) => 0;
    int IFileOperationProgressSink.PostMoveItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => 0;
    int IFileOperationProgressSink.PreCopyItem(uint flags, nint item, nint folder, nint newName) => 0;
    int IFileOperationProgressSink.PostCopyItem(uint flags, nint item, nint folder, nint newName, int result, nint created) => 0;
    int IFileOperationProgressSink.PreNewItem(uint flags, nint folder, nint name) => 0;
    int IFileOperationProgressSink.PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => 0;
    int IFileOperationProgressSink.UpdateProgress(uint total, uint soFar) => 0;
    int IFileOperationProgressSink.ResetTimer() => 0;
    int IFileOperationProgressSink.PauseTimer() => 0;
    int IFileOperationProgressSink.ResumeTimer() => 0;
}
