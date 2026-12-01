using System.IO;
using System.Text.Json;

namespace ZonePanel;

/// <summary>zonepanel.json next to the exe. Missing/invalid file → defaults.</summary>
public sealed class PanelConfig
{
    /// <summary>Panel width in layout units (before <see cref="UiScale"/>).</summary>
    public int Width { get; set; } = 460;
    /// <summary>
    /// The panel's own scale: 1 layout unit = UiScale physical pixels. Windows display scaling (150%) is ignored,
    /// so this alone decides how big the panel is. Physical width = Width × UiScale.
    /// </summary>
    public double UiScale { get; set; } = 1.76;

    [System.Text.Json.Serialization.JsonIgnore]
    public int PhysicalWidth => (int)Math.Round(Width * UiScale);
    public string Side { get; set; } = "right";
    public double TdpMin { get; set; } = 8;
    public double TdpMax { get; set; } = 28;
    public double[] TdpPresets { get; set; } = { 8, 12, 15, 20, 25, 28 };
    /// <summary>Swallow F18 of the ZOTAC key combo so the original QuickSetting does not open as well.</summary>
    public bool CaptureZotacKey { get; set; } = true;
    public bool HideOnDeactivate { get; set; } = true;
    public bool Gamepad { get; set; } = true;
    public bool ReapplyTdpOnResume { get; set; } = true;
    public bool Use24hClock { get; set; } = true;
    /// <summary>"auto" (Windows display language), "vi" or "en".</summary>
    public string Language { get; set; } = "auto";
    /// <summary>"dark" or "oled" (true-black background).</summary>
    public string Theme { get; set; } = "dark";
    /// <summary>Gyro aim: virtual pad + gyro on the right stick while L2 is held.</summary>
    public Gyro.GyroSettings Gyro { get; set; } = new();
    /// <summary>Controller shortcuts and the stats overlay.</summary>
    public HotkeySettings Hotkeys { get; set; } = new();
    /// <summary>What the two dials under the sticks do.</summary>
    public DialSettings Dials { get; set; } = new();

    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Writes the current settings back (used when a toggle in the panel changes a persisted option).</summary>
    public void Save()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, WriteOpts));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception) { /* read-only install dir */ }
    }

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "zonepanel.json");

    public static PanelConfig Load()
    {
        PanelConfig c;
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        if (!File.Exists(FilePath))
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(new PanelConfig(), new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase })); }
            catch (Exception) { /* read-only install dir: run with defaults */ }
        }
        try
        {
            c = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<PanelConfig>(File.ReadAllText(FilePath), opts) ?? new()
                : new();
        }
        catch (Exception) { c = new(); }

        c.Width = Math.Clamp(c.Width, 300, 900);
        c.UiScale = Math.Clamp(c.UiScale, 0.6, 3.0);
        c.TdpMin = Math.Max(c.TdpMin, ZoneCore.Power.TdpController.MinWatts);
        c.TdpMax = Math.Min(c.TdpMax, ZoneCore.Power.TdpController.MaxWatts);
        if (c.TdpMax < c.TdpMin) c.TdpMax = c.TdpMin;
        c.TdpPresets = c.TdpPresets.Where(p => p >= c.TdpMin && p <= c.TdpMax).Distinct().OrderBy(p => p).ToArray();
        return c;
    }
}
