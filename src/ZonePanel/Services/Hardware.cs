using System.Security.Principal;
using ZoneCore;
using ZoneCore.Device;
using ZoneCore.Hid;
using ZoneCore.Ec;
using ZoneCore.Ipc;
using ZoneCore.Power;

namespace ZonePanel.Services;

public sealed record Snapshot(
    BatteryInfo? Battery, int? Brightness, VolumeInfo? Speaker, VolumeInfo? Mic,
    PowerModeKind? PowerMode, AcDc? Epp);

public sealed record PadSnapshot(Vibration Vibration, StickDeadzone Deadzone, ZoneSettings.LedState Led, Rgb Color);

/// <summary>
/// All hardware access goes through here, serialized on a background thread so the UI never blocks
/// (WMI brightness and RyzenAdj calls can take tens of ms).
/// </summary>
public sealed class Hardware : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ZoneSettings _settings = new();

    public static bool IsElevated { get; } =
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Last TDP the user applied in this session (re-applied after resume).</summary>
    public double? LastAppliedTdp { get; private set; }

    public async Task<T> Run<T>(Func<T> f)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(f).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public Task Run(Action a) => Run<object?>(() => { a(); return null; });

    public Task<Snapshot> ReadAsync() => Run(() => new Snapshot(
        Try(Battery.Read), Try(() => (int?)Brightness.Get()),
        Try(() => Volume.Get(AudioFlow.Render)), Try(() => Volume.Get(AudioFlow.Capture)),
        Try(() => (PowerModeKind?)PowerMode.Get()), Try(() => Epp.Read().Epp)));

    /// <summary>True when ZoneService is running: TDP goes through it and needs no admin rights here.</summary>
    public static bool ServiceAvailable => ServiceClient.IsRunning();

    /// <summary>TDP can be changed: via ZoneService, or directly when this process is elevated.</summary>
    public static bool TdpAvailable => ServiceAvailable || IsElevated;

    /// <summary>Last fan reading delivered by ZoneService with a status call (null without the service).</summary>
    public FanReading? LastFan { get; private set; }
    /// <summary>"Auto" / "Fixed" / "Curve" from ZoneService, null without it.</summary>
    public string? LastFanMode { get; private set; }
    /// <summary>TDP ZoneService keeps applied (null = not managing), from the last status call.</summary>
    public double? LastDesiredTdp { get; private set; }

    /// <summary>ZoneService stops managing TDP and puts back the limit from before it first changed it.</summary>
    public Task ClearTdpAsync() => Run(() => { ServiceClient.CallChecked(new ServiceRequest("tdp.clear")); });
    public int? LastFanFixedDuty { get; private set; }

    public Task SetFanAsync(string mode, int? duty) => Run(() =>
    {
        var r = ServiceClient.CallChecked(new ServiceRequest("fan.set", FanMode: mode, FanDuty: duty));
        LastFan = r.Fan; LastFanMode = r.FanMode; LastFanFixedDuty = r.FanFixedDuty;
    });

    /// <summary>Current SMU limits, or null with <paramref name="error"/> explaining why.</summary>
    public Task<(TdpReading? reading, string? error)> ReadTdpAsync() => Run<(TdpReading?, string?)>(() =>
    {
        if (ServiceAvailable)
        {
            try
            {
                var r = ServiceClient.CallChecked(new ServiceRequest("status"));
                LastFan = r.Fan; LastFanMode = r.FanMode; LastFanFixedDuty = r.FanFixedDuty; LastDesiredTdp = r.DesiredTdp;
                return (r.Tdp, null);
            }
            catch (ZoneException e) { if (!IsElevated) return (null, e.Message); }
        }
        if (!IsElevated) return (null, "Cần quyền admin để đọc/đặt TDP");
        try
        {
            using var t = new TdpController(waitMs: 2000); // short-lived: see TdpController remarks
            return (t.Read(), null);
        }
        catch (Exception e) when (e is ZoneException or DllNotFoundException or EntryPointNotFoundException)
        {
            return (null, e.Message);
        }
    });

    public Task SetTdpAsync(double watts) => Run(() =>
    {
        if (ServiceAvailable)
        {
            // The service keeps it applied (resume, drift), so the panel no longer needs to.
            ServiceClient.CallChecked(new ServiceRequest("tdp.set", watts));
            LastAppliedTdp = null;
            return;
        }
        _settings.SetTdp(TdpLimits.All(watts));
        LastAppliedTdp = watts;
    });

    public Task SetEppAsync(uint epp) => Run(() => _settings.SetEpp(new AcDc(epp, epp)));
    public Task SetPowerModeAsync(PowerModeKind mode) => Run(() => _settings.SetPowerMode(mode));
    public Task SetBrightnessAsync(int v) => Run(() => Brightness.Set(v));
    public Task SetVolumeAsync(int v) => Run(() => Volume.Set(v, v > 0 ? false : null, AudioFlow.Render));
    public Task SetMuteAsync(AudioFlow flow, bool mute) => Run(() => Volume.Set(null, mute, flow));

    /// <summary>Restores TDP/EPP/power mode captured before the first change (shared logic with zonectl).</summary>
    public Task<IReadOnlyList<string>> RestorePerformanceAsync() => Run<IReadOnlyList<string>>(() =>
    {
        LastAppliedTdp = null;
        var lines = new List<string>();
        if (ServiceAvailable)
        {
            var r = ServiceClient.CallChecked(new ServiceRequest("tdp.clear"));
            if (!string.IsNullOrEmpty(r.Error)) lines.Add("service " + r.Error);
            ServiceClient.CallChecked(new ServiceRequest("fan.set", FanMode: "auto"));
            lines.Add("fan: auto");
        }
        lines.AddRange(_settings.Restore(new[] { ZoneSettings.KeyTdp, ZoneSettings.KeyEpp, ZoneSettings.KeyPowerMode }));
        return lines;
    });

    // ───────── controller firmware (HID) ─────────

    private ZoneGamepad? _pad;

    /// <summary>Runs <paramref name="f"/> with the controller, reopening it once if the handle went stale (sleep, replug).</summary>
    private T WithPad<T>(Func<ZoneGamepad, T> f)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _pad ??= ZoneGamepad.Open();
                return f(_pad);
            }
            catch (Exception e) when (attempt == 0 && e is ZoneException or System.IO.IOException)
            {
                _pad?.Dispose();
                _pad = null;
            }
        }
    }

    private Task Pad(Action<ZoneGamepad> a) => Run(() => WithPad<object?>(g => { a(g); return null; }));

    public Task<PadSnapshot> ReadPadAsync() => Run(() => WithPad(g =>
        new PadSnapshot(g.GetVibration(), g.GetStickDeadzone(), ZoneSettings.ReadLed(g), g.GetLedColors(0)[0])));

    public Task SetVibrationAsync(byte v) => Pad(g => _settings.SetVibration(g, new Vibration(v, v)));

    /// <summary>Sets the inner (centre) dead zone of both sticks, keeping the outer values.</summary>
    public Task SetInnerDeadzoneAsync(byte v) => Pad(g =>
    {
        var cur = g.GetStickDeadzone();
        _settings.SetStickDeadzone(g, cur with { LeftInner = v, RightInner = v });
    });

    public Task SetLedAsync(byte? brightness, LightEffect? effect, LightSpeed? speed) => Pad(g => _settings.SetLed(g, brightness, effect, speed));

    public Task SetLedColorAsync(Rgb c) => Pad(g =>
    {
        var all = Enumerable.Repeat(c, 10).ToList();
        _settings.SetLedColors(g, 0, all);
        _settings.SetLedColors(g, 1, all);
    });

    public Task SavePadAsync() => Pad(g => g.SaveConfig());

    public Task<ButtonMapping> GetButtonMapAsync(PadButton b) => Run(() => WithPad(g => g.GetButtonMap(b)));

    public Task SetButtonMapAsync(PadButton b, ButtonMapping m) => Pad(g => _settings.SetButtonMap(g, b, m));

    /// <summary>Factory mapping for one button (original value is still kept for "restore").</summary>
    public Task ResetButtonMapAsync(PadButton b) => Pad(g => _settings.SetButtonMap(g, b, ButtonMapping.Default(b)));

    /// <summary>Puts back every button mapping changed since it was first captured (mappings only).</summary>
    public Task<IReadOnlyList<string>> RestoreMapsAsync() => Run<IReadOnlyList<string>>(() =>
    {
        _pad?.Dispose();
        _pad = null;
        return _settings.Restore(Enum.GetValues<PadButton>().Select(ZoneSettings.KeyHidMap))
            .Where(l => !l.EndsWith("nothing stored")).ToList();
    });

    public Task<IReadOnlyList<string>> RestorePadAsync()
    {
        // Restore opens its own handle; release ours first so they don't interleave.
        return Run(() =>
        {
            _pad?.Dispose();
            _pad = null;
            return _settings.Restore(new[]
            {
                ZoneSettings.KeyHidVibration, ZoneSettings.KeyHidDeadzone, ZoneSettings.KeyHidLed,
                ZoneSettings.KeyHidColors0, ZoneSettings.KeyHidColors1,
            }.Concat(Enum.GetValues<PadButton>().Select(ZoneSettings.KeyHidMap)));
        });
    }

    private static T? Try<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception) { return default; }
    }

    public void Dispose()
    {
        _pad?.Dispose();
        _pad = null;
    }
}
