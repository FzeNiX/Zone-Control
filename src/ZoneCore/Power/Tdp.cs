using System.Diagnostics;
using System.Runtime.InteropServices;
using ZoneCore.Ec;

namespace ZoneCore.Power;

/// <summary>APU power limits in watts. Sustained (STAPM), fast (PPT fast) and slow (PPT slow).</summary>
public sealed record TdpLimits(double Stapm, double Fast, double Slow)
{
    public static TdpLimits All(double watts) => new(watts, watts, watts);
    public override string ToString() => $"stapm={Stapm:0.#}W fast={Fast:0.#}W slow={Slow:0.#}W";
}

public sealed record TdpReading(TdpLimits Limits, double? StapmValue, double? FastValue, double? SlowValue,
    double? TctlTemp, double? TctlLimit, double? SocPower, double? GfxClockMhz, string Family, uint TableVersion,
    string Backend = "");

internal interface ITdpBackend : IDisposable
{
    string Name { get; }
    TdpReading Read();
    void Apply(TdpLimits limits);
}

/// <summary>
/// APU power limits (TDP). Two backends:
/// <list type="bullet">
/// <item><b>pawnio</b> (preferred): PawnIO's signed RyzenSMU module — SMU mailbox registers and the PM table are
/// accessed inside the PawnIO driver; no WinRing0, no inpoutx64. Used on Phoenix / Phoenix2 / Hawk Point.</item>
/// <item><b>ryzenadj</b> (fallback): libryzenadj with WinRing0 + inpoutx64.</item>
/// </list>
/// Selection: environment variable ZONE_TDP_BACKEND = auto (default) | pawnio | ryzenadj.
/// Requires administrator rights. Not thread safe; create, use, dispose.
/// <para>
/// IMPORTANT (ryzenadj backend): libryzenadj maps the SMU power table through inpoutx64.sys, which keeps ONE global
/// section handle. Two processes holding mappings at the same time made it close the wrong handle → bugcheck 0x93
/// (INVALID_KERNEL_HANDLE, seen on the ZONE 2026-12-01). Every instance therefore holds the machine-wide mutex
/// <see cref="MutexName"/> for its whole lifetime: keep instances short-lived (open, use, dispose), never cache one.
/// The same rule is kept for the PawnIO backend so both can never run at once.
/// </para>
/// </summary>
public sealed class TdpController : IDisposable
{
    /// <summary>Hard safety range enforced by ZoneCore regardless of caller (ZOTAC ZONE: 8–30 W).</summary>
    public const double MinWatts = 8, MaxWatts = 30;

    public const string MutexName = @"Global\ZoneControl.RyzenAdj";

    private readonly ITdpBackend _b;
    private Mutex? _mutex;

    /// <param name="waitMs">How long to wait for another ZoneControl process to finish with the SMU.</param>
    public TdpController(int waitMs = 10000)
    {
        _mutex = AcquireMutex(waitMs);
        try
        {
            var pref = (Environment.GetEnvironmentVariable("ZONE_TDP_BACKEND") ?? "auto").Trim().ToLowerInvariant();
            if (pref == "ryzenadj") _b = new RyzenAdjBackend();
            else if (pref == "pawnio") _b = PawnSmuBackend.Open() ?? throw new ZoneException("PawnIO RyzenSMU backend unavailable on this CPU.");
            else _b = TryPawn() ?? (ITdpBackend)new RyzenAdjBackend();
        }
        catch
        {
            ReleaseMutex();
            throw;
        }
    }

    private static ITdpBackend? TryPawn()
    {
        try { return PawnSmuBackend.Open(); }
        catch (Exception) { return null; } // module/driver missing or refused: fall back to libryzenadj
    }

    public string Backend => _b.Name;

    public TdpReading Read() => _b.Read() with { Backend = _b.Name };

    public TdpLimits ReadLimits() => Read().Limits;

