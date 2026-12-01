using System.Management;
using System.Runtime.InteropServices;

namespace ZoneCore.Device;

public sealed record BatteryInfo(
    bool Present, int? Percent, bool? AcOnline, bool? Charging,
    int? RemainingSeconds, int? ChargeRateMw, int? DischargeRateMw, int? VoltageMv,
    int? RemainingMwh, int? FullChargeMwh, int? DesignMwh);

public static partial class Battery
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    public static BatteryInfo Read()
    {
        if (!GetSystemPowerStatus(out var s)) throw new ZoneException("GetSystemPowerStatus failed.");
        bool present = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
        int? pct = s.BatteryLifePercent == 255 ? null : s.BatteryLifePercent;
        bool? ac = s.ACLineStatus switch { 0 => false, 1 => true, _ => null };
        bool? charging = (s.BatteryFlag & 8) != 0;
        int? remaining = s.BatteryLifeTime < 0 ? null : s.BatteryLifeTime;

        int? chargeRate = null, dischargeRate = null, voltage = null, remMwh = null, fullMwh = null, designMwh = null;
        try
        {
            foreach (ManagementObject o in Query("SELECT * FROM BatteryStatus"))
            {
                chargeRate = ToInt(o["ChargeRate"]);
                dischargeRate = ToInt(o["DischargeRate"]);
                voltage = ToInt(o["Voltage"]);
                remMwh = ToInt(o["RemainingCapacity"]);
                if (o["Charging"] is bool c) charging = c;
                break;
            }
            foreach (ManagementObject o in Query("SELECT * FROM BatteryFullChargedCapacity"))
            { fullMwh = ToInt(o["FullChargedCapacity"]); break; }
            foreach (ManagementObject o in Query("SELECT * FROM BatteryStaticData"))
            { designMwh = ToInt(o["DesignedCapacity"]); break; }
        }
        catch (ManagementException) { /* WMI battery classes are optional */ }

        return new BatteryInfo(present, pct, ac, charging, remaining, chargeRate, dischargeRate, voltage, remMwh, fullMwh, designMwh);
    }

    private static ManagementObjectCollection Query(string wql) =>
        new ManagementObjectSearcher(@"root\WMI", wql).Get();

    private static int? ToInt(object? v) => v is null ? null : Convert.ToInt32(v);
}
