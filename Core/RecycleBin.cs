using System.Runtime.InteropServices;

namespace FileCycle.Core;

internal static class RecycleBin
{
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IShellItem { }
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IOperation
    {
        void Advise(); void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties(); void SetOwnerWindow();
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(IShellItem item, IProgressSink sink);
        void DeleteItems(); void NewItem(); void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItem item);

    public static void Send(string path, Action revalidate)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Guid iid = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                SHCreateItemFromParsingName(path, 0, ref iid, out var item);
                var op = (IOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3ad05575-8857-4850-9277-11b85bdb8e09"))!)!;
                try
                {
                    var sink = new RecycleGuard(revalidate);
                    op.SetOperationFlags(0x80000 | 0x40 | 0x400 | 4 | 0x10);
                    // Pass the IShellItem interface, not the identity IUnknown.
                    op.DeleteItem(item, sink);
                    op.PerformOperations();
                    if (op.GetAnyOperationsAborted() || !sink.Recycled || File.Exists(path))
                        throw new IOException("Recycle not confirmed / 送回收站未确认 " + sink.Info + " exists=" + File.Exists(path));
                }
                finally { Marshal.ReleaseComObject(op); Marshal.ReleaseComObject(item); }
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error != null) throw error;
    }
}
[ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IProgressSink
{
    void StartOperations(); void FinishOperations(int hr);
    void PreRenameItem(uint f, nint a, nint b); void PostRenameItem(uint f, nint a, nint b, int hr, nint c);
    void PreMoveItem(uint f, nint a, nint b, nint c); void PostMoveItem(uint f, nint a, nint b, nint c, int hr, nint d);
    void PreCopyItem(uint f, nint a, nint b, nint c); void PostCopyItem(uint f, nint a, nint b, nint c, int hr, nint d);
    void PreDeleteItem(uint f, nint a); void PostDeleteItem(uint f, nint a, int hr, nint b);
    void PreNewItem(uint f, nint a, nint b); void PostNewItem(uint f, nint a, nint b, nint c, uint attr, int hr, nint d);
    void UpdateProgress(uint total, uint done); void ResetTimer(); void PauseTimer(); void ResumeTimer();
}
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class RecycleGuard(Action verify) : IProgressSink
{
    public bool Recycled; public string Info = "";
    public void PreDeleteItem(uint f, nint a)
    {
        Info = $"Pre 0x{f:x}"; if ((f & 0x80) == 0) throw new COMException("Recycling unavailable", unchecked((int)0x80004004));
        verify();
    }
    public void PostDeleteItem(uint f, nint a, int hr, nint b) { Info += $" Post 0x{f:x} HR 0x{hr:x} item {b != 0}"; Recycled = hr >= 0 && (f & 0x80) != 0 && b != 0; }
    public void StartOperations() { }
    public void FinishOperations(int hr) { }
    public void PreRenameItem(uint f, nint a, nint b) { }
    public void PostRenameItem(uint f, nint a, nint b, int hr, nint c) { }
    public void PreMoveItem(uint f, nint a, nint b, nint c) { }
    public void PostMoveItem(uint f, nint a, nint b, nint c, int hr, nint d) { }
    public void PreCopyItem(uint f, nint a, nint b, nint c) { }
    public void PostCopyItem(uint f, nint a, nint b, nint c, int hr, nint d) { }
    public void PreNewItem(uint f, nint a, nint b) { }
    public void PostNewItem(uint f, nint a, nint b, nint c, uint attr, int hr, nint d) { }
    public void UpdateProgress(uint total, uint done) { }
    public void ResetTimer() { }
    public void PauseTimer() { }
    public void ResumeTimer() { }
}


