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

    public const ushort DPAD_UP = 0x1, DPAD_DOWN = 0x2, DPAD_LEFT = 0x4, DPAD_RIGHT = 0x8,
        LB = 0x100, RB = 0x200, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial uint XInputGetState(uint index, out STATE state);

    /// <summary>First connected controller's state, or null.</summary>
    public static STATE? GetFirst()
    {
        for (uint i = 0; i < 4; i++)
            if (XInputGetState(i, out var s) == 0) return s;
        return null;
    }
}
