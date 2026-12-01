using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ZoneService;

/// <summary>
/// Starts ZonePanel in the active console session, as the signed-in user (never as SYSTEM), and restarts it if it
/// is missing — checked every 10 s and right after logon/unlock. This does not depend on Explorer's startup-apps
/// handling, which is postponed while the Xbox full-screen experience is the front end (seen: 25 min late).
/// When the user quits the panel on purpose (pipe "panel.quit"), that session is left alone until its next
/// logon/unlock. Settings: %ProgramData%\ZoneControl\launcher.json { "Enabled": true, "Path": "..." }.
/// </summary>
internal sealed class PanelLauncher : IDisposable
{
    private sealed class Settings
    {
        public bool Enabled { get; set; } = true;
        public string Path { get; set; } = @"C:\Tools\zonepanel\zonepanel.exe";
        public string Arguments { get; set; } = "--hidden";
        /// <summary>
        /// Start the panel with the UIAccess token flag so its topmost windows live in the UIAccess z-band, above the
        /// Xbox full-screen experience (like the on-screen keyboard). Only a TCB-privileged caller (this SYSTEM service)
        /// can set the flag, so no code-signing certificate is needed.
        /// </summary>
        public bool UiAccess { get; set; } = true;
    }

    private readonly object _gate = new();
    private readonly HashSet<uint> _quitSessions = new();
    private Settings _s = new();
    private Timer? _timer;
    private DateTime _lastLaunch = DateTime.MinValue;

    public void Start()
    {
        var path = System.IO.Path.Combine(Log.Dir, "launcher.json");
        try
        {
            if (File.Exists(path)) _s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new();
            else File.WriteAllText(path, JsonSerializer.Serialize(_s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { Log.Write("launcher.json unreadable, using defaults: " + e.Message); }
        Log.Write($"PanelLauncher: enabled={_s.Enabled} path={_s.Path}");
        if (_s.Enabled) _timer = new Timer(_ => Check("watchdog"), null, 5000, 10000);
    }

    /// <summary>Logon / unlock / console connect: forget an earlier "quit" and make sure the panel runs.</summary>
    public void OnSessionChange(uint sessionId, string why)
    {
        lock (_gate) _quitSessions.Remove(sessionId);
        if (_s.Enabled) Task.Delay(3000).ContinueWith(_ => Check(why));
    }

    /// <summary>The user closed the panel on purpose: do not restart it in that session for now.</summary>
    public void UserQuit(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            lock (_gate) _quitSessions.Add((uint)p.SessionId);
            Log.Write($"panel quit by user in session {p.SessionId}; not restarting until next logon/unlock");
        }
        catch (ArgumentException) { }
    }

    private void Check(string why)
    {
        lock (_gate)
        {
            try
            {
                uint sid = WTSGetActiveConsoleSessionId();
                if (sid == 0xFFFFFFFF || sid == 0 || _quitSessions.Contains(sid)) return;
                if (!File.Exists(_s.Path)) return;
                if (Process.GetProcessesByName("zonepanel").Any(p => { using (p) return p.SessionId == sid; })) return;
                if ((DateTime.UtcNow - _lastLaunch).TotalSeconds < 15) return; // give a fresh start time to come up
                if (!WTSQueryUserToken(sid, out var userToken)) return; // nobody signed in on the console
                try
                {
                    _lastLaunch = DateTime.UtcNow;
                    int pid = LaunchAsUser(userToken, _s.Path, _s.Arguments, _s.UiAccess);
                    Log.Write($"panel started in session {sid} (pid {pid}, uiAccess={_s.UiAccess}, {why})");
                }
                finally { CloseHandle(userToken); }
            }
            catch (Exception e) { Log.Write($"panel launch failed ({why}): {e.Message}"); }
        }
    }

    private static int LaunchAsUser(IntPtr userToken, string exe, string args, bool uiAccess)
    {
        if (!DuplicateTokenEx(userToken, 0x02000000 /*MAXIMUM_ALLOWED*/, IntPtr.Zero, 2 /*SecurityImpersonation*/, 1 /*TokenPrimary*/, out var primary))
            throw new InvalidOperationException($"DuplicateTokenEx failed ({Marshal.GetLastWin32Error()})");
        if (uiAccess)
        {
            int one = 1;
            if (!SetTokenInformation(primary, 26 /*TokenUIAccess*/, ref one, sizeof(int)))
                Log.Write($"TokenUIAccess not set ({Marshal.GetLastWin32Error()}); starting without it");
        }
        IntPtr env = IntPtr.Zero;
        try
        {
            CreateEnvironmentBlock(out env, primary, false);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            var cmd = $"\"{exe}\" {args}";
            const uint CREATE_UNICODE_ENVIRONMENT = 0x400, CREATE_NO_WINDOW = 0x08000000;
            if (!CreateProcessAsUser(primary, null, cmd, IntPtr.Zero, IntPtr.Zero, false,
                    CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW, env, System.IO.Path.GetDirectoryName(exe), ref si, out var pi))
                throw new InvalidOperationException($"CreateProcessAsUser failed ({Marshal.GetLastWin32Error()})");
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return pi.dwProcessId;
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            CloseHandle(primary);
        }
    }

    public void Dispose() => _timer?.Dispose();

    // ── native ──
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attrs, int impersonation, int type, out IntPtr newToken);
    [DllImport("userenv.dll", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll")] private static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? app, string cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref int info, int length);
}
