using System.Runtime.InteropServices;

namespace ZonePanel.Native;

internal static partial class XInput
{
    [StructLayout(LayoutKind.Sequential)]
    public struct GAMEPAD
    {
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short ThumbLX, ThumbLY, ThumbRX, ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STATE { public uint PacketNumber; public GAMEPAD Gamepad; }

    [StructLayout(LayoutKind.Sequential)]
    public struct VIBRATION { public ushort LeftMotorSpeed, RightMotorSpeed; }

    public const ushort DPAD_UP = 0x1, DPAD_DOWN = 0x2, DPAD_LEFT = 0x4, DPAD_RIGHT = 0x8,
        START = 0x10, BACK = 0x20, LS = 0x40, RS = 0x80,
        LB = 0x100, RB = 0x200, GUIDE = 0x400, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint XInputGetState(uint index, out STATE state);

    /// <summary>Undocumented ordinal 100 (XInputGetStateEx): same as XInputGetState but reports the Guide button.</summary>
    [LibraryImport("xinput1_4.dll", EntryPoint = "#100")]
    private static partial uint XInputGetStateEx(uint index, out STATE state);

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static partial uint XInputSetState(uint index, ref VIBRATION vib);

    /// <summary>First connected controller's state, or null.</summary>
    public static STATE? GetFirst()
    {
        for (uint i = 0; i < 4; i++)
            if (XInputGetState(i, out var s) == 0) return s;
        return null;
    }

    /// <summary>State incl. Guide of slot <paramref name="index"/>, or null when nothing is connected there.</summary>
    public static STATE? Get(int index)
    {
        try { return XInputGetStateEx((uint)index, out var s) == 0 ? s : null; }
        catch (EntryPointNotFoundException) { return XInputGetState((uint)index, out var s) == 0 ? s : null; }
    }

    public static List<int> ConnectedSlots()
    {
        var l = new List<int>();
        for (int i = 0; i < 4; i++) if (XInputGetState((uint)i, out _) == 0) l.Add(i);
        return l;
    }

    public static void SetVibration(int index, ushort left, ushort right)
    {
        var v = new VIBRATION { LeftMotorSpeed = left, RightMotorSpeed = right };
        XInputSetState((uint)index, ref v);
    }
}
