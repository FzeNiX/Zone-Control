namespace ZoneCore.Power;

/// <summary>AC/DC pair of a power setting index in the active power scheme.</summary>
public sealed record AcDc(uint Ac, uint Dc)
{
    public override string ToString() => $"AC={Ac} DC={Dc}";
}

public sealed record EppReading(Guid Scheme, AcDc Epp, AcDc Epp1);

/// <summary>
/// Processor energy performance preference (0 = max performance … 100 = max efficiency) in the active power scheme.
/// PERFEPP is class-0 cores, PERFEPP1 class-1 cores; both are written so the value applies regardless of core class.
/// Note: the Windows power-mode overlay can still bias the effective EPP on top of the scheme value.
/// </summary>
public static class Epp
{
    public static readonly Guid SubProcessor = new("54533251-82be-4824-96c1-47b60b740d00");
    public static readonly Guid PerfEpp = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
    public static readonly Guid PerfEpp1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");

    public static EppReading Read()
    {
        var scheme = PowrProf.GetActiveScheme();
        return new EppReading(scheme, ReadPair(scheme, PerfEpp), ReadPair(scheme, PerfEpp1));
    }

    /// <summary>Writes EPP into <paramref name="scheme"/> (default: the active scheme).</summary>
    public static void Write(AcDc epp, AcDc? epp1 = null, Guid? scheme = null)
    {
        Validate(epp);
        epp1 ??= epp;
        Validate(epp1);
        var active = PowrProf.GetActiveScheme();
        var target = scheme ?? active;
        WritePair(target, PerfEpp, epp);
        WritePair(target, PerfEpp1, epp1);
        if (target != active) return;
        // Re-activating the scheme makes the new index take effect immediately.
        uint rc = PowrProf.PowerSetActiveScheme(IntPtr.Zero, active);
        if (rc != 0) throw new ZoneException($"PowerSetActiveScheme failed ({rc}).");
    }

    public static void Validate(AcDc v)
    {
        if (v.Ac > 100 || v.Dc > 100) throw new ZoneException("EPP must be 0–100.");
    }

    private static AcDc ReadPair(Guid scheme, Guid setting)
    {
        uint rc1 = PowrProf.PowerReadACValueIndex(IntPtr.Zero, scheme, SubProcessor, setting, out var ac);
        uint rc2 = PowrProf.PowerReadDCValueIndex(IntPtr.Zero, scheme, SubProcessor, setting, out var dc);
        if (rc1 != 0 || rc2 != 0) throw new ZoneException($"Reading power setting {setting} failed ({rc1}/{rc2}).");
        return new AcDc(ac, dc);
    }

    private static void WritePair(Guid scheme, Guid setting, AcDc v)
    {
        uint rc1 = PowrProf.PowerWriteACValueIndex(IntPtr.Zero, scheme, SubProcessor, setting, v.Ac);
        uint rc2 = PowrProf.PowerWriteDCValueIndex(IntPtr.Zero, scheme, SubProcessor, setting, v.Dc);
        if (rc1 != 0 || rc2 != 0) throw new ZoneException($"Writing power setting {setting} failed ({rc1}/{rc2}).");
    }
}
