using System.Windows;
using System.Windows.Threading;
using ZoneCore.Device;
using ZonePanel.Native;
using ZonePanel.Services;
using static ZonePanel.Loc;

namespace ZonePanel;

public sealed class HotkeySettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Button held to turn the others into shortcuts: back (View), start (Menu), guide, ls, rs.</summary>
    public string Modifier { get; set; } = "back";
    public int TdpStep { get; set; } = 1;
    public int BrightnessStep { get; set; } = 10;
    public int VolumeStep { get; set; } = 10;
    /// <summary>Show the stats overlay when the panel starts.</summary>
    public bool OverlayOnStart { get; set; }
}

/// <summary>
/// Controller shortcuts (hold the modifier, then press): LB/RB TDP −/+, D-pad ↑/↓ brightness, ←/→ volume,
/// Y gyro aim on/off, X stats overlay on/off. Polled at 25 Hz in the background; paused while the panel is open
/// (it navigates with the same buttons). Every action shows a short OSD.
/// Note: the game also sees these buttons (the pad is not intercepted unless gyro aim runs).
/// </summary>
public partial class MainWindow
{
    private OverlayWindow? _osd, _overlay;
    private Thread? _hotkeyThread;
    private volatile bool _hotkeysRun;
    private readonly DispatcherTimer _overlayTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private void InitHotkeys()
    {
        _overlayTimer.Tick += async (_, _) => await UpdateOverlay();
        if (_cfg.Hotkeys.OverlayOnStart) SetOverlay(true);
        if (!_cfg.Hotkeys.Enabled) return;
        _hotkeysRun = true;
        _hotkeyThread = new Thread(HotkeyLoop) { IsBackground = true, Name = "Hotkeys" };
        _hotkeyThread.Start();
    }

    private ushort ModifierMask => _cfg.Hotkeys.Modifier.ToLowerInvariant() switch
    {
        "start" or "menu" => XInput.START,
        "guide" => XInput.GUIDE,
        "ls" => XInput.LS,
        "rs" => XInput.RS,
        _ => XInput.BACK,
    };

    private void HotkeyLoop()
    {
        ushort prev = 0;
        ushort mod = ModifierMask;
        while (_hotkeysRun)
        {
            Thread.Sleep(40);
            var slots = XInput.ConnectedSlots();
            if (slots.Count == 0 || XInput.Get(slots[0]) is not { } st) { prev = 0; continue; }
            ushort b = st.Gamepad.Buttons;
            ushort pressed = (ushort)(b & ~prev);
            prev = b;
            if ((b & mod) == 0 || pressed == 0) continue;
            string? action =
                (pressed & XInput.LB) != 0 ? "tdp-" : (pressed & XInput.RB) != 0 ? "tdp+" :
                (pressed & XInput.DPAD_UP) != 0 ? "bri+" : (pressed & XInput.DPAD_DOWN) != 0 ? "bri-" :
                (pressed & XInput.DPAD_RIGHT) != 0 ? "vol+" : (pressed & XInput.DPAD_LEFT) != 0 ? "vol-" :
                (pressed & XInput.Y) != 0 ? "gyro" : (pressed & XInput.X) != 0 ? "overlay" : null;
            if (action != null) Dispatcher.BeginInvoke(() => _ = RunHotkey(action));
        }
    }

