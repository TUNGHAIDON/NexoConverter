using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NexoConverter.App.Controls;

/// <summary>
/// One Windows "Open" dialog for both kinds of input: pick a .zip with Open, or press the extra
/// "Use this folder" button to take the folder that is open (or selected) in the dialog.
/// Built on IFileOpenDialog + IFileDialogCustomize (Vista+ common item dialog).
/// </summary>
public static class SourcePicker
{
    private const int ButtonId = 0x501;

    /// <summary>Returns the chosen .zip file or folder, or null when cancelled.</summary>
    public static string? Show(Window? owner, string title, string folderButton, string zipFilterName, string? initialFolder, string pattern = "*.zip")
    {
        var dialog = (IFileOpenDialog)new FileOpenDialogRCW();
        var events = new Events(dialog);
        uint cookie = 0;
        try
        {
            dialog.SetTitle(title);
            dialog.SetFileTypes(2, new[]
            {
                new COMDLG_FILTERSPEC { pszName = $"{zipFilterName} ({pattern})", pszSpec = pattern },
                new COMDLG_FILTERSPEC { pszName = "*.*", pszSpec = "*.*" },
            });
            dialog.GetOptions(out var opts);
            dialog.SetOptions(opts | FOS.FORCEFILESYSTEM | FOS.PATHMUSTEXIST | FOS.FILEMUSTEXIST);
            if (initialFolder != null && Directory.Exists(initialFolder)
                && SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, typeof(IShellItem).GUID, out var folder) == 0)
                dialog.SetFolder(folder);
            ((IFileDialogCustomize)dialog).AddPushButton(ButtonId, folderButton);
            dialog.Advise(events, out cookie);

            var hwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
            int hr = dialog.Show(hwnd);
            if (events.Folder != null) return events.Folder;
            if (hr != 0) return null;
            dialog.GetResult(out var item);
            return PathOf(item);
        }
        finally
        {
            if (cookie != 0) try { dialog.Unadvise(cookie); } catch { }
            Marshal.FinalReleaseComObject(dialog);
        }
    }

    private static string? PathOf(IShellItem? item)
    {
        if (item == null) return null;
        try
        {
            item.GetDisplayName(SIGDN.FILESYSPATH, out var p);
            try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
        }
        catch { return null; }
    }

    private sealed class Events : IFileDialogEvents, IFileDialogControlEvents
    {
        private readonly IFileOpenDialog _dialog;
        public string? Folder;
        public Events(IFileOpenDialog d) => _dialog = d;

        public void OnButtonClicked(IFileDialogCustomize pfdc, int dwIDCtl)
        {
            if (dwIDCtl != ButtonId) return;
            string? path = null;
            // a folder selected in the list wins over the folder that is open
            try { _dialog.GetCurrentSelection(out var sel); var p = PathOf(sel); if (p != null && Directory.Exists(p)) path = p; } catch { }
            if (path == null) try { _dialog.GetFolder(out var f); path = PathOf(f); } catch { }
            if (path == null || !Directory.Exists(path)) return;
            Folder = path;
            _dialog.Close(0);
        }

        public int OnFileOk(IFileDialog pfd) => 0;
        public int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder) => 0;
        public void OnFolderChange(IFileDialog pfd) { }
        public void OnSelectionChange(IFileDialog pfd) { }
        public void OnShareViolation(IFileDialog pfd, IShellItem psi, out int pResponse) => pResponse = 0;
        public void OnTypeChange(IFileDialog pfd) { }
        public void OnOverwrite(IFileDialog pfd, IShellItem psi, out int pResponse) => pResponse = 0;
        public void OnItemSelected(IFileDialogCustomize pfdc, int dwIDCtl, int dwIDItem) { }
        public void OnCheckButtonToggled(IFileDialogCustomize pfdc, int dwIDCtl, bool bChecked) { }
        public void OnControlActivating(IFileDialogCustomize pfdc, int dwIDCtl) { }
    }

    // ------------------------------------------------------------------ COM interop
    [Flags]
    public enum FOS : uint { FORCEFILESYSTEM = 0x40, PATHMUSTEXIST = 0x800, FILEMUSTEXIST = 0x1000 }
    public enum SIGDN : uint { FILESYSPATH = 0x80058000 }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct COMDLG_FILTERSPEC { public string pszName; public string pszSpec; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem ppv);

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogRCW { }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(SIGDN sigdnName, out IntPtr ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IFileDialogEvents pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(FOS fos);
        void GetOptions(out FOS pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOpenDialog : IFileDialog
    {
        // IFileDialog methods repeated (COM interop needs the full vtable in the derived interface)
        [PreserveSig] new int Show(IntPtr parent);
        new void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] COMDLG_FILTERSPEC[] rgFilterSpec);
        new void SetFileTypeIndex(uint iFileType);
        new void GetFileTypeIndex(out uint piFileType);
        new void Advise(IFileDialogEvents pfde, out uint pdwCookie);
        new void Unadvise(uint dwCookie);
        new void SetOptions(FOS fos);
        new void GetOptions(out FOS pfos);
        new void SetDefaultFolder(IShellItem psi);
        new void SetFolder(IShellItem psi);
        new void GetFolder(out IShellItem ppsi);
        new void GetCurrentSelection(out IShellItem ppsi);
        new void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        new void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        new void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        new void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        new void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        new void GetResult(out IShellItem ppsi);
        new void AddPlace(IShellItem psi, int fdap);
        new void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        new void Close(int hr);
        new void SetClientGuid(ref Guid guid);
        new void ClearClientData();
        new void SetFilter(IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialogCustomize
    {
        void EnableOpenDropDown(int dwIDCtl);
        void AddMenu(int dwIDCtl, [MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void AddPushButton(int dwIDCtl, [MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
    }

    [ComImport, Guid("973510db-7d7f-452b-8975-74a85828d354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialogEvents
    {
        [PreserveSig] int OnFileOk(IFileDialog pfd);
        [PreserveSig] int OnFolderChanging(IFileDialog pfd, IShellItem psiFolder);
        void OnFolderChange(IFileDialog pfd);
        void OnSelectionChange(IFileDialog pfd);
        void OnShareViolation(IFileDialog pfd, IShellItem psi, out int pResponse);
        void OnTypeChange(IFileDialog pfd);
        void OnOverwrite(IFileDialog pfd, IShellItem psi, out int pResponse);
    }

    [ComImport, Guid("36116642-D713-4b97-9B83-7484A9D00433"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialogControlEvents
    {
        void OnItemSelected(IFileDialogCustomize pfdc, int dwIDCtl, int dwIDItem);
        void OnButtonClicked(IFileDialogCustomize pfdc, int dwIDCtl);
        void OnCheckButtonToggled(IFileDialogCustomize pfdc, int dwIDCtl, [MarshalAs(UnmanagedType.Bool)] bool bChecked);
        void OnControlActivating(IFileDialogCustomize pfdc, int dwIDCtl);
    }
}
