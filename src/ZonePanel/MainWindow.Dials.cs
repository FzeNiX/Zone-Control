using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ZoneCore.Hid;
using ZonePanel.Services;
using static ZonePanel.Loc;

namespace ZonePanel;

public sealed class DialSettings
{
    /// <summary>brightness | volume | tdp | rgb | scroll | media | none</summary>
    public string Left { get; set; } = "brightness";
    public string Right { get; set; } = "volume";
    public int VolumeStep { get; set; } = 2;
    public int BrightnessStep { get; set; } = 5;
    public bool Invert { get; set; }
}

/// <summary>
/// The two dials under the sticks. They report on HID interface mi_01&amp;col01 (usage 1/5), input report 3:
/// data byte 2 bit 0/1 = right dial up/down, bit 3/4 = left dial up/down — one report per detent, no press event.
/// Windows ignores these reports; ZOTAC's service used to act on them. Detents are summed and applied every 60 ms
/// so fast turns do not queue up slow brightness/volume calls.
/// </summary>
public partial class MainWindow
{
    private static readonly (string mode, string label)[] DialModes =
    {
        ("brightness", "Sáng"), ("volume", "Âm"), ("tdp", "TDP"), ("rgb", "RGB"), ("scroll", "Cuộn"), ("media", "Media"), ("none", "Tắt"),
    };

    private Thread? _dialThread;
    private volatile bool _dialRun;
    private int _dialLeft, _dialRight; // pending detents (+ = up)
    private readonly DispatcherTimer _dialTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private bool _dialBusy;

    private void InitDials()
    {
        _dialTimer.Tick += async (_, _) => await FlushDials();
        _dialTimer.Start();
        _dialRun = true;
        _dialThread = new Thread(DialLoop) { IsBackground = true, Name = "Dials" };
        _dialThread.Start();
    }

    private void DialLoop()
    {
        while (_dialRun)
        {
            HidDevice? dev = null;
            try
            {
                var info = new[] { "vid_1ee9&pid_1590", "vid_1e19&pid_1590" }
                    .SelectMany(v => HidDevice.Enumerate(v, "mi_01&col01"))
                    .FirstOrDefault(i => i.UsagePage == 1 && i.Usage == 5 && i.InputLength >= 4);
                if (info == null) { Thread.Sleep(5000); continue; }
                dev = HidDevice.Open(info);
                while (_dialRun)
                {
                    var r = dev.Read(1000);
                    if (r == null || r.Length < 4 || r[0] != 3) continue;
                    byte bits = r[3];
                    if ((bits & 0x01) != 0) Interlocked.Increment(ref _dialRight);
                    if ((bits & 0x02) != 0) Interlocked.Decrement(ref _dialRight);
                    if ((bits & 0x08) != 0) Interlocked.Increment(ref _dialLeft);
                    if ((bits & 0x10) != 0) Interlocked.Decrement(ref _dialLeft);
                }
            }
            catch (Exception) { Thread.Sleep(2000); } // device gone (sleep/replug): reopen
            finally { dev?.Dispose(); }
        }
    }

    private async Task FlushDials()
    {
        if (_dialBusy) return;
        int l = Interlocked.Exchange(ref _dialLeft, 0), r = Interlocked.Exchange(ref _dialRight, 0);
        if (l == 0 && r == 0) return;
        _dialBusy = true;
        try
        {
            var d = _cfg.Dials;
            if (d.Invert) { l = -l; r = -r; }
            if (l != 0) await DialAction(d.Left, l);
            if (r != 0) await DialAction(d.Right, r);
        }
        catch (Exception e) { Osd(e.Message); }
        finally { _dialBusy = false; }
    }

