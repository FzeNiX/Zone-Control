using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ZonePanel.Services;

/// <summary>
/// Settings applied while a game runs. Every field is optional: null = "leave as it is".
/// Buttons maps a PadButton name to the raw 32-byte firmware block (hex), so a mapping is restored exactly.
/// </summary>
public sealed class GameProfile
{
    public double? Tdp { get; set; }
    /// <summary>Baseline only: ZoneService was not holding any TDP, so "restore" means letting go (tdp.clear).</summary>
    public bool? TdpUnmanaged { get; set; }
    public string? PowerMode { get; set; }
    public uint? Epp { get; set; }
    public string? FanMode { get; set; }
    public int? FanDuty { get; set; }
    public bool? GyroEnabled { get; set; }
    public string? GyroActivation { get; set; }
    public double? GyroFullScaleDps { get; set; }
    public bool? GyroInvertX { get; set; }
    public bool? GyroInvertY { get; set; }
    public Dictionary<string, string>? Buttons { get; set; }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Tdp is double t) parts.Add($"TDP {t:0.#} W");
        if (TdpUnmanaged == true) parts.Add("TDP default");
        if (PowerMode != null) parts.Add(PowerMode);
        if (Epp is uint e) parts.Add($"EPP {e}");
        if (FanMode != null) parts.Add("fan " + FanMode + (FanMode == "Fixed" && FanDuty is int d ? $" {d}%" : ""));
        if (GyroEnabled is bool g) parts.Add(g ? $"gyro {GyroActivation}" : "gyro off");
        if (Buttons is { Count: > 0 } b) parts.Add($"{b.Count} btn");
        return string.Join(" · ", parts);
    }
}

/// <summary>profiles.json next to the exe: exe name (lower case, e.g. "eldenring.exe") → profile.</summary>
public sealed class GameProfileStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "profiles.json");

    public Dictionary<string, GameProfile> Games { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public static GameProfileStore Load()
    {
        var s = new GameProfileStore();
        try
        {
            if (File.Exists(FilePath))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, GameProfile>>(File.ReadAllText(FilePath), Json);
                if (d != null) s.Games = new Dictionary<string, GameProfile>(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception) { /* broken file: start empty, keep the file for the user to look at */ }
        return s;
    }

    public void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Games, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}

/// <summary>Foreground-window → process name, and "is this process still running".</summary>
public static partial class GameDetector
{
    /// <summary>Processes that are never treated as games (shell, launchers, overlays, ourselves).</summary>
    private static readonly HashSet<string> Ignore = new(StringComparer.OrdinalIgnoreCase)
    {
        "zonepanel.exe", "explorer.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe",
        "searchapp.exe", "applicationframehost.exe", "textinputhost.exe", "lockapp.exe", "dwm.exe", "taskmgr.exe",
        "steam.exe", "steamwebhelper.exe", "gamebar.exe", "gamebarftserver.exe", "xboxpcapp.exe", "epicgameslauncher.exe",
        "systemsettings.exe", "msedge.exe", "chrome.exe", "firefox.exe", "windowsterminal.exe", "cmd.exe",
        "powershell.exe", "pwsh.exe", "conhost.exe", "rtss.exe", "playnite.desktopapp.exe", "playnite.fullscreenapp.exe",
    };

    [LibraryImport("user32.dll")] private static partial IntPtr GetForegroundWindow();
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>Exe name ("game.exe") of the foreground window, or null for ignored/unknown processes.</summary>
    public static string? ForegroundExe()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            var exe = p.ProcessName + ".exe";
            return Ignore.Contains(exe) ? null : exe.ToLowerInvariant();
        }
        catch (Exception) { return null; }
    }

    public static bool IsRunning(string exe)
    {
        var name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        var procs = Process.GetProcessesByName(name);
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }
}
