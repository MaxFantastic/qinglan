using System.IO;
using System.Runtime.InteropServices;

namespace Qinglan;

public static class ShellFiles
{
    public static Task<string> RecycleAsync(string path, IntPtr owner = default)
        => RunStaAsync(() => Recycle(path, owner));
    internal static Task<bool> RestoreFixtureAsync(string recycledPath, string originalPath)
        => RunStaAsync(() => { RestoreFixture(recycledPath, originalPath); return true; });
    private static Task<T> RunStaAsync<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { try { completion.SetResult(work()); } catch (Exception ex) { completion.SetException(ex); } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
    private static IShellItem Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item)); return item;
    }
    public static void Reveal(string path)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(Path.GetFullPath(path), IntPtr.Zero, out var pidl, 0, out _));
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0)); }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }
    public static string Recycle(string path, IntPtr owner = default)
    {
        path = PhotoFiles.RequireRecyclableFile(path);
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"))!)!;
        var item = Item(path); var sink = new RecycleSink();
        try
        {
            // Force recycling; retain the shell's warning if it would destroy a file.
            // The sink also rejects a delete that is not marked as a recycle operation.
            const uint flags = 0x00080000 | 0x00100000 | 0x40 | 0x4 | 0x400 | 0x10 | 0x4000 | 0x8;
            operation.SetOwnerWindow(owner); operation.SetOperationFlags(flags);
            operation.DeleteItem(item, sink);
            try { operation.PerformOperations(); }
            catch (COMException ex) when (sink.Rejected)
            {
                var rejected = new IOException("Windows 没有将此操作标记为回收站操作，已停止删除。", ex);
                rejected.Data["TransferFlags"] = sink.LastFlags.ToString("X8"); throw rejected;
            }
            operation.GetAnyOperationsAborted(out bool aborted);
            if (aborted || sink.Rejected) throw new OperationCanceledException("回收站操作已取消，未继续执行删除。");
            Marshal.ThrowExceptionForHR(sink.Result);
            if (string.IsNullOrWhiteSpace(sink.RecycledPath) || !sink.RecycledPath.Split(Path.DirectorySeparatorChar).Any(s => s.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Windows 未返回回收站位置，请在资源管理器中检查文件状态。");
            return sink.RecycledPath;
        }
        finally { Marshal.FinalReleaseComObject(item); Marshal.FinalReleaseComObject(operation); }
    }
    // Used only by the fixture test to restore the very file it just recycled.
    internal static void RestoreFixture(string recycledPath, string originalPath)
    {
        if (File.Exists(originalPath)) throw new IOException("恢复目标已存在。");
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"))!)!;
        var source = Item(recycledPath); var destination = Item(Path.GetDirectoryName(Path.GetFullPath(originalPath))!);
        try
        {
            operation.SetOperationFlags(0x4 | 0x400 | 0x00100000);
            operation.MoveItem(source, destination, Path.GetFileName(originalPath), IntPtr.Zero); operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted); if (aborted || !File.Exists(originalPath)) throw new IOException("测试文件恢复未完成。");
        }
        finally { Marshal.FinalReleaseComObject(source); Marshal.FinalReleaseComObject(destination); Marshal.FinalReleaseComObject(operation); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint attributesIn, out uint attributesOut);
    [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr items, uint flags);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid iid, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint kind, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie); void Unadvise(uint cookie);
        void SetOperationFlags(uint flags); void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetProgressDialog(IntPtr dialog); void SetProperties(IntPtr properties); void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IShellItem item); void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void MoveItems(IntPtr items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void CopyItems(IntPtr items, IShellItem destination);
        void DeleteItem(IShellItem item, [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink sink);
        void DeleteItems(IntPtr items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations(); [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
        [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
        [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
        [PreserveSig] int PreNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int PostNewItem(uint flags, IShellItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IShellItem? created);
        [PreserveSig] int UpdateProgress(uint total, uint done); [PreserveSig] int ResetTimer(); [PreserveSig] int PauseTimer(); [PreserveSig] int ResumeTimer();
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleSink : IFileOperationProgressSink
    {
        public string? RecycledPath { get; private set; }
        public int Result { get; private set; } = unchecked((int)0x80004005);
        public bool Rejected { get; private set; }
        public uint LastFlags { get; private set; }
        public int StartOperations() => 0; public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint f, IShellItem i, string n) => 0; public int PostRenameItem(uint f, IShellItem i, string n, int r, IShellItem? c) => 0;
        public int PreMoveItem(uint f, IShellItem i, IShellItem d, string n) => 0; public int PostMoveItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => 0;
        public int PreCopyItem(uint f, IShellItem i, IShellItem d, string n) => 0; public int PostCopyItem(uint f, IShellItem i, IShellItem d, string n, int r, IShellItem? c) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) { LastFlags = flags; Rejected = (flags & 0x80) == 0; return Rejected ? unchecked((int)0x80004004) : 0; }
        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created)
        {
            Result = result;
            if (result >= 0 && created != null)
            {
                try { created.GetDisplayName(0x80058000, out var name); try { RecycledPath = Marshal.PtrToStringUni(name); } finally { Marshal.FreeCoTaskMem(name); } }
                catch { }
            }
            return 0;
        }
        public int PreNewItem(uint f, IShellItem d, string n) => 0; public int PostNewItem(uint f, IShellItem d, string n, string t, uint a, int r, IShellItem? c) => 0;
        public int UpdateProgress(uint t, uint d) => 0; public int ResetTimer() => 0; public int PauseTimer() => 0; public int ResumeTimer() => 0;
    }
}
