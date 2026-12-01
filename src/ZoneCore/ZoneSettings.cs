using ZoneCore.Device;
using ZoneCore.Power;
using ZoneCore.State;

namespace ZoneCore;

/// <summary>
/// Write path for all settings: every setter first stores the original value in the <see cref="RestoreStore"/>
/// (only the first time), then applies the new value. <see cref="Restore"/> puts originals back.
/// </summary>
public sealed class ZoneSettings
{
    public const string KeyTdp = "tdp", KeyEpp = "epp", KeyPowerMode = "powermode", KeyBrightness = "brightness", KeyVolume = "volume";
    public static readonly string[] AllKeys = { KeyTdp, KeyEpp, KeyPowerMode, KeyBrightness, KeyVolume };

    public sealed record VolumeState(int Percent, bool Muted);

    public RestoreStore Store { get; }

    public ZoneSettings(RestoreStore? store = null) => Store = store ?? new RestoreStore();

    public void SetTdp(TdpLimits limits)
    {
        TdpController.Validate(limits);
        using var tdp = new TdpController();
        Store.CaptureIfAbsent(KeyTdp, tdp.ReadLimits);
        tdp.Apply(limits);
    }

    public void SetEpp(AcDc epp, AcDc? epp1 = null)
    {
        Epp.Validate(epp);
        if (epp1 is not null) Epp.Validate(epp1);
        Store.CaptureIfAbsent(KeyEpp, Epp.Read);
        Epp.Write(epp, epp1);
    }

    public void SetPowerMode(PowerModeKind mode)
    {
        Store.CaptureIfAbsent(KeyPowerMode, PowerMode.GetOverlay);
        PowerMode.Set(mode);
    }

    public void SetBrightness(int percent)
    {
        if (percent is < 0 or > 100) throw new ZoneException("Brightness must be 0–100.");
        Store.CaptureIfAbsent(KeyBrightness, Brightness.Get);
        Brightness.Set(percent);
    }

    public void SetVolume(int? percent, bool? mute)
    {
        if (percent is < 0 or > 100) throw new ZoneException("Volume must be 0–100.");
        Store.CaptureIfAbsent(KeyVolume, () => { var v = Volume.Get(); return new VolumeState(v.Percent, v.Muted); });
        Volume.Set(percent, mute);
    }

    /// <summary>Restores the given keys (default: all stored). Returns one line per key; failed keys stay stored.</summary>
    public IReadOnlyList<string> Restore(IEnumerable<string>? keys = null)
    {
        var results = new List<string>();
        foreach (var key in (keys ?? Store.Keys).ToList())
        {
            try
            {
                string? msg = key switch
                {
                    KeyTdp when Store.TryGet<TdpLimits>(key, out var t) => Do(() => { using var c = new TdpController(); c.Apply(t); }, $"TDP {t}"),
                    KeyEpp when Store.TryGet<EppReading>(key, out var e) => Do(() => Epp.Write(e.Epp, e.Epp1, e.Scheme), $"EPP {e.Epp} (scheme {e.Scheme})"),
                    KeyPowerMode when Store.TryGet<Guid>(key, out var g) => Do(() => PowerMode.SetOverlay(g), $"power mode {PowerMode.Classify(g)} ({g})"),
                    KeyBrightness when Store.TryGet<int>(key, out var b) => Do(() => Brightness.Set(b), $"brightness {b}%"),
                    KeyVolume when Store.TryGet<VolumeState>(key, out var v) => Do(() => Volume.Set(v.Percent, v.Muted), $"volume {v.Percent}% muted={v.Muted}"),
                    _ => null,
                };
                if (msg is null) { results.Add($"{key}: nothing stored"); continue; }
                Store.Remove(key);
                results.Add($"{key}: restored {msg}");
            }
            catch (Exception ex) when (ex is ZoneException or System.Runtime.InteropServices.COMException or System.Management.ManagementException)
            {
                results.Add($"{key}: FAILED - {ex.Message}");
            }
        }
        return results;
    }

    private static string Do(Action a, string text) { a(); return text; }
}
