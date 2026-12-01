namespace ZoneCore.Hid;

/// <summary>Physical buttons the firmware can remap (source IDs of command 0xA1/0xA2).</summary>
public enum PadButton : byte
{
    M1 = 1, M2 = 2,
    LTouchUp = 3, LTouchDown = 4, LTouchLeft = 5, LTouchRight = 6,
    RTouchUp = 7, RTouchDown = 8, RTouchLeft = 9, RTouchRight = 10,
    LB = 11, RB = 12, LT = 13, RT = 14, A = 15, B = 16, X = 17, Y = 18,
    Up = 19, Down = 20, Left = 21, Right = 22, LS = 23, RS = 24,
}

/// <summary>
/// What one source button emits. Kept as the raw firmware block (bytes 6..37 of the packet) so a mapping read from the
/// controller can always be written back unchanged; the properties decode/encode the parts we understand:
/// [0..3] controller-button bitmap, [4] modifier bits, [6..11] up to 6 HID keyboard usages, [12] mouse-button bits,
/// [15] wheel (1 = up, 0xFF = down).
/// </summary>
public sealed class ButtonMapping
{
    public const int RawLength = 32;
    public byte[] Raw { get; set; } = new byte[RawLength];

    // controller targets: (name, byte, bit)
    private static readonly (string name, int b, int bit)[] PadBits =
    {
        ("up", 0, 0), ("down", 0, 1), ("left", 0, 2), ("right", 0, 3), ("ls", 0, 6), ("rs", 0, 7),
        ("lb", 1, 0), ("rb", 1, 1), ("a", 1, 4), ("b", 1, 5), ("x", 1, 6), ("y", 1, 7),
        ("lt", 2, 0), ("rt", 2, 1),
    };

    private static readonly (string name, int bit)[] ModBits =
    {
        ("ctrl", 0), ("shift", 1), ("alt", 2), ("win", 3), ("rctrl", 4), ("rshift", 5), ("ralt", 6), ("rwin", 7),
    };

    private static readonly (string name, int bit)[] MouseBits = { ("lmb", 0), ("rmb", 1), ("mmb", 2), ("mb4", 3), ("mb5", 4) };

    /// <summary>USB HID keyboard usage IDs (HID Usage Tables, page 0x07).</summary>
    private static readonly Dictionary<string, byte> Keys = BuildKeys();

