using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ZonePanel.Native;

/// <summary>
/// Low-level keyboard hook that detects the ZOTAC button. The firmware sends LCtrl + LWin + F18.
/// When <see cref="Capture"/> is on, F18 is swallowed so other listeners (the original QuickSetting) do not see the combo,
/// and a dummy key is injected so releasing LWin does not open the Start menu.
/// Must be installed on a thread with a message loop (the WPF UI thread).
/// </summary>
internal sealed partial class ZotacKeyHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const uint VK_F18 = 0x81, VK_LCONTROL = 0xA2, VK_LWIN = 0x5B, VK_DUMMY = 0xFF;
    private const uint LLKHF_INJECTED = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static partial IntPtr SetWindowsHookEx(int id, IntPtr proc, IntPtr hmod, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(IntPtr hook);

    [LibraryImport("user32.dll")]
    private static partial IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr GetModuleHandle(string? name);

    // sizeof(INPUT) on x64 is 40 (the union is sized by MOUSEINPUT).
    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct INPUT { public uint type; public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, [In] INPUT[] inputs, int size);

    private readonly HookProc _proc; // keep delegate alive
    private IntPtr _hook;
    private bool _ctrl, _win, _f18, _fired, _swallowing;

    public bool Capture { get; set; }
    /// <summary>Raised on the hook thread when the combo is pressed; keep handlers short (post to dispatcher).</summary>
    public event Action? Pressed;

    public ZotacKeyHook(bool capture)
    {
        Capture = capture;
        _proc = Callback;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(_proc),
            GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName), 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException($"SetWindowsHookEx failed ({Marshal.GetLastWin32Error()}).");
    }

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool up = msg is WM_KEYUP or WM_SYSKEYUP;
            if (k.vkCode == VK_DUMMY && (k.flags & LLKHF_INJECTED) != 0)
                return CallNextHookEx(_hook, code, wParam, lParam);

            switch (k.vkCode)
            {
                case VK_LCONTROL: if (down) _ctrl = true; else if (up) _ctrl = false; break;
                case VK_LWIN: if (down) _win = true; else if (up) _win = false; break;
                case VK_F18:
                    if (down) _f18 = true;
                    else if (up)
                    {
                        _f18 = false;
                        if (_swallowing) { _swallowing = false; _fired = false; return new IntPtr(1); }
                    }
                    break;
            }

            if (_ctrl && _win && _f18)
            {
                if (!_fired)
                {
                    _fired = true;
                    if (Capture) { _swallowing = true; SendDummyKey(); }
                    try { Pressed?.Invoke(); } catch { /* never let exceptions escape a hook */ }
                }
                if (Capture && k.vkCode == VK_F18) return new IntPtr(1);
            }
            else if (!_f18)
            {
                _fired = false;
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static void SendDummyKey()
    {
        var inputs = new INPUT[2];
        inputs[0].type = 1; inputs[0].ki.wVk = (ushort)VK_DUMMY;
        inputs[1].type = 1; inputs[1].ki.wVk = (ushort)VK_DUMMY; inputs[1].ki.dwFlags = 2; // KEYEVENTF_KEYUP
        SendInput(2, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }
}
