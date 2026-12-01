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
/// READ-ONLY for now. ZOTAC's DatabaseService reads 0x44B every second through WinRing0 without any lock, so two
/// address sequences can interleave; for reads that only yields a wrong value, but a write could land on the
/// wrong address. Writes stay disabled until that service is replaced.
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
