using ZoneCore.Device;
using ZoneCore.Hid;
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
    public const string KeyHidDeadzone = "hid-deadzone", KeyHidTrigger = "hid-trigger", KeyHidVibration = "hid-vibration",
        KeyHidLed = "hid-led", KeyHidColors0 = "hid-colors0", KeyHidColors1 = "hid-colors1";
    public static readonly string[] AllKeys =
    {
        KeyTdp, KeyEpp, KeyPowerMode, KeyBrightness, KeyVolume,
        KeyHidDeadzone, KeyHidTrigger, KeyHidVibration, KeyHidLed, KeyHidColors0, KeyHidColors1,
    };

    public sealed record VolumeState(int Percent, bool Muted);
    public sealed record LedState(byte Brightness, LightEffect Effect, LightSpeed Speed);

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

    // Controller firmware settings (volatile until ZoneGamepad.SaveConfig).
    public void SetStickDeadzone(ZoneGamepad g, StickDeadzone d) { Store.CaptureIfAbsent(KeyHidDeadzone, g.GetStickDeadzone); g.SetStickDeadzone(d); }
    public void SetTriggerDeadzone(ZoneGamepad g, TriggerDeadzone d) { Store.CaptureIfAbsent(KeyHidTrigger, g.GetTriggerDeadzone); g.SetTriggerDeadzone(d); }
    public void SetVibration(ZoneGamepad g, Vibration v) { Store.CaptureIfAbsent(KeyHidVibration, g.GetVibration); g.SetVibration(v); }

    public void SetLed(ZoneGamepad g, byte? brightness, LightEffect? effect, LightSpeed? speed)
    {
        Store.CaptureIfAbsent(KeyHidLed, () => ReadLed(g));
        if (effect is { } e) g.SetLightEffect(e);
        if (speed is { } s) g.SetLightSpeed(s);
        if (brightness is { } b) g.SetLedBrightness(b);
    }

    public void SetLedColors(ZoneGamepad g, int set, IReadOnlyList<Rgb> colors)
    {
        Store.CaptureIfAbsent(set == 0 ? KeyHidColors0 : KeyHidColors1, () => g.GetLedColors(set));
        g.SetLedColors(set, colors);
    }

    /// <summary>Restore key for one button's mapping, e.g. "hid-map-M1".</summary>
    public static string KeyHidMap(PadButton b) => "hid-map-" + b.ToString().ToLowerInvariant();

    public void SetButtonMap(ZoneGamepad g, PadButton source, ButtonMapping map)
    {
        Store.CaptureIfAbsent(KeyHidMap(source), () => g.GetButtonMap(source).Raw);
        g.SetButtonMap(source, map);
    }

    public static LedState ReadLed(ZoneGamepad g) => new(g.GetLedBrightness(), g.GetLightEffect(), g.GetLightSpeed());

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
                    KeyHidDeadzone when Store.TryGet<StickDeadzone>(key, out var dz) => Hid(g => g.SetStickDeadzone(dz), $"stick deadzone {dz}"),
                    KeyHidTrigger when Store.TryGet<TriggerDeadzone>(key, out var td) => Hid(g => g.SetTriggerDeadzone(td), $"trigger deadzone {td}"),
                    KeyHidVibration when Store.TryGet<Vibration>(key, out var vb) => Hid(g => g.SetVibration(vb), $"vibration {vb}"),
                    KeyHidLed when Store.TryGet<LedState>(key, out var led) => Hid(g => { g.SetLightEffect(led.Effect); g.SetLightSpeed(led.Speed); g.SetLedBrightness(led.Brightness); }, $"LED {led}"),
                    KeyHidColors0 or KeyHidColors1 when Store.TryGet<Rgb[]>(key, out var cols) => Hid(g => g.SetLedColors(key == KeyHidColors0 ? 0 : 1, cols), $"LED colours {string.Join(" ", cols.Select(c => c.ToString()))}"),
                    _ when key.StartsWith("hid-map-") && Enum.TryParse<PadButton>(key[8..], true, out var pb) && Store.TryGet<byte[]>(key, out var raw)
                        => Hid(g => g.SetButtonMap(pb, new ButtonMapping { Raw = raw }), $"button {pb} -> {new ButtonMapping { Raw = raw }}"),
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

    private static string Hid(Action<ZoneGamepad> a, string text)
    {
        using var g = ZoneGamepad.Open();
        a(g);
        return text;
    }
}
