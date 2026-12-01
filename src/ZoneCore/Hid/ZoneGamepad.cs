namespace ZoneCore.Hid;

public sealed record GamepadInfo(ulong DeviceId, ushort Vid, ushort Pid, int LedZones, Version Firmware, Version Hardware);
/// <summary>Stick dead zones in % of travel: Inner = ignored near centre, Outer = ignored near the edge.</summary>
public sealed record StickDeadzone(byte LeftInner, byte LeftOuter, byte RightInner, byte RightOuter);
/// <summary>Trigger dead zones in %: Start = ignored at the top of travel, End = ignored at the bottom.</summary>
public sealed record TriggerDeadzone(byte LeftStart, byte LeftEnd, byte RightStart, byte RightEnd);
/// <summary>Vibration strength of the left/right motors, 0–100 (firmware bytes 2–3 of this command are unused).</summary>
public sealed record Vibration(byte Left, byte Right);
public sealed record StickCurve(byte[] Points); // 4 (x,y) pairs, 0–100
public sealed record Rgb(byte R, byte G, byte B)
{
    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    public static Rgb Parse(string s)
    {
        s = s.TrimStart('#');
        if (s.Length != 6) throw new ZoneException($"Bad colour '{s}', use RRGGBB.");
        return new Rgb(Convert.ToByte(s[..2], 16), Convert.ToByte(s[2..4], 16), Convert.ToByte(s[4..], 16));
    }
}

public enum LightEffect : byte { Rainbow = 0, Breathe = 1, Stars = 2, Fade = 3, Dance = 4, Flash = 5, Wink = 6, Random = 7, Off = 240 }
public enum LightSpeed : byte { Slow = 0, Normal = 1, Fast = 2 }

/// <summary>
/// Configuration channel of the ZOTAC ZONE controller firmware (gamepad interface mi_03, vendor collection usage 1/0,
/// 65-byte output/input reports, report ID 0). Packet layout (64 bytes after the report ID):
/// [0]=0xE1 tag, [2]=sequence, [3]=60 payload size, [4]=command, [5..61]=arguments, [62..63]=CRC-16 (big endian)
/// over bytes 4..61 (CRC-16/CCITT reflected, poly 0x8408, init 0).
/// Settings written here live in the controller until power-off; <see cref="SaveConfig"/> stores them in flash.
/// </summary>
public sealed class ZoneGamepad : IDisposable
{
    private static readonly string[][] Filters =
    {
        new[] { "vid_1ee9&pid_1590", "mi_03" },
        new[] { "vid_1e19&pid_1590", "mi_03" },
    };

    private readonly HidDevice _dev;
    private byte _seq;

    private ZoneGamepad(HidDevice dev) => _dev = dev;

    public string Path => _dev.Info.Path;

    public static ZoneGamepad Open()
    {
        foreach (var f in Filters)
            foreach (var info in HidDevice.Enumerate(f))
                if (info.UsagePage == 1 && info.Usage == 0 && info.OutputLength == 65 && info.InputLength == 65)
                    return new ZoneGamepad(HidDevice.Open(info));
        throw new ZoneException("ZOTAC ZONE controller config interface not found (VID 1EE9/1E19 PID 1590 mi_03).");
    }

    /// <summary>Lists matching HID interfaces (diagnostics).</summary>
    public static IEnumerable<HidInfo> ListInterfaces() =>
        Filters.SelectMany(f => HidDevice.Enumerate(f[0]));

    // ───────── framing ─────────

