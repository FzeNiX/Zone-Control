using System.Diagnostics;
using System.Management;
using ZoneCore;

namespace ZoneService;

/// <summary>
/// Hides the physical ZONE gamepad from games (HidHide) while ZonePanel feeds a virtual pad, and makes sure it is
/// never left hidden: cloaking is switched off when the requesting process exits (checked every 2 s), on request,
/// at service start and at service stop. Only the gamepad interfaces are in HidHide's list (HID IG_00 and the XUSB
/// MI_00 device); the keyboard/mouse collections (MI_01, where the ZOTAC button sends its key combo) stay visible.
/// The device list and the allowed app are configured once; afterwards only the global cloak switch is toggled
/// (on/off is fast; --dev-unhide on the USB device was seen to hang). HidHide's control device admits one client
/// at a time, so every CLI call is time-limited and killed if stuck.
/// </summary>
internal sealed class HideKeeper : IDisposable
{
    private static readonly string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        @"Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe");

    private readonly object _gate = new();
    private Timer? _timer;
    private int? _ownerPid;
    private List<string> _hidden = new();

    public int? OwnerPid { get { lock (_gate) return _ownerPid; } }

    public void Start()
    {
        if (!File.Exists(Cli)) { Log.Write("HidHide not installed; gyro passthrough unavailable"); return; }
        Release("service start");
        _timer = new Timer(_ => Watch(), null, 2000, 2000);
    }

    /// <summary>Hide the physical pad from everything except the process <paramref name="pid"/>.</summary>
    public IReadOnlyList<string> Hide(int pid)
    {
        lock (_gate)
        {
            if (!File.Exists(Cli)) throw new ZoneException("HidHide is not installed.");
            string exe;
            try { exe = Process.GetProcessById(pid).MainModule?.FileName ?? throw new ZoneException("cannot resolve client path"); }
            catch (ArgumentException) { throw new ZoneException($"process {pid} not found"); }

            var devices = FindPadDevices();
            if (devices.Count == 0) throw new ZoneException("ZONE gamepad devices not found.");
            var hidden = RunCli(new List<string> { "--dev-list" });
            var apps = RunCli(new List<string> { "--app-list" });
            var args = new List<string>();
            if (!apps.Contains(exe, StringComparison.OrdinalIgnoreCase)) { args.Add("--app-reg"); args.Add(Q(exe)); }
            foreach (var d in devices.Where(d => !hidden.Contains(d, StringComparison.OrdinalIgnoreCase))) { args.Add("--dev-hide"); args.Add(Q(d)); }
            if (args.Count > 0) RunCli(args);
            RunCli(new List<string> { "--cloak-on" });
            _ownerPid = pid;
            _hidden = devices;
            Log.Write($"gamepad hidden for pid {pid} ({exe}): {string.Join(", ", devices)}");
            return devices;
        }
    }

    public void Release(string why)
    {
        lock (_gate)
        {
            try
            {
                RunCli(new List<string> { "--cloak-off" });
                if (_ownerPid != null || why != "service start") Log.Write($"gamepad visible again ({why})");
            }
            catch (Exception e) { Log.Write($"HidHide release failed ({why}): {e.Message}"); }
            _ownerPid = null;
            _hidden = new();
        }
    }

    private void Watch()
    {
        int? pid;
        lock (_gate) pid = _ownerPid;
        if (pid is not int p) return;
        bool alive;
        try { using var proc = Process.GetProcessById(p); alive = !proc.HasExited; }
        catch (ArgumentException) { alive = false; }
        if (!alive) Release($"owner pid {p} exited");
    }

    /// <summary>Device instance paths of the gamepad-facing interfaces of the ZONE controller.</summary>
    private static List<string> FindPadDevices()
    {
        var list = new List<string>();
        using var s = new ManagementObjectSearcher(
            @"SELECT DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'HID\\VID_1EE9&PID_1590&IG_00%' OR DeviceID LIKE 'USB\\VID_1EE9&PID_1590&MI_00%'");
        foreach (ManagementObject o in s.Get()) if (o["DeviceID"] is string id) list.Add(id);
        return list;
    }

    private static string Q(string s) => "\"" + s + "\"";

    /// <summary>Runs HidHideCLI with stdin closed and a hard 10 s limit; returns stdout.</summary>
    private static string RunCli(List<string> args)
    {
        var psi = new ProcessStartInfo(Cli, string.Join(" ", args))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi) ?? throw new ZoneException("cannot start HidHideCLI");
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(10000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new ZoneException($"HidHideCLI {string.Join(" ", args)} timed out (killed)");
        }
        p.WaitForExit();
        if (p.ExitCode != 0) throw new ZoneException($"HidHideCLI exit {p.ExitCode}: {errTask.Result.Trim()}");
        return outTask.Result;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        if (File.Exists(Cli)) Release("service stop");
    }
}
