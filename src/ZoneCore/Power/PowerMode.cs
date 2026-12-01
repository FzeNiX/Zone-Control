namespace ZoneCore.Power;

public enum PowerModeKind { Efficiency, Balanced, Performance, Unknown }

/// <summary>Windows 11 "Power mode" (Settings › Power) = power scheme overlay.</summary>
public static class PowerMode
{
    public static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
    public static readonly Guid Balanced = Guid.Empty;
    public static readonly Guid Performance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    public static Guid GetOverlay()
    {
        uint rc = PowrProf.PowerGetEffectiveOverlayScheme(out var g);
        if (rc != 0) throw new ZoneException($"PowerGetEffectiveOverlayScheme failed ({rc}).");
        return g;
    }

    public static PowerModeKind Get() => Classify(GetOverlay());

    public static PowerModeKind Classify(Guid g) =>
        g == Efficiency ? PowerModeKind.Efficiency :
        g == Balanced ? PowerModeKind.Balanced :
        g == Performance ? PowerModeKind.Performance : PowerModeKind.Unknown;

    public static Guid ToGuid(PowerModeKind kind) => kind switch
    {
        PowerModeKind.Efficiency => Efficiency,
        PowerModeKind.Balanced => Balanced,
        PowerModeKind.Performance => Performance,
        _ => throw new ZoneException("Unknown power mode."),
    };

    public static void SetOverlay(Guid overlay)
    {
        uint rc = PowrProf.PowerSetActiveOverlayScheme(overlay);
        if (rc != 0) throw new ZoneException($"PowerSetActiveOverlayScheme failed ({rc}). Overlays only work on the Balanced plan.");
    }

    public static void Set(PowerModeKind kind) => SetOverlay(ToGuid(kind));
}