    private static Dictionary<string, byte> BuildKeys()
    {
        var d = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 26; i++) d[((char)('a' + i)).ToString()] = (byte)(0x04 + i);
        for (int i = 1; i <= 9; i++) d[i.ToString()] = (byte)(0x1E + i - 1);
        d["0"] = 0x27;
        foreach (var (n, u) in new (string, byte)[]
        {
            ("enter", 0x28), ("esc", 0x29), ("backspace", 0x2A), ("tab", 0x2B), ("space", 0x2C), ("minus", 0x2D),
            ("equal", 0x2E), ("lbracket", 0x2F), ("rbracket", 0x30), ("backslash", 0x31), ("semicolon", 0x33),
            ("quote", 0x34), ("grave", 0x35), ("comma", 0x36), ("period", 0x37), ("slash", 0x38), ("capslock", 0x39),
            ("printscreen", 0x46), ("scrolllock", 0x47), ("pause", 0x48), ("insert", 0x49), ("home", 0x4A),
            ("pageup", 0x4B), ("delete", 0x4C), ("end", 0x4D), ("pagedown", 0x4E), ("rightarrow", 0x4F),
            ("leftarrow", 0x50), ("downarrow", 0x51), ("uparrow", 0x52), ("numlock", 0x53), ("menu", 0x65),
        }) d[n] = u;
        for (int i = 1; i <= 12; i++) d["f" + i] = (byte)(0x3A + i - 1);
        // F13-F24: no physical key on most keyboards, handy as free hotkeys for back buttons
        for (int i = 13; i <= 24; i++) d["f" + i] = (byte)(0x68 + i - 13);
        return d;
    }

    private static string KeyName(byte usage) => Keys.FirstOrDefault(kv => kv.Value == usage).Key ?? $"0x{usage:X2}";

    public bool IsEmpty => Raw.All(b => b == 0);

    /// <summary>
    /// Factory mapping as read from the ZONE (fw 1.3.9.1): every controller button maps to itself, the right touchpad's
    /// left/right edges click the left/right mouse button, M1/M2 and the other touchpad directions do nothing.
    /// </summary>
    public static ButtonMapping Default(PadButton b) => b switch
    {
        PadButton.RTouchLeft => Parse(new[] { "lmb" }),
        PadButton.RTouchRight => Parse(new[] { "rmb" }),
        PadButton.LB => Parse(new[] { "lb" }), PadButton.RB => Parse(new[] { "rb" }),
        PadButton.LT => Parse(new[] { "lt" }), PadButton.RT => Parse(new[] { "rt" }),
        PadButton.A => Parse(new[] { "a" }), PadButton.B => Parse(new[] { "b" }),
        PadButton.X => Parse(new[] { "x" }), PadButton.Y => Parse(new[] { "y" }),
        PadButton.Up => Parse(new[] { "up" }), PadButton.Down => Parse(new[] { "down" }),
        PadButton.Left => Parse(new[] { "left" }), PadButton.Right => Parse(new[] { "right" }),
        PadButton.LS => Parse(new[] { "ls" }), PadButton.RS => Parse(new[] { "rs" }),
        _ => new ButtonMapping(),
    };

    /// <summary>The tokens of <see cref="ToString"/> (same spelling <see cref="Parse"/> accepts).</summary>
    public IReadOnlyList<string> Tokens => IsEmpty ? Array.Empty<string>() : ToString().Split('+').Where(t => !t.StartsWith("raw:")).ToList();

    /// <summary>True when the block holds fields this class does not decode (mouse movement, unknown bits).</summary>
    public bool HasUnknownParts => ToString().Contains("raw:");

    /// <summary>
    /// Builds a mapping from target names: controller buttons (a b x y lb rb lt rt up down left right ls rs),
    /// modifiers (ctrl shift alt win rctrl rshift ralt rwin), keys (a-z 0-9 f1-f12 enter esc space tab ... uparrow),
    /// mouse (lmb rmb mmb mb4 mb5 wheelup wheeldown). Prefix a name with "pad:" or "key:" when it is ambiguous
    /// (a, b, x, y, up...): bare names mean the controller button. "none" disables the button.
    /// </summary>
    public static ButtonMapping Parse(IEnumerable<string> targets)
    {
        var m = new ButtonMapping();
        int keyCount = 0;
        foreach (var raw in targets.SelectMany(t => t.Split(new[] { ',', '+' }, StringSplitOptions.RemoveEmptyEntries)))
        {
            var t = raw.Trim().ToLowerInvariant();
            if (t == "none") continue;
            bool forceKey = t.StartsWith("key:"), forcePad = t.StartsWith("pad:");
            var n = forceKey || forcePad ? t[4..] : t;
            if (!forceKey && PadBits.FirstOrDefault(p => p.name == n) is { name: not null } pb) { m.Raw[pb.b] |= (byte)(1 << pb.bit); continue; }
            if (forcePad) throw new ZoneException($"Unknown controller button '{n}'.");
            if (!forceKey && ModBits.FirstOrDefault(p => p.name == n) is { name: not null } mb) { m.Raw[4] |= (byte)(1 << mb.bit); continue; }
            if (!forceKey && MouseBits.FirstOrDefault(p => p.name == n) is { name: not null } ms) { m.Raw[12] |= (byte)(1 << ms.bit); continue; }
            if (!forceKey && n == "wheelup") { m.Raw[15] = 1; continue; }
            if (!forceKey && n == "wheeldown") { m.Raw[15] = 0xFF; continue; }
            if (Keys.TryGetValue(n, out var usage))
            {
                if (keyCount >= 6) throw new ZoneException("At most 6 keyboard keys per button.");
                m.Raw[6 + keyCount++] = usage;
                continue;
            }
            throw new ZoneException($"Unknown target '{raw}'.");
        }
        return m;
    }

    public override string ToString()
    {
        if (IsEmpty) return "none";
        var parts = new List<string>();
        foreach (var (name, b, bit) in PadBits) if ((Raw[b] & (1 << bit)) != 0) parts.Add(name);
        foreach (var (name, bit) in ModBits) if ((Raw[4] & (1 << bit)) != 0) parts.Add(name);
        for (int i = 6; i < 12; i++) if (Raw[i] != 0) parts.Add("key:" + KeyName(Raw[i]));
        foreach (var (name, bit) in MouseBits) if ((Raw[12] & (1 << bit)) != 0) parts.Add(name);
        if (Raw[15] == 1) parts.Add("wheelup"); else if (Raw[15] == 0xFF) parts.Add("wheeldown");
        // Anything we do not decode (mouse movement fields, unknown bits) is shown raw so nothing is hidden.
        bool unknown = (Raw[0] & 0x30) != 0 || (Raw[1] & 0x0C) != 0 || (Raw[2] & 0xFC) != 0 || Raw[3] != 0 || Raw[5] != 0
                       || Raw.Skip(13).Take(2).Any(b => b != 0) || Raw.Skip(16).Any(b => b != 0);
        if (unknown) parts.Add("raw:" + Convert.ToHexString(Raw));
        return string.Join("+", parts);
    }
}
