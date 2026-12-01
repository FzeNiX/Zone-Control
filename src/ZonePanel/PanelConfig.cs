using System.IO;
using System.Text.Json;

namespace ZonePanel;

/// <summary>zonepanel.json next to the exe. Missing/invalid file → defaults.</summary>
public sealed class PanelConfig
{
    /// <summary>Panel width in PHYSICAL pixels (independent of Windows display scaling).</summary>
    public int WidthPx { get; set; } = 460;
    /// <summary>Content scale relative to 96 DPI (1.0 = 1 DIP per physical pixel). Windows scaling is ignored.</summary>
    public double UiScale { get; set; } = 1.0;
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

        c.WidthPx = Math.Clamp(c.WidthPx, 280, 1200);
        c.UiScale = Math.Clamp(c.UiScale, 0.6, 2.5);
        c.TdpMin = Math.Max(c.TdpMin, ZoneCore.Power.TdpController.MinWatts);
        c.TdpMax = Math.Min(c.TdpMax, ZoneCore.Power.TdpController.MaxWatts);
        if (c.TdpMax < c.TdpMin) c.TdpMax = c.TdpMin;
        c.TdpPresets = c.TdpPresets.Where(p => p >= c.TdpMin && p <= c.TdpMax).Distinct().OrderBy(p => p).ToArray();
        return c;
    }
}