    internal static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 1) != 0 ? (crc >> 1) ^ 0x8408 : crc >> 1);
        }
        return crc;
    }

    /// <summary>Sends a command and returns the 64-byte response whose [4] == <paramref name="cmd"/> (and [5] == sub if given).</summary>
    private byte[] Transact(byte cmd, ReadOnlySpan<byte> args, int? sub = null, byte? respCmd = null)
    {
        var pkt = new byte[64];
        pkt[0] = 0xE1;
        pkt[2] = _seq++;
        pkt[3] = 60;
        pkt[4] = cmd;
        args.CopyTo(pkt.AsSpan(5));
        ushort crc = Crc(pkt.AsSpan(4, 58));
        pkt[62] = (byte)(crc >> 8);
        pkt[63] = (byte)crc;

        var report = new byte[65];
        pkt.CopyTo(report, 1);
        _dev.Flush();
        _dev.Write(report);

        byte want = respCmd ?? cmd;
        var deadline = Environment.TickCount64 + 1000;
        while (Environment.TickCount64 < deadline)
        {
            var r = _dev.Read((int)Math.Max(1, deadline - Environment.TickCount64));
            if (r == null) break;
            var p = r.AsSpan(1, 64).ToArray();
            if (p[0] != 0xE1 || p[4] != want) continue;
            if (sub is int s && p[5] != s) continue;
            if (((p[62] << 8) | p[63]) != Crc(p.AsSpan(4, 58))) continue;
            return p;
        }
        throw new ZoneException($"No response from controller for command 0x{cmd:X2}.");
    }

    private void Set(byte cmd, ReadOnlySpan<byte> args, int successPos = 5, int? sub = null)
    {
        var p = Transact(cmd, args, sub);
        if (p[successPos] != 0) throw new ZoneException($"Controller rejected command 0x{cmd:X2} (status {p[successPos]}).");
    }

    // ───────── info / profile ─────────

    public GamepadInfo GetInfo()
    {
        var p = Transact(0xFA, default);
        if (p[5] != 0) throw new ZoneException("Device info request failed.");
        return new GamepadInfo(BitConverter.ToUInt64(p, 6), BitConverter.ToUInt16(p, 14), BitConverter.ToUInt16(p, 16), p[18],
            new Version(p[19], p[20], p[21], BitConverter.ToUInt16(p, 25)), new Version(p[22], p[23], p[24]));
    }

    public int GetProfile() => Transact(0xB2, default)[5];
    public int GetProfileCount() => Transact(0xB3, default)[5];
    public void SetProfile(int id) => Set(0xB1, new[] { (byte)id });

    /// <summary>Stores the current settings of the active profile in controller flash.</summary>
    public void SaveConfig() => Set(0xFB, default);

    // ───────── sticks / triggers / vibration ─────────

    public StickDeadzone GetStickDeadzone()
    {
        var p = Transact(0xA6, default);
        return new StickDeadzone(p[5], (byte)(100 - p[6]), p[7], (byte)(100 - p[8]));
    }

    public void SetStickDeadzone(StickDeadzone d)
    {
        Check(d.LeftInner, d.LeftOuter, d.RightInner, d.RightOuter);
        Set(0xA5, new[] { d.LeftInner, (byte)(100 - d.LeftOuter), d.RightInner, (byte)(100 - d.RightOuter) });
    }

    public TriggerDeadzone GetTriggerDeadzone()
    {
        var p = Transact(0xB5, new byte[] { 0, 0 });
        return new TriggerDeadzone(p[8], (byte)(100 - p[9]), p[10], (byte)(100 - p[11]));
    }

    public void SetTriggerDeadzone(TriggerDeadzone d)
    {
        Check(d.LeftStart, d.LeftEnd, d.RightStart, d.RightEnd);
        Set(0xB4, new byte[] { 0, 0, d.LeftStart, (byte)(100 - d.LeftEnd), d.RightStart, (byte)(100 - d.RightEnd) });
    }

    public Vibration GetVibration()
    {
        var p = Transact(0xAA, default);
        return new Vibration(p[5], p[6]);
    }

    public void SetVibration(Vibration v)
    {
        Check(v.Left, v.Right);
        Set(0xA9, new byte[] { v.Left, v.Right, 0, 0 });
    }

    /// <summary>Response curve: 4 (input, output) points. stick 0 = left, 1 = right.</summary>
    public StickCurve GetStickCurve(int stick) => new(Transact(0xBB, new[] { (byte)stick }).AsSpan(5, 8).ToArray());

    public void SetStickCurve(int stick, StickCurve c)
    {
        if (c.Points.Length != 8) throw new ZoneException("A stick curve needs 4 (x,y) points.");
        Check(c.Points);
        var args = new byte[9];
        args[0] = (byte)stick;
        c.Points.CopyTo(args, 1);
        Set(0xBA, args);
    }

    public int GetCursorSpeed() => Transact(0xA4, default)[5];

    public void SetCursorSpeed(int speed)
    {
        if (speed is < 1 or > 10) throw new ZoneException("Cursor speed must be 1–10.");
        Set(0xA3, new[] { (byte)speed });
    }

    // ───────── button mapping (active profile) ─────────

    public ButtonMapping GetButtonMap(PadButton source)
    {
        var p = Transact(0xA2, new[] { (byte)source });
        if (p[5] != (byte)source) throw new ZoneException($"Controller answered for button {p[5]} instead of {source}.");
        return new ButtonMapping { Raw = p.AsSpan(6, ButtonMapping.RawLength).ToArray() };
    }

    public void SetButtonMap(PadButton source, ButtonMapping map)
    {
        var args = new byte[1 + ButtonMapping.RawLength];
        args[0] = (byte)source;
        map.Raw.AsSpan(0, ButtonMapping.RawLength).CopyTo(args.AsSpan(1));
        Set(0xA1, args, successPos: 6);
    }

    // ───────── Spectra RGB ─────────

    public byte GetLedBrightness() => Transact(0xAE, new byte[] { 3 }, sub: 3)[7];

    /// <summary>Firmware accepts 0, 25, 50, 75, 100.</summary>
    public void SetLedBrightness(byte level)
    {
        if (level is not (0 or 25 or 50 or 75 or 100)) throw new ZoneException("LED brightness must be 0, 25, 50, 75 or 100.");
        Set(0xAD, new byte[] { 3, level }, successPos: 6, sub: 3);
    }

    public LightEffect GetLightEffect() => (LightEffect)Transact(0xAE, new byte[] { 2 }, sub: 2)[7];
    public void SetLightEffect(LightEffect e) => Set(0xAD, new byte[] { 2, (byte)e }, successPos: 6, sub: 2);

    public LightSpeed GetLightSpeed() => (LightSpeed)Transact(0xAE, new byte[] { 1 }, sub: 1)[7];
    public void SetLightSpeed(LightSpeed s) => Set(0xAD, new byte[] { 1, (byte)s }, successPos: 6, sub: 1);

    /// <summary>Stored colours of LED set <paramref name="set"/> (0 or 1), 10 LEDs each.</summary>
    public Rgb[] GetLedColors(int set)
    {
        var p = Transact(0xAE, new byte[] { 0, (byte)set }, sub: 0);
        return Enumerable.Range(0, 10).Select(i => new Rgb(p[9 + 3 * i], p[10 + 3 * i], p[11 + 3 * i])).ToArray();
    }

    public void SetLedColors(int set, IReadOnlyList<Rgb> colors)
    {
        if (set is < 0 or > 1) throw new ZoneException("LED set must be 0 or 1.");
        if (colors.Count != 10) throw new ZoneException("Need 10 colours.");
        var args = new byte[1 + 3 + 30];
        args[0] = 0;
        args[1] = (byte)set;
        for (int i = 0; i < 10; i++)
        {
            args[4 + 3 * i] = colors[i].R;
            args[5 + 3 * i] = colors[i].G;
            args[6 + 3 * i] = colors[i].B;
        }
        Set(0xAD, args, successPos: 6, sub: 0);
    }

    private static void Check(params byte[] percents)
    {
        if (percents.Any(v => v > 100)) throw new ZoneException("Values must be 0–100.");
    }

    public void Dispose() => _dev.Dispose();
}
