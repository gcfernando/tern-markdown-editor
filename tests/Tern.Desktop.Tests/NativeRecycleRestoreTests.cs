using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class NativeRecycleRestoreTests
{
    [Fact]
    public Task Native_recycle_retains_a_test_owned_file_and_windows_can_restore_its_exact_bytes() =>
        RunNativeProbeAsync(VerifyNativeRecycleAndRestore);

    [Fact]
    public Task Native_recycle_retains_a_test_owned_folder_and_restores_its_nested_bytes() =>
        RunNativeProbeAsync(VerifyNativeFolderRecycleAndRestore);

    private static async Task RunNativeProbeAsync(Action<Action<string>> verify)
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "Windows Shell integration requires Windows.");
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phase = "starting the test worker";
        var worker = new Thread(() =>
        {
            try
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                verify(value => Volatile.Write(ref phase, value));
                completion.SetResult();
            }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        if (OperatingSystem.IsWindows()) worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        try { await completion.Task.WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken); }
        catch (TimeoutException ex) { throw new TimeoutException("Native recycle test timed out while " + Volatile.Read(ref phase) + ".", ex); }
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyNativeFolderRecycleAndRestore(Action<string> reportPhase)
    {
        var parent = Path.Combine(Path.GetTempPath(), "tern-native-recycle-probe", Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(parent, "folder-" + Guid.NewGuid().ToString("N"));
        var nested = Path.Combine(folder, "nested");
        var first = Path.Combine(folder, "a.md");
        var second = Path.Combine(nested, "b.md");
        byte[] firstBytes = [35, 32, 65, 13, 10, 0xC3, 0xA9];
        byte[] secondBytes = [0, 1, 2, 255];
        Directory.CreateDirectory(nested);
        File.WriteAllBytes(first, firstBytes);
        File.WriteAllBytes(second, secondBytes);
        var capture = new RecycleCapture(folder);
        try
        {
            reportPhase("moving the synthetic folder to the Recycle Bin");
            var service = new WindowsRecycleBinService
            {
                ProgressSinkFactory = () => Marshal.GetComInterfaceForObject(capture, typeof(IFileOperationProgressSink))
            };
            service.MoveToRecycleBinAsync(folder).GetAwaiter().GetResult();
            Assert.False(Directory.Exists(folder));
            Assert.True(capture.Called, "Windows did not report the outcome of the synthetic folder delete.");
            Marshal.ThrowExceptionForHR(capture.DeleteResult);
            Marshal.ThrowExceptionForHR(capture.CaptureResult);
            Assert.NotEqual(nint.Zero, capture.ItemId);
            reportPhase("invoking the Windows Shell restore verb for the synthetic folder");
            RestoreCapturedItem(capture.ItemId);
            reportPhase("waiting for the synthetic folder to be restored");
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while ((!File.Exists(first) || !File.Exists(second)) && DateTime.UtcNow < deadline) Thread.Sleep(50);
            Assert.True(File.Exists(first) && File.Exists(second), "Windows did not restore the test-owned folder and its files.");
            Assert.Equal(firstBytes, File.ReadAllBytes(first));
            Assert.Equal(secondBytes, File.ReadAllBytes(second));
        }
        finally
        {
            reportPhase("releasing Shell objects and cleaning the synthetic folder");
            if (capture.ItemId != 0) Marshal.FreeCoTaskMem(capture.ItemId);
            if (File.Exists(first)) File.Delete(first);
            if (File.Exists(second)) File.Delete(second);
            if (Directory.Exists(nested)) Directory.Delete(nested);
            if (Directory.Exists(folder)) Directory.Delete(folder);
            if (Directory.Exists(parent)) Directory.Delete(parent);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void VerifyNativeRecycleAndRestore(Action<string> reportPhase)
    {
        var directory = Path.Combine(Path.GetTempPath(), "tern-native-recycle-probe", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var name = "tern-recycle-probe-" + Guid.NewGuid().ToString("N") + ".md";
        var path = Path.Combine(directory, name);
        byte[] bytes = [35, 32, 84, 101, 114, 110, 13, 10, 0xC3, 0xA9, 13, 10];
        File.WriteAllBytes(path, bytes);
        var capture = new RecycleCapture(path);
        try
        {
            reportPhase("moving the synthetic file to the Recycle Bin");
            var service = new WindowsRecycleBinService
            {
                ProgressSinkFactory = () => Marshal.GetComInterfaceForObject(capture, typeof(IFileOperationProgressSink))
            };
            service.MoveToRecycleBinAsync(path).GetAwaiter().GetResult();
            Assert.False(File.Exists(path));
            Assert.True(capture.Called, "Windows did not report the outcome of the synthetic delete.");
            Marshal.ThrowExceptionForHR(capture.DeleteResult);
            Marshal.ThrowExceptionForHR(capture.CaptureResult);
            Assert.NotEqual(nint.Zero, capture.ItemId);
            reportPhase("invoking the Windows Shell restore verb");
            Assert.False(File.Exists(path));
            RestoreCapturedItem(capture.ItemId);
            reportPhase("waiting for the synthetic file to be restored");
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!File.Exists(path) && DateTime.UtcNow < deadline) Thread.Sleep(50);
            Assert.True(File.Exists(path), "Windows did not restore the test-owned recycled file.");
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            reportPhase("releasing Shell objects and cleaning the synthetic file");
            if (capture.ItemId != 0) Marshal.FreeCoTaskMem(capture.ItemId);
            if (File.Exists(path)) File.Delete(path);
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
    }

    [SupportedOSPlatform("windows")]
    private static unsafe void RestoreCapturedItem(nint itemId)
    {
        Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2));
        nint item = 0, contextMenu = 0, menu = 0, verb = 0;
        int menuError;
        try
        {
            item = CreateRecycleNamespaceItem(itemId);
            var handler = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5");
            var menuInterface = new Guid("000214e4-0000-0000-c000-000000000046");
            var itemTable = *(nint**)item;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, Guid*, nint*, int>)itemTable[3])(
                item, 0, &handler, &menuInterface, &contextMenu));
            menu = CreatePopupMenu();
            if (menu == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            var menuTable = *(nint**)contextMenu;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, int>)menuTable[3])(
                contextMenu, menu, 0, 1, 0x7fff, 0));
            verb = Marshal.StringToCoTaskMemAnsi("undelete");
            var info = new InvokeCommandInfo { Size = (uint)sizeof(InvokeCommandInfo), Verb = verb, Show = 1 };
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, InvokeCommandInfo*, int>)menuTable[4])(contextMenu, &info));
        }
        finally
        {
            if (verb != 0) Marshal.FreeCoTaskMem(verb);
            menuError = menu != 0 && !DestroyMenu(menu) ? Marshal.GetLastWin32Error() : 0;
            Release(contextMenu);
            Release(item);
            CoUninitialize();
        }
        if (menuError != 0) throw new Win32Exception(menuError);
    }

    [SupportedOSPlatform("windows")]
    private static unsafe nint CreateRecycleNamespaceItem(nint physicalItemId)
    {
        Marshal.ThrowExceptionForHR(SHGetNameFromIDList(physicalItemId, 0x80058000, out var itemName));
        nint folderItem = 0, folder = 0, childId = 0;
        try
        {
            var path = Marshal.PtrToStringUni(itemName) ?? throw new IOException("Windows returned no recycled-item path.");
            var folderId = new Guid("b7534046-3ecb-4c18-be4e-64cd4cb7d6ac");
            var itemInterface = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
            Marshal.ThrowExceptionForHR(SHGetKnownFolderItem(in folderId, 0, 0, in itemInterface, out folderItem));
            var handler = new Guid("3981e224-f559-11d3-8e3a-00c04f6837d5");
            var folderInterface = new Guid("000214e6-0000-0000-c000-000000000046");
            var folderItemTable = *(nint**)folderItem;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, Guid*, nint*, int>)folderItemTable[3])(
                folderItem, 0, &handler, &folderInterface, &folder));
            var folderTable = *(nint**)folder;
            fixed (char* name = path)
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint, char*, uint*, nint*, uint*, int>)folderTable[3])(
                    folder, 0, 0, name, null, &childId, null));
            Marshal.ThrowExceptionForHR(SHCreateItemWithParent(0, folder, childId, in itemInterface, out var result));
            try
            {
                var resultTable = *(nint**)result;
                nint resultName = 0;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)resultTable[5])(result, 0x80058000, &resultName));
                try
                {
                    if (!string.Equals(path, Marshal.PtrToStringUni(resultName), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The Recycle Bin resolved a different item; no restore was attempted.");
                }
                finally { if (resultName != 0) Marshal.FreeCoTaskMem(resultName); }
                return result;
            }
            catch { Release(result); throw; }
        }
        finally
        {
            if (itemName != 0) Marshal.FreeCoTaskMem(itemName);
            if (childId != 0) Marshal.FreeCoTaskMem(childId);
            Release(folder);
            Release(folderItem);
        }
    }

    private static unsafe void Release(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)instance)[2])(instance);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeCommandInfo
    {
        public uint Size;
        public uint Mask;
        public nint Window;
        public nint Verb;
        public nint Parameters;
        public nint Directory;
        public int Show;
        public uint HotKey;
        public nint Icon;
    }

    [ComVisible(true)]
    [Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint destination, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint destination, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
        [PreserveSig] int PreNewItem(uint flags, nint destination, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint destination, nint name, nint templateName, uint attributes, int result, nint created);
        [PreserveSig] int UpdateProgress(uint total, uint completed);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleCapture(string expectedPath) : IFileOperationProgressSink
    {
        public bool Called { get; private set; }
        public int DeleteResult { get; private set; }
        public int CaptureResult { get; private set; }
        public nint ItemId { get; private set; }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => 0;
        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
        public int PreMoveItem(uint flags, nint item, nint destination, nint name) => 0;
        public int PostMoveItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
        public int PreCopyItem(uint flags, nint item, nint destination, nint name) => 0;
        public int PostCopyItem(uint flags, nint item, nint destination, nint name, int result, nint created) => 0;
        public int PreDeleteItem(uint flags, nint item) => 0;
        public unsafe int PostDeleteItem(uint flags, nint item, int result, nint created)
        {
            if (Called)
            {
                CaptureResult = unchecked((int)0x8000ffff);
                return 0;
            }
            Called = true;
            DeleteResult = result;
            if (result >= 0 && created != 0)
            {
                nint sourceName = 0;
                var table = *(nint**)item;
                CaptureResult = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)table[5])(item, 0x80058000, &sourceName);
                if (CaptureResult < 0) return 0;
                try
                {
                    if (!string.Equals(expectedPath, Marshal.PtrToStringUni(sourceName), StringComparison.OrdinalIgnoreCase))
                    {
                        CaptureResult = unchecked((int)0x80070057);
                        return 0;
                    }
                }
                finally { if (sourceName != 0) Marshal.FreeCoTaskMem(sourceName); }
                CaptureResult = SHGetIDListFromObject(created, out var itemId);
                ItemId = itemId;
            }
            return 0;
        }
        public int PreNewItem(uint flags, nint destination, nint name) => 0;
        public int PostNewItem(uint flags, nint destination, nint name, nint templateName, uint attributes, int result, nint created) => 0;
        public int UpdateProgress(uint total, uint completed) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll")] private static extern int SHGetIDListFromObject(nint item, out nint itemId);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(nint itemId, uint kind, out nint name);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderItem(in Guid folderId, uint flags, nint token, in Guid iid, out nint item);
    [DllImport("shell32.dll")] private static extern int SHCreateItemWithParent(nint parentId, nint parent, nint childId, in Guid iid, out nint item);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(nint menu);
}