    private async Task DialAction(string mode, int n)
    {
        var d = _cfg.Dials;
        switch (mode)
        {
            case "volume":
            {
                var snap = await _hw.ReadAsync();
                int v = Math.Clamp((snap.Speaker?.Percent ?? 50) + n * d.VolumeStep, 0, 100);
                await _hw.SetVolumeAsync(v);
                Osd(L("Âm lượng {0}%", v));
                break;
            }
            case "brightness":
            {
                var snap = await _hw.ReadAsync();
                int v = Math.Clamp((snap.Brightness ?? 50) + n * d.BrightnessStep, 0, 100);
                await _hw.SetBrightnessAsync(v);
                Osd(L("Độ sáng {0}%", v));
                break;
            }
            case "tdp":
            {
                if (!Hardware.TdpAvailable) { Osd(L("TDP: cần ZoneService hoặc quyền admin")); return; }
                var (tdp, _) = await _hw.ReadTdpAsync();
                double cur = _hw.LastDesiredTdp ?? Math.Round(tdp?.Limits.Stapm ?? 15);
                double next = Math.Clamp(cur + n, _cfg.TdpMin, _cfg.TdpMax);
                await _hw.SetTdpAsync(next);
                Osd($"TDP {next:0} W");
                break;
            }
            case "rgb":
            {
                var levels = new byte[] { 0, 25, 50, 75, 100 };
                var snap = await _hw.ReadPadAsync();
                int i = Array.IndexOf(levels, snap.Led.Brightness);
                if (i < 0) i = 2;
                i = Math.Clamp(i + Math.Sign(n), 0, levels.Length - 1);
                if (snap.Led.Effect == LightEffect.Off && levels[i] > 0) await _hw.SetLedAsync(levels[i], LightEffect.Rainbow, null);
                else await _hw.SetLedAsync(levels[i], null, null);
                Osd(L("Đèn RGB {0}%", levels[i]));
                break;
            }
            case "scroll":
                SendInputs.Wheel(n * 120);
                break;
            case "media":
                SendInputs.Key(n > 0 ? (ushort)0xB0 : (ushort)0xB1); // VK_MEDIA_NEXT_TRACK / VK_MEDIA_PREV_TRACK
                Osd(n > 0 ? "⏭" : "⏮");
                break;
        }
    }

    private void BuildDialControls()
    {
        var seg = (Style)FindResource("Seg");
        foreach (var (grid, left) in new[] { (DialLeftGrid, true), (DialRightGrid, false) })
        {
            foreach (var (mode, label) in DialModes)
            {
                var rb = new RadioButton
                {
                    Style = seg, GroupName = left ? "dialL" : "dialR", Content = L(label), Tag = mode,
                    MinHeight = 34, FontSize = 12, Padding = new Thickness(0), Margin = new Thickness(1.5),
                    IsChecked = (left ? _cfg.Dials.Left : _cfg.Dials.Right) == mode,
                };
                rb.Checked += (_, _) =>
                {
                    if (left) _cfg.Dials.Left = (string)rb.Tag; else _cfg.Dials.Right = (string)rb.Tag;
                    Debounce(grid, 500, () => { _cfg.Save(); return Task.CompletedTask; });
                };
                grid.Children.Add(rb);
            }
        }
    }

    private void StopDials()
    {
        _dialRun = false;
        _dialTimer.Stop();
    }
}

/// <summary>Synthetic mouse-wheel and key presses for dial actions.</summary>
internal static partial class SendInputs
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr extra; }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, [In] INPUT[] inputs, int size);

    public static void Wheel(int delta)
    {
        var i = new INPUT[1];
        i[0].type = 0; i[0].mi.dwFlags = 0x0800; i[0].mi.mouseData = delta; // MOUSEEVENTF_WHEEL
        SendInput(1, i, Marshal.SizeOf<INPUT>());
    }

    public static void Key(ushort vk)
    {
        var i = new INPUT[2];
        i[0].type = 1; i[0].ki.wVk = vk;
        i[1].type = 1; i[1].ki.wVk = vk; i[1].ki.dwFlags = 2; // KEYEVENTF_KEYUP
        SendInput(2, i, Marshal.SizeOf<INPUT>());
    }
}
