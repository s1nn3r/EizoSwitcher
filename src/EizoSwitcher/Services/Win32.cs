using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace EizoSwitcher.Services;

[SupportedOSPlatform("windows")]
internal static partial class Win32
{
    // --- processes --------------------------------------------------------
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder buf, ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);

    /// <summary>The process still runs. Needs only limited query rights, so it also works for elevated programs
    /// (Process.HasExited throws "access denied" for those).</summary>
    public static bool IsProcessRunning(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == 5; // access denied (protected process): it exists
        try { return GetExitCodeProcess(h, out uint code) && code == 259 /* STILL_ACTIVE */; }
        finally { CloseHandle(h); }
    }

    public static string? ImagePath(int pid)
    {
        IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // --- windows / fullscreen --------------------------------------------
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>A Direct3D application runs in exclusive fullscreen (QUNS_RUNNING_D3D_FULL_SCREEN).</summary>
    public static bool IsExclusiveFullscreen() => SHQueryUserNotificationState(out int s) == 0 && s == 3;

    /// <summary>The window covers its whole monitor (borderless fullscreen), desktop/taskbar excluded.
    /// Maximized windows and windows with a title bar don't count: with an auto-hiding taskbar
    /// they cover the whole monitor too, which would make every maximized app a "game".</summary>
    public static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        const int GWL_STYLE = -16, WS_CAPTION = 0x00C00000;
        if (IsZoomed(hwnd) || (GetWindowLong(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return false;
        if (!GetWindowRect(hwnd, out var r)) return false;
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    /// <summary>The session runs over Remote Desktop: Windows shows virtual displays instead of the real monitors.</summary>
    public static bool IsRemoteSession() => GetSystemMetrics(0x1000 /* SM_REMOTESESSION */) != 0;

    // --- cursor -------------------------------------------------------------
    [DllImport("user32.dll")] public static extern bool ClipCursor(ref RECT r);
    [DllImport("user32.dll", EntryPoint = "ClipCursor")] private static extern bool ClipCursor(IntPtr none);
    [DllImport("user32.dll")] public static extern bool GetClipCursor(out RECT r);

    public static bool ReleaseCursor() => ClipCursor(IntPtr.Zero);

    /// <summary>Bounds of the monitor a window is on (physical pixels).</summary>
    public static RECT? MonitorBounds(IntPtr hwnd)
    {
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi) ? mi.rcMonitor : null;
    }

    /// <summary>GDI device name (\\.\DISPLAYn) of the monitor a window is on, or null.</summary>
    public static string? MonitorDevice(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        IntPtr hmon = MonitorFromWindow(hwnd, 0 /* MONITOR_DEFAULTTONULL */);
        if (hmon == IntPtr.Zero) return null;
        var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        return GetMonitorInfo(hmon, ref mi) ? mi.szDevice : null;
    }

    // --- monitors ----------------------------------------------------------
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    public delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX mi);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE dd, uint flags);
}
