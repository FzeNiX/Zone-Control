namespace ZoneCore.Power;

/// <summary>APU power limits in watts. Sustained (STAPM), fast (PPT fast) and slow (PPT slow).</summary>
public sealed record TdpLimits(double Stapm, double Fast, double Slow)
{
    public static TdpLimits All(double watts) => new(watts, watts, watts);
    public override string ToString() => $"stapm={Stapm:0.#}W fast={Fast:0.#}W slow={Slow:0.#}W";
}

public sealed record TdpReading(TdpLimits Limits, double? StapmValue, double? FastValue, double? SlowValue,
    double? TctlTemp, double? TctlLimit, double? SocPower, double? GfxClockMhz, string Family, uint TableVersion);

/// <summary>
/// TDP control through libryzenadj. Requires administrator rights (the library uses the WinRing0 driver
/// for SMU/PCI access). Not thread safe; create, use, dispose.
/// <para>
/// IMPORTANT: libryzenadj maps the SMU power table through inpoutx64.sys, which keeps ONE global section handle.
/// Two processes holding mappings at the same time made it close the wrong handle → bugcheck 0x93
/// (INVALID_KERNEL_HANDLE, seen on the ZONE 2026-12-01). Therefore every instance holds the machine-wide mutex
/// <see cref="MutexName"/> for its whole lifetime: keep instances short-lived (open, use, dispose), never cache one.
/// </para>
/// </summary>
public sealed class TdpController : IDisposable
{
    /// <summary>Hard safety range enforced by ZoneCore regardless of caller (ZOTAC ZONE: 8–30 W).</summary>
    public const double MinWatts = 8, MaxWatts = 30;

    private static readonly string[] Families =
    {
        "Raven", "Picasso", "Renoir", "Cezanne", "Dali", "Lucienne", "VanGogh", "Rembrandt", "Mendocino",
        "Phoenix", "HawkPoint", "DragonRange", "KrackanPoint", "StrixPoint", "StrixHalo", "FireRange",
    };

    public const string MutexName = @"Global\ZoneControl.RyzenAdj";

    private IntPtr _ry;
    private bool _tableOk;
    private Mutex? _mutex;

    /// <param name="waitMs">How long to wait for another ZoneControl process to finish with RyzenAdj.</param>
    public TdpController(int waitMs = 10000)
    {
        _mutex = AcquireMutex(waitMs);
        try
        {
            try
            {
                _ry = RyzenAdjNative.init_ryzenadj();
            }
            catch (DllNotFoundException e)
            {
                throw new ZoneException("libryzenadj.dll not found next to the executable (run tools/fetch-ryzenadj.ps1).", e);
            }
            if (_ry == IntPtr.Zero)
                throw new ZoneException("init_ryzenadj failed (needs administrator rights and a supported AMD APU).");
            _tableOk = RyzenAdjNative.init_table(_ry) == 0;
        }
        catch
        {
            ReleaseMutex();
            throw;
        }
    }

    private static Mutex AcquireMutex(int waitMs)
    {
        var sec = new System.Security.AccessControl.MutexSecurity();
        foreach (var sid in new[] { System.Security.Principal.WellKnownSidType.LocalSystemSid, System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                new System.Security.Principal.SecurityIdentifier(sid, null),
                System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        Mutex m;
        try { m = System.Threading.MutexAcl.Create(false, MutexName, out _, sec); }
        catch (UnauthorizedAccessException) { throw new ZoneException("Needs administrator rights (RyzenAdj lock)."); }
        try
        {
            if (!m.WaitOne(waitMs)) { m.Dispose(); throw new ZoneException("RyzenAdj is busy in another ZoneControl process."); }
        }
        catch (AbandonedMutexException) { /* previous owner died; we own it now */ }
        return m;
    }

    private void ReleaseMutex()
    {
        if (_mutex == null) return;
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* not owned by this thread */ }
        _mutex.Dispose();
        _mutex = null;
    }

    public string Family
    {
        get
        {
            int f = RyzenAdjNative.get_cpu_family(_ry);
            return f >= 0 && f < Families.Length ? Families[f] : $"unknown({f})";
        }
    }

    public TdpReading Read()
    {
        if (!_tableOk || RyzenAdjNative.refresh_table(_ry) != 0)
            throw new ZoneException("Cannot read the SMU power table (refresh_table failed).");

        static double? N(float v) => float.IsNaN(v) ? null : Math.Round(v, 2);
        var limits = new TdpLimits(
            Math.Round(RyzenAdjNative.get_stapm_limit(_ry), 2),
            Math.Round(RyzenAdjNative.get_fast_limit(_ry), 2),
            Math.Round(RyzenAdjNative.get_slow_limit(_ry), 2));
        return new TdpReading(limits,
            N(RyzenAdjNative.get_stapm_value(_ry)), N(RyzenAdjNative.get_fast_value(_ry)), N(RyzenAdjNative.get_slow_value(_ry)),
            N(RyzenAdjNative.get_tctl_temp_value(_ry)), N(RyzenAdjNative.get_tctl_temp(_ry)),
            N(RyzenAdjNative.get_soc_power(_ry)), N(RyzenAdjNative.get_gfx_clk(_ry)),
            Family, RyzenAdjNative.get_table_ver(_ry));
    }

    public TdpLimits ReadLimits() => Read().Limits;

    /// <summary>Applies limits after clamping to [MinWatts, MaxWatts]. Throws if the SMU rejects any of them.</summary>
    public void Apply(TdpLimits limits)
    {
        Validate(limits);
        // All three are attempted even if one fails, so a partial failure is reported rather than hidden.
        var errors = new List<string>();
        void Do(string name, Func<IntPtr, uint, int> fn, double w)
        {
            int rc = fn(_ry, (uint)Math.Round(w * 1000));
            if (rc != 0) errors.Add($"{name}: {RyzenAdjNative.ErrorText(rc)}");
        }
        Do("fast", RyzenAdjNative.set_fast_limit, limits.Fast);
        Do("slow", RyzenAdjNative.set_slow_limit, limits.Slow);
        Do("stapm", RyzenAdjNative.set_stapm_limit, limits.Stapm);
        if (errors.Count > 0) throw new ZoneException("RyzenAdj: " + string.Join("; ", errors));
    }

    public static void Validate(TdpLimits l)
    {
        Check(l.Stapm); Check(l.Fast); Check(l.Slow);
    }

    private static void Check(double w)
    {
        if (double.IsNaN(w) || w < MinWatts || w > MaxWatts)
            throw new ZoneException($"TDP {w} W outside the safe range {MinWatts}–{MaxWatts} W.");
    }

    public void Dispose()
    {
        if (_ry != IntPtr.Zero)
        {
            RyzenAdjNative.cleanup_ryzenadj(_ry);
            _ry = IntPtr.Zero;
        }
        ReleaseMutex();
    }
}
