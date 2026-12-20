using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NexoConverter.App.Controls;

/// <summary>
/// Windows remembers the size and the maximized state of the file/folder dialogs per exe, so once one was maximized
/// (or saved larger than the screen) every later one opens filling the screen and cannot be moved or resized. This
/// watches the app's own dialogs (#32770) as they appear and opens them restored, inside the screen, centred.
/// </summary>
public static class DialogPlacement
{
    private static WinEventProc? _proc;   // kept alive: the hook calls it

    public static void Install()
    {
        _proc = OnEvent;
        SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, (uint)Environment.ProcessId, 0, WINEVENT_OUTOFCONTEXT);
    }

    private static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || GetParent(hwnd) != IntPtr.Zero && GetWindow(hwnd, GW_OWNER) == IntPtr.Zero) return;
        var cls = new StringBuilder(16);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() != "#32770") return;
        try { Fit(hwnd); } catch (Exception e) { Debug.WriteLine(e); }
    }

    private static void Fit(IntPtr hwnd)
    {
        if (IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref mi) || !GetWindowRect(hwnd, out var r)) return;
        var wa = mi.rcWork;
        int waW = wa.Right - wa.Left, waH = wa.Bottom - wa.Top, w = r.Right - r.Left, h = r.Bottom - r.Top;
        bool tooBig = w >= waW - 8 || h >= waH - 8;
        bool outside = r.Left < wa.Left - 8 || r.Top < wa.Top - 8 || r.Right > wa.Right + 8 || r.Bottom > wa.Bottom + 8;
        if (!tooBig && !outside) return;
        if (tooBig) { w = waW * 7 / 10; h = waH * 3 / 4; }
        else { w = Math.Min(w, waW); h = Math.Min(h, waH); }
        SetWindowPos(hwnd, IntPtr.Zero, wa.Left + (waW - w) / 2, wa.Top + (waH - h) / 2, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    private const uint EVENT_OBJECT_SHOW = 0x8002, WINEVENT_OUTOFCONTEXT = 0;
    private const int SW_RESTORE = 9, MONITOR_DEFAULTTONEAREST = 2;
    private const uint GW_OWNER = 4, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
}