    /// <summary>Applies limits (each must be within [MinWatts, MaxWatts]). Throws if the SMU rejects any of them.</summary>
    public void Apply(TdpLimits limits)
    {
        Validate(limits);
        _b.Apply(limits);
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

    private static Mutex AcquireMutex(int waitMs)
    {
        var sec = new System.Security.AccessControl.MutexSecurity();
        foreach (var sid in new[] { System.Security.Principal.WellKnownSidType.LocalSystemSid, System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                new System.Security.Principal.SecurityIdentifier(sid, null),
                System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        Mutex m;
        try { m = System.Threading.MutexAcl.Create(false, MutexName, out _, sec); }
        catch (UnauthorizedAccessException) { throw new ZoneException("Needs administrator rights (SMU lock)."); }
        try
        {
            if (!m.WaitOne(waitMs)) { m.Dispose(); throw new ZoneException("The SMU is busy in another ZoneControl process."); }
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

    public void Dispose()
    {
        _b?.Dispose();
        ReleaseMutex();
    }
}

/// <summary>libryzenadj (WinRing0 + inpoutx64).</summary>
internal sealed class RyzenAdjBackend : ITdpBackend
{
    private static readonly string[] Families =
    {
        "Raven", "Picasso", "Renoir", "Cezanne", "Dali", "Lucienne", "VanGogh", "Rembrandt", "Mendocino",
        "Phoenix", "HawkPoint", "DragonRange", "KrackanPoint", "StrixPoint", "StrixHalo", "FireRange",
    };

    private IntPtr _ry;
    private readonly bool _tableOk;

    public string Name => "ryzenadj";

    public RyzenAdjBackend()
    {
        try { _ry = RyzenAdjNative.init_ryzenadj(); }
        catch (DllNotFoundException e)
        {
            throw new ZoneException("libryzenadj.dll not found next to the executable (run tools/fetch-ryzenadj.ps1).", e);
        }
        if (_ry == IntPtr.Zero)
            throw new ZoneException("init_ryzenadj failed (needs administrator rights and a supported AMD APU).");
        _tableOk = RyzenAdjNative.init_table(_ry) == 0;
    }

    private string Family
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

    public void Apply(TdpLimits limits)
    {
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

    public void Dispose()
    {
        if (_ry != IntPtr.Zero) { RyzenAdjNative.cleanup_ryzenadj(_ry); _ry = IntPtr.Zero; }
    }
}

/// <summary>
/// PawnIO RyzenSMU module. The MP1 mailbox (where the power-limit messages go on Phoenix/Hawk Point) is driven through
/// the module's SMU register read/write (allowed range 0x3B10xxx); the PM table through its resolve/update/read calls.
/// Mailbox and message numbers are the public ones also used by RyzenAdj: MP1 msg 0x3B10528, response 0x3B10578,
/// args 0x3B10998; 0x14 = STAPM, 0x15 = fast, 0x16 = slow (mW). PM table: limits/values at 0x00..0x14 (W),
/// tctl limit 0x40 / value 0x44 on table 0x4C0009.
/// </summary>
internal sealed class PawnSmuBackend : ITdpBackend
{
    private const uint Mp1Msg = 0x3B10528, Mp1Rsp = 0x3B10578, Mp1Args = 0x3B10998;
    private const uint MsgStapm = 0x14, MsgFast = 0x15, MsgSlow = 0x16;
    private static readonly Dictionary<ulong, string> Supported = new() { [23] = "Phoenix", [24] = "Phoenix2", [30] = "HawkPoint" };

    /// <summary>Convention shared with LibreHardwareMonitor and other tools around PCI/SMU access.</summary>
    private const string PciMutexName = @"Global\Access_PCI";

    private readonly PawnIo _io;
    private readonly Mutex _pci;
    private readonly string _family;
    private uint _tableVersion;
    private bool _tableResolved;

    public string Name => "pawnio";

    private PawnSmuBackend(PawnIo io, Mutex pci, string family) { _io = io; _pci = pci; _family = family; }

    /// <summary>Null when the CPU is not one this backend has been validated for.</summary>
    public static PawnSmuBackend? Open()
    {
        var io = PawnIo.Load("RyzenSMU.bin");
        try
        {
            var code = io.Execute("ioctl_get_code_name", Array.Empty<ulong>(), 1)[0];
            if (!Supported.TryGetValue(code, out var family)) { io.Dispose(); return null; }
            return new PawnSmuBackend(io, new Mutex(false, PciMutexName), family);
        }
        catch { io.Dispose(); throw; }
    }

    private T Pci<T>(Func<T> f)
    {
        bool owned;
        try { owned = _pci.WaitOne(2000); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned) throw new ZoneException("PCI bus busy (Access_PCI held by another tool).");
        try { return f(); }
        finally { _pci.ReleaseMutex(); }
    }

    private void W(uint reg, uint val) => _io.Execute("ioctl_write_smu_register", new ulong[] { reg, val }, 0);
    private uint R(uint reg) => (uint)_io.Execute("ioctl_read_smu_register", new ulong[] { reg }, 1)[0];

    /// <summary>One MP1 mailbox transaction. Returns the SMU response code (1 = OK).</summary>
    private uint Mp1(uint msg, uint arg0) => Pci(() =>
    {
        W(Mp1Rsp, 0);
        W(Mp1Args, arg0);
        for (uint i = 1; i < 6; i++) W(Mp1Args + 4 * i, 0);
        W(Mp1Msg, msg);
        var sw = Stopwatch.StartNew();
        uint rsp;
        while ((rsp = R(Mp1Rsp)) == 0)
        {
            if (sw.ElapsedMilliseconds > 1000) throw new ZoneException($"SMU message 0x{msg:X2} timed out.");
            Thread.SpinWait(200);
        }
        return rsp;
    });

    private static string RspText(uint rsp) => rsp switch
    {
        1 => "ok", 0xFF => "failed", 0xFE => "unknown command", 0xFD => "rejected (prerequisite)", 0xFC => "rejected (busy)",
        _ => $"response 0x{rsp:X}",
    };

    public void Apply(TdpLimits limits)
    {
        var errors = new List<string>();
        void Do(string name, uint msg, double w)
        {
            uint rsp = Mp1(msg, (uint)Math.Round(w * 1000));
            if (rsp != 1) errors.Add($"{name}: {RspText(rsp)}");
        }
        Do("fast", MsgFast, limits.Fast);
        Do("slow", MsgSlow, limits.Slow);
        Do("stapm", MsgStapm, limits.Stapm);
        if (errors.Count > 0) throw new ZoneException("SMU: " + string.Join("; ", errors));
    }

    public TdpReading Read()
    {
        var bytes = Pci(() =>
        {
            if (!_tableResolved)
            {
                var r = _io.Execute("ioctl_resolve_pm_table", Array.Empty<ulong>(), 2);
                _tableVersion = (uint)r[0];
                if (r.Length < 2 || r[1] == 0) throw new ZoneException("SMU did not return a PM table address.");
                _tableResolved = true;
            }
            _io.Execute("ioctl_update_pm_table", Array.Empty<ulong>(), 0);
            var q = _io.Execute("ioctl_read_pm_table", Array.Empty<ulong>(), 16); // first 128 bytes
            return MemoryMarshal.AsBytes(q.AsSpan()).ToArray();
        });
        double F(int off) => Math.Round(BitConverter.ToSingle(bytes, off), 2);
        double? N(int off) { var v = BitConverter.ToSingle(bytes, off); return float.IsNaN(v) ? null : Math.Round(v, 2); }
        bool known = _tableVersion is >= 0x004C0006 and <= 0x004C0009;
        return new TdpReading(new TdpLimits(F(0x0), F(0x8), F(0x10)), N(0x4), N(0xC), N(0x14),
            known ? N(0x44) : null, known ? N(0x40) : null, null, null, _family, _tableVersion);
    }

    public void Dispose()
    {
        _io.Dispose();
        _pci.Dispose();
    }
}
