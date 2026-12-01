using System.Management;

namespace ZoneCore.Device;

/// <summary>Internal panel brightness (0–100) through WMI root\WMI WmiMonitorBrightness(Methods).</summary>
public static class Brightness
{
    public static int Get()
    {
        using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
        foreach (ManagementObject o in s.Get())
            return Convert.ToInt32(o["CurrentBrightness"]);
        throw new ZoneException("No internal display with WMI brightness control.");
    }

    public static void Set(int percent)
    {
        if (percent < 0 || percent > 100) throw new ZoneException("Brightness must be 0–100.");
        using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
        foreach (ManagementObject o in s.Get())
        {
            o.InvokeMethod("WmiSetBrightness", new object[] { (uint)0, (byte)percent });
            return;
        }
        throw new ZoneException("No internal display with WMI brightness control.");
    }
}
