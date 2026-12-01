using System.Runtime.InteropServices;

namespace ZoneCore.Power;

internal static partial class PowrProf
{
    [LibraryImport("powrprof.dll")]
    public static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, in Guid schemeGuid);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadACValueIndex(IntPtr rootPowerKey, in Guid scheme, in Guid subGroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerReadDCValueIndex(IntPtr rootPowerKey, in Guid scheme, in Guid subGroup, in Guid setting, out uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteACValueIndex(IntPtr rootPowerKey, in Guid scheme, in Guid subGroup, in Guid setting, uint value);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerWriteDCValueIndex(IntPtr rootPowerKey, in Guid scheme, in Guid subGroup, in Guid setting, uint value);

    // Undocumented but stable since Windows 10 1709 (used by the Settings power-mode slider).
    [LibraryImport("powrprof.dll")]
    public static partial uint PowerGetEffectiveOverlayScheme(out Guid overlay);

    [LibraryImport("powrprof.dll")]
    public static partial uint PowerSetActiveOverlayScheme(Guid overlay);

    [LibraryImport("kernel32.dll")]
    public static partial IntPtr LocalFree(IntPtr mem);

    public static Guid GetActiveScheme()
    {
        uint rc = PowerGetActiveScheme(IntPtr.Zero, out var p);
        if (rc != 0 || p == IntPtr.Zero) throw new ZoneException($"PowerGetActiveScheme failed ({rc}).");
        try { return Marshal.PtrToStructure<Guid>(p); }
        finally { LocalFree(p); }
    }
}
