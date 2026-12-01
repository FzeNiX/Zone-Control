using System.Security.Principal;
using ZoneCore;
using ZoneCore.Device;
using ZoneCore.Power;

namespace ZonePanel.Services;

public sealed record Snapshot(
    BatteryInfo? Battery, int? Brightness, VolumeInfo? Speaker, VolumeInfo? Mic,
    PowerModeKind? PowerMode, AcDc? Epp);

/// <summary>
/// All hardware access goes through here, serialized on a background thread so the UI never blocks
/// (WMI brightness and RyzenAdj calls can take tens of ms).
/// </summary>
public sealed class Hardware : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ZoneSettings _settings = new();
    private TdpController? _tdp;
    private string? _tdpError;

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

    /// <summary>Current SMU limits, or null with <paramref name="error"/> explaining why.</summary>
    public Task<(TdpReading? reading, string? error)> ReadTdpAsync() => Run<(TdpReading?, string?)>(() =>
    {
        if (!IsElevated) return (null, "Cần quyền admin để đọc/đặt TDP");
        try
        {
            _tdp ??= new TdpController();
            return (_tdp.Read(), null);
        }
        catch (Exception e) when (e is ZoneException or DllNotFoundException or EntryPointNotFoundException)
        {
            _tdp?.Dispose(); _tdp = null;
            _tdpError = e.Message;
            return (null, _tdpError);
        }
    });

    public Task SetTdpAsync(double watts) => Run(() =>
    {
        _settings.SetTdp(TdpLimits.All(watts));
        LastAppliedTdp = watts;
    });

    public Task SetEppAsync(uint epp) => Run(() => _settings.SetEpp(new AcDc(epp, epp)));
    public Task SetPowerModeAsync(PowerModeKind mode) => Run(() => _settings.SetPowerMode(mode));
    public Task SetBrightnessAsync(int v) => Run(() => Brightness.Set(v));
    public Task SetVolumeAsync(int v) => Run(() => Volume.Set(v, v > 0 ? false : null, AudioFlow.Render));
    public Task SetMuteAsync(AudioFlow flow, bool mute) => Run(() => Volume.Set(null, mute, flow));

    /// <summary>Restores TDP/EPP/power mode captured before the first change (shared logic with zonectl).</summary>
    public Task<IReadOnlyList<string>> RestorePerformanceAsync() => Run(() =>
    {
        LastAppliedTdp = null;
        return _settings.Restore(new[] { ZoneSettings.KeyTdp, ZoneSettings.KeyEpp, ZoneSettings.KeyPowerMode });
    });

    private static T? Try<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception) { return default; }
    }

    public void Dispose()
    {
        _tdp?.Dispose();
        _tdp = null;
    }
}
