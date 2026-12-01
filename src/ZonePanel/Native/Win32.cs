using System.Runtime.InteropServices;

namespace ZonePanel.Native;

internal static partial class Win32
{
    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000, WS_EX_TOPMOST = 0x8;
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOZORDER = 0x4, SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1;
    public const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static partial IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static partial IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    public static partial IntPtr MonitorFromPoint(POINT pt, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [LibraryImport("user32.dll")]
    public static partial IntPtr GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [LibraryImport("kernel32.dll")]
    public static partial uint GetCurrentThreadId();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool doAttach);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool BringWindowToTop(IntPtr hwnd);

    /// <summary>Full bounds of the primary monitor, in physical pixels.</summary>
    public static RECT PrimaryMonitor()
    {
        var mon = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);
        return mi.rcMonitor;
    }

    /// <summary>Work area (excludes taskbar) of the primary monitor, in physical pixels.</summary>
    public static RECT PrimaryWorkArea()
    {
        var mon = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(mon, ref mi);
        return mi.rcWork;
    }

    /// <summary>
    /// Brings our window to the foreground even when we are not the foreground process
    /// (we are woken by a low-level hook, which does not grant foreground rights).
    /// </summary>
    public static void ForceForeground(IntPtr hwnd)
    {
        if (SetForegroundWindow(hwnd)) return;
        var fg = GetForegroundWindow();
        uint fgThread = GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        if (fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true))
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
            AttachThreadInput(me, fgThread, false);
        }
    }

    /// <summary>Undocumented user32 export: z-band of a window (1 = default desktop, 2 = UIAccess, higher = immersive/system).</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowBand(IntPtr hwnd, out uint band);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hwnd, int cmd);

    /// <summary>Diagnostics: "band/visible" of top-level windows owned by processes named <paramref name="processName"/>.</summary>
    public static string BandsOf(string processName)
    {
        var pids = System.Diagnostics.Process.GetProcessesByName(processName).Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        if (pids.Count == 0) return "not running";
        var bands = new SortedDictionary<string, int>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pids.Contains(pid) && IsWindowVisible(h) && GetWindowBand(h, out var b))
            {
                var key = $"band {b}";
                bands[key] = bands.TryGetValue(key, out var n) ? n + 1 : 1;
            }
            return true;
        }, IntPtr.Zero);
        return bands.Count == 0 ? "no visible windows" : string.Join(", ", bands.Select(kv => $"{kv.Key} x{kv.Value}"));
    }

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr token, int cls, out int value, int len, out int ret);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    /// <summary>True when this process runs with the UIAccess token flag (set by ZoneService when it starts us).</summary>
    public static bool HasUiAccess()
    {
        if (!OpenProcessToken(GetCurrentProcess(), 8 /*TOKEN_QUERY*/, out var t)) return false;
        return GetTokenInformation(t, 26 /*TokenUIAccess*/, out var v, 4, out _) && v != 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string? name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    /// <summary>Undocumented: like CreateWindowEx with an explicit z-band (UIAccess processes may ask for band 2).</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowInBand(uint exStyle, IntPtr clsAtom, string? name, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param, uint band);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort GlobalFindAtom(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort GlobalAddAtom(string name);

    /// <summary>Diagnostics: which band a plain topmost window and a CreateWindowInBand(2) window end up in.</summary>
    public static string BandProbe()
    {
        const uint WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_POPUP = 0x80000000;
        var sb = new System.Text.StringBuilder();
        var h = CreateWindowEx(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, "Static", "probe", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (h != IntPtr.Zero) { GetWindowBand(h, out var b); sb.Append($"topmost CreateWindowEx band={b}"); DestroyWindow(h); }
        else sb.Append($"CreateWindowEx failed {Marshal.GetLastWin32Error()}");
        try
        {
            var h2 = CreateWindowInBand(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, (IntPtr)0xC019 /*placeholder*/, "probe2", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 2);
            int err = Marshal.GetLastWin32Error();
            if (h2 == IntPtr.Zero)
            {
                // retry with the "Static" class name passed as a string pointer
                var p = Marshal.StringToHGlobalUni("Static");
                h2 = CreateWindowInBand(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, p, "probe2", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 2);
                err = Marshal.GetLastWin32Error();
                Marshal.FreeHGlobal(p);
            }
            if (h2 != IntPtr.Zero) { GetWindowBand(h2, out var b2); sb.Append($"; CreateWindowInBand(2) band={b2}"); DestroyWindow(h2); }
            else sb.Append($"; CreateWindowInBand(2) failed {err}");
        }
        catch (EntryPointNotFoundException) { sb.Append("; CreateWindowInBand missing"); }
        return sb.ToString();
    }

    public static void MakeToolWindow(IntPtr hwnd)
    {
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex = (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }
}
