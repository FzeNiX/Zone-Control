using System.Runtime.InteropServices;

namespace ZoneCore.Power;

/// <summary>
/// P/Invoke declarations for libryzenadj (https://github.com/FlyGoat/RyzenAdj, LGPL-3.0),
/// written from the public header ryzenadj.h. Exports use __stdcall (irrelevant on x64).
/// Power values are in mW for setters and W for getters.
/// </summary>
internal static partial class RyzenAdjNative
{
    private const string Lib = "libryzenadj.dll";

    public const int ADJ_ERR_FAM_UNSUPPORTED = -1;
    public const int ADJ_ERR_SMU_TIMEOUT = -2;
    public const int ADJ_ERR_SMU_UNSUPPORTED = -3;
    public const int ADJ_ERR_SMU_REJECTED = -4;
    public const int ADJ_ERR_MEMORY_ACCESS = -5;

    [LibraryImport(Lib)] public static partial IntPtr init_ryzenadj();
    [LibraryImport(Lib)] public static partial void cleanup_ryzenadj(IntPtr ry);
    [LibraryImport(Lib)] public static partial int get_cpu_family(IntPtr ry);
    [LibraryImport(Lib)] public static partial int init_table(IntPtr ry);
    [LibraryImport(Lib)] public static partial int refresh_table(IntPtr ry);
    [LibraryImport(Lib)] public static partial uint get_table_ver(IntPtr ry);

    [LibraryImport(Lib)] public static partial int set_stapm_limit(IntPtr ry, uint mW);
    [LibraryImport(Lib)] public static partial int set_fast_limit(IntPtr ry, uint mW);
    [LibraryImport(Lib)] public static partial int set_slow_limit(IntPtr ry, uint mW);

    [LibraryImport(Lib)] public static partial float get_stapm_limit(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_stapm_value(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_fast_limit(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_fast_value(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_slow_limit(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_slow_value(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_tctl_temp(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_tctl_temp_value(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_apu_skin_temp_limit(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_apu_skin_temp_value(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_gfx_clk(IntPtr ry);
    [LibraryImport(Lib)] public static partial float get_soc_power(IntPtr ry);

    public static string ErrorText(int code) => code switch
    {
        0 => "ok",
        ADJ_ERR_FAM_UNSUPPORTED => "CPU family not supported",
        ADJ_ERR_SMU_TIMEOUT => "SMU timeout",
        ADJ_ERR_SMU_UNSUPPORTED => "SMU command not supported",
        ADJ_ERR_SMU_REJECTED => "SMU rejected the value",
        ADJ_ERR_MEMORY_ACCESS => "memory access error",
        _ => $"error {code}",
    };
}