    private async Task RunHotkey(string action)
    {
        if (PanelVisible) return; // the open panel uses the same buttons for navigation
        try
        {
            var h = _cfg.Hotkeys;
            switch (action)
            {
                case "tdp-" or "tdp+":
                {
                    if (!Hardware.TdpAvailable) { Osd(L("TDP: cần ZoneService hoặc quyền admin")); return; }
                    var (tdp, _) = await _hw.ReadTdpAsync();
                    double cur = _hw.LastDesiredTdp ?? Math.Round(tdp?.Limits.Stapm ?? 15);
                    double next = Math.Clamp(cur + (action == "tdp+" ? h.TdpStep : -h.TdpStep), _cfg.TdpMin, _cfg.TdpMax);
                    await _hw.SetTdpAsync(next);
                    Osd($"TDP {next:0} W");
                    break;
                }
                case "bri+" or "bri-":
                {
                    var snap = await _hw.ReadAsync();
                    int v = Math.Clamp((snap.Brightness ?? 50) + (action == "bri+" ? h.BrightnessStep : -h.BrightnessStep), 0, 100);
                    await _hw.SetBrightnessAsync(v);
                    Osd(L("Độ sáng {0}%", v));
                    break;
                }
                case "vol+" or "vol-":
                {
                    var snap = await _hw.ReadAsync();
                    int v = Math.Clamp((snap.Speaker?.Percent ?? 50) + (action == "vol+" ? h.VolumeStep : -h.VolumeStep), 0, 100);
                    await _hw.SetVolumeAsync(v);
                    Osd(L("Âm lượng {0}%", v));
                    break;
                }
                case "gyro":
                {
                    bool on = GyroBtn.IsChecked != true;
                    GyroBtn.IsChecked = on; // runs Gyro_Changed (start/stop + save)
                    Osd(on ? L("Gyro aim: bật") : L("Gyro aim: tắt"));
                    break;
                }
                case "overlay":
                    SetOverlay(_overlay?.IsVisible != true);
                    break;
            }
        }
        catch (Exception e) { Osd(e.Message); }
    }

    /// <summary>Headless check: runs shortcut actions in order and prints what the OSD would show.</summary>
    public async Task HotkeyTest(IEnumerable<string> actions)
    {
        _osdLog = Console.WriteLine;
        foreach (var a in actions) { await RunHotkey(a); await Task.Delay(500); }
    }

    private Action<string>? _osdLog;

    private void Osd(string text)
    {
        _osdLog?.Invoke("OSD: " + text);
        _osd ??= new OverlayWindow(osd: true);
        _osd.ShowText(text);
    }

    private void SetOverlay(bool on)
    {
        if (on)
        {
            _overlay ??= new OverlayWindow(osd: false);
            _overlay.ShowText("…");
            _overlayTimer.Start();
            _ = UpdateOverlay();
        }
        else
        {
            _overlayTimer.Stop();
            _overlay?.Hide();
        }
        OverlayBtn.IsChecked = on;
    }

    private bool _overlayBusy;

    private async Task UpdateOverlay()
    {
        if (_overlay == null || !_overlay.IsVisible || _overlayBusy) return;
        _overlayBusy = true;
        try
        {
            var parts = new List<string>();
            var (tdp, _) = await _hw.ReadTdpAsync();
            if (tdp != null) parts.Add($"{tdp.Limits.Stapm:0}W ({tdp.StapmValue:0.0}W)");
            if (_hw.LastFan is { } f) parts.Add($"CPU {f.CpuTempC}°  {L("quạt")} {f.Rpm}");
            else if (tdp?.TctlTemp is double t) parts.Add($"CPU {t:0}°");
            var b = (await _hw.ReadAsync()).Battery;
            if (b is { Present: true })
            {
                string rate = b.DischargeRateMw > 0 ? $" −{b.DischargeRateMw / 1000.0:0.0}W" : b.ChargeRateMw > 0 ? $" +{b.ChargeRateMw / 1000.0:0.0}W" : "";
                parts.Add($"{b.Percent}%{rate}");
            }
            parts.Add(DateTime.Now.ToString(_cfg.Use24hClock ? "HH:mm" : "h:mm"));
            _overlay.ShowText(string.Join("  ·  ", parts));
        }
        catch (Exception) { /* keep the last text */ }
        finally { _overlayBusy = false; }
    }

    private void Overlay_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || OverlayBtn == null) return;
        SetOverlay(OverlayBtn.IsChecked == true);
    }

    private void StopHotkeys()
    {
        _hotkeysRun = false;
        _overlayTimer.Stop();
        _overlay?.Close();
        _osd?.Close();
    }
}
