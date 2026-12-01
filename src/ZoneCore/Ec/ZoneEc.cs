namespace ZoneCore.Ec;

public sealed record FanReading(int Rpm, int DutyRaw, int DutyPercent, bool ManualControl, int CpuTempC);

/// <summary>
/// ZOTAC ZONE embedded controller, reached through the Super I/O config ports 0x4E/0x4F using the ITE
/// "indirect EC RAM" registers: 0x2E/0x2F index/data, 0x11 = address high, 0x10 = address low, 0x12 = data.
/// Access goes through PawnIO's signed LpcIO module (slot 1 = 0x4E/0x4F) — no WinRing0.
///
/// EC RAM map (from the ZOTAC service): 0x44A fan manual-control flag, 0x44B fan duty 0–255,
/// 0x476/0x477 fan RPM high/low, 0x462 CPU temperature °C.
///
/// Writes are limited to the two fan registers (0x44A, 0x44B). ZOTAC's DatabaseService polls the same ports through
/// WinRing0 without any lock, so a write could land on the wrong address while it runs: <see cref="SetManualDuty"/>
/// refuses while that service is running.
/// Safety: manual duty is refused (or raised) when the CPU is hot; <see cref="SetAuto"/> always hands control back.
/// </summary>
public sealed class ZoneEc : IDisposable
{
    public const ushort FanControl = 0x44A, FanDuty = 0x44B, FanRpmHigh = 0x476, FanRpmLow = 0x477, CpuTemp = 0x462;

    /// <summary>Well-known mutex used by hardware tools (LibreHardwareMonitor, HWiNFO...) around ISA/LPC port access.</summary>
    private const string IsaMutexName = @"Global\Access_ISABUS.HTP.Method";

    private readonly PawnIo _io;
    private readonly Mutex _isa;

    private ZoneEc(PawnIo io, Mutex isa) { _io = io; _isa = isa; }

    public static ZoneEc Open()
    {
        var io = PawnIo.Load("LpcIO.bin");
        try
        {
            var isa = new Mutex(false, IsaMutexName);
            var ec = new ZoneEc(io, isa);
            ec.Locked(() => io.Execute("ioctl_select_slot", new ulong[] { 1 }, 0));
            return ec;
        }
        catch { io.Dispose(); throw; }
    }

    private T Locked<T>(Func<T> f)
    {
        bool owned;
        try { owned = _isa.WaitOne(1000); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned) throw new ZoneException("ISA bus is busy (another hardware tool holds Access_ISABUS).");
        try { return f(); }
        finally { _isa.ReleaseMutex(); }
    }

    private void Out(byte reg, byte val) => _io.Execute("ioctl_superio_outb", new ulong[] { reg, val }, 0);
    private byte In(byte reg) => (byte)_io.Execute("ioctl_superio_inb", new ulong[] { reg }, 1)[0];

    /// <summary>Reads one byte of EC RAM.</summary>
    public byte Read(ushort address) => Locked(() =>
    {
        Out(0x2E, 0x11); Out(0x2F, (byte)(address >> 8));
        Out(0x2E, 0x10); Out(0x2F, (byte)address);
        Out(0x2E, 0x12);
        return In(0x2F);
    });

    /// <summary>Above this CPU temperature a manual duty below <see cref="HotMinDuty"/> is raised to it.</summary>
    public const int HotTempC = 85, HotMinDuty = 80;

    private void Write(ushort address, byte value)
    {
        if (address is not (FanControl or FanDuty)) throw new ZoneException($"EC write to 0x{address:X3} is not allowed.");
        Locked(() =>
        {
            Out(0x2E, 0x11); Out(0x2F, (byte)(address >> 8));
            Out(0x2E, 0x10); Out(0x2F, (byte)address);
            Out(0x2E, 0x12); Out(0x2F, value);
            return 0;
        });
    }

    /// <summary>True while ZOTAC's service (unsynchronised EC access) is running.</summary>
    public static bool ZotacServiceRunning()
    {
        try
        {
            using var sc = new System.ServiceProcess.ServiceController("ZotacHandheldDatabaseService");
            return sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped;
        }
        catch (InvalidOperationException) { return false; } // not installed
    }

    /// <summary>Manual fan control at <paramref name="percent"/> (0–100). Returns the duty actually applied.</summary>
    public int SetManualDuty(int percent)
    {
        if (percent is < 0 or > 100) throw new ZoneException("Fan duty must be 0–100 %.");
        if (ZotacServiceRunning()) throw new ZoneException("Stop ZotacHandheldDatabaseService first (it accesses the EC without a lock).");
        int temp = Read(CpuTemp);
        if (temp >= HotTempC && percent < HotMinDuty) percent = HotMinDuty;
        Write(FanDuty, (byte)Math.Round(percent * 255 / 100.0));
        Write(FanControl, 1);
        return percent;
    }

    /// <summary>Gives fan control back to the EC's own curve.</summary>
    public void SetAuto()
    {
        if (ZotacServiceRunning()) throw new ZoneException("Stop ZotacHandheldDatabaseService first (it accesses the EC without a lock).");
        Write(FanControl, 0);
    }

    public FanReading ReadFan()
    {
        int rpm = (Read(FanRpmHigh) << 8) | Read(FanRpmLow);
        int duty = Read(FanDuty);
        return new FanReading(rpm, duty, (int)Math.Round(duty * 100 / 255.0), Read(FanControl) != 0, Read(CpuTemp));
    }

    public void Dispose()
    {
        _io.Dispose();
        _isa.Dispose();
    }
}
