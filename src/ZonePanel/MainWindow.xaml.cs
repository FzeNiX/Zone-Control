using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ZoneCore.Device;
using ZoneCore.Hid;
using ZoneCore.Power;
using ZonePanel.Native;
using ZonePanel.Services;
using static ZonePanel.Loc;

namespace ZonePanel;

public partial class MainWindow : Window
{
    private readonly PanelConfig _cfg;
    private readonly Hardware _hw = new();
    private readonly Radios _radios = new();
    private ZotacKeyHook? _hook;
    private IntPtr _hwnd;

    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _pad = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private int _tickCount;

    /// <summary>Set while code (not the user) changes controls, so change handlers do not write back to hardware.</summary>
    private bool _suppress;
    /// <summary>False until the first hardware read has filled the controls; XAML init fires ValueChanged (e.g. TDP slider coerced to Minimum) and must never be applied.</summary>
    private bool _ready;
    private readonly Dictionary<object, DateTime> _userTouched = new();
    private readonly Dictionary<object, Debouncer> _debounce = new();
    private DateTime _ignoreDeactivateUntil;

    public MainWindow(PanelConfig cfg)
    {
        _cfg = cfg;
        InitializeComponent();
        Loc.Apply(Root);
        OledBtn.IsChecked = Theme.Current == Theme.Oled;
        Theme.Register(RootHost);
        Theme.Changed += () => { if (_host != null) _host.CompositionTarget.BackgroundColor = Theme.ColorOf("Bg"); };

        TdpSlider.Minimum = cfg.TdpMin;
        TdpSlider.Maximum = cfg.TdpMax;
        foreach (var p in cfg.TdpPresets)
        {
            var b = new Button { Style = (Style)FindResource("Chip"), Content = $"{p:0.#}", Tag = p };
            b.Click += (_, _) =>
            {
                if (!_ready) return;
                _suppress = true; TdpSlider.Value = (double)b.Tag; _suppress = false;
                ApplyTdpNow();
            };
            TdpPresetGrid.Children.Add(b);
        }
        TdpPresetGrid.Columns = Math.Max(1, cfg.TdpPresets.Length);
        BuildPadControls();
        BuildMapControls();
        BuildDialControls();

        _tick.Tick += async (_, _) => await OnTick();
        _pad.Tick += (_, _) => PollGamepad();
        _radios.Changed += () => Dispatcher.BeginInvoke(UpdateRadios);

        RootHost.PreviewKeyDown += OnPreviewKeyDown;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    // ───────────────────────── window placement ─────────────────────────

    private HwndSource? _host;

    /// <summary>True while the panel window is on screen.</summary>
    private bool PanelVisible => _hwnd != IntPtr.Zero && Win32.IsWindowVisible(_hwnd);

    /// <summary>
    /// The panel is not shown through WPF's Window: its content is moved into an HwndSource created with WS_EX_TOPMOST
    /// from the start. Windows puts a window into a z-band when it is created; for a process started with the UIAccess
    /// token flag (ZoneService does that), a window born topmost lands in the UIAccess band (2), above normal
    /// full-screen apps such as the Xbox full-screen experience. WPF's Window creates the HWND first and makes it
    /// topmost afterwards, which leaves it in the desktop band (1) — measured on the ZONE.
    /// </summary>
    private void CreateHost()
    {
        const int WS_POPUP = unchecked((int)0x80000000), WS_CLIPCHILDREN = 0x02000000;
        const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
        var p = new HwndSourceParameters("ZonePanel")
        {
            WindowStyle = WS_POPUP | WS_CLIPCHILDREN,
            ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
            PositionX = 0, PositionY = 0, Width = 400, Height = 800,
        };
        var content = (UIElement)Content;
        Content = null;
        _host = new HwndSource(p) { RootVisual = content };
        _host.CompositionTarget.BackgroundColor = Theme.ColorOf("Bg");
        _host.AddHook(HostProc);
        _hwnd = _host.Handle;
    }

    private IntPtr HostProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_ACTIVATE = 0x0006, WM_DPICHANGED = 0x02E0;
        if (msg == WM_ACTIVATE && (wParam.ToInt64() & 0xFFFF) == 0) // WA_INACTIVE: clicked/tapped elsewhere
        {
            if (_cfg.HideOnDeactivate && DateTime.UtcNow > _ignoreDeactivateUntil) Dispatcher.BeginInvoke(HidePanel);
        }
        else if (msg == WM_DPICHANGED)
        {
            Dispatcher.BeginInvoke(() => { UpdateScale(); if (PanelVisible) Position(); });
        }
        return IntPtr.Zero;
    }

    /// <summary>Creates the panel window without showing it, installs the hook and starts the background parts.</summary>
    public void InitHidden()
    {
        CreateHost();
        UpdateScale();
        Win32.GetWindowBand(_hwnd, out var myBand);
        PanelLog.Write($"uiAccess={Win32.HasUiAccess()} panel band={myBand} (2 = above full-screen apps)");

        try
        {
            _hook = new ZotacKeyHook(_cfg.CaptureZotacKey);
            _hook.Pressed += () => Dispatcher.BeginInvoke(TogglePanel);
        }
        catch (Exception e) { Status(L("Không cài được hook phím ZOTAC: ") + e.Message); }

        _ = _radios.InitAsync();
        InitGyro();
        InitProfiles();
        InitHotkeys();
        InitDials();
        UpdateTdpAvailability();
    }

    /// <summary>TDP controls are usable via ZoneService or when elevated; re-checked on refresh (the service may start later).</summary>
    private void UpdateTdpAvailability()
    {
        bool ok = Hardware.TdpAvailable;
        AdminPanel.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        TdpSlider.IsEnabled = ok;
        foreach (UIElement b in TdpPresetGrid.Children) b.IsEnabled = ok;
    }

    private void UpdateScale()
    {
        var dpi = VisualTreeHelper.GetDpi(RootHost);
        double s = _cfg.UiScale / dpi.DpiScaleX;
        RootScale.ScaleX = s;
        RootScale.ScaleY = s;
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        UpdateScale();
        if (PanelVisible) Position();
    });

    /// <summary>Docks the window to the screen edge, sized in physical pixels.</summary>
    private void Position()
    {
        var work = Win32.PrimaryWorkArea();
        int h = work.Bottom - work.Top;
        int w = Math.Min(_cfg.PhysicalWidth, work.Right - work.Left);
        int x = _cfg.Side.Equals("left", StringComparison.OrdinalIgnoreCase) ? work.Left : work.Right - w;
        Win32.SetWindowPos(_hwnd, Win32.HWND_TOPMOST, x, work.Top, w, h, Win32.SWP_NOACTIVATE);
    }

    // ───────────────────────── show / hide ─────────────────────────

    /// <summary>Logs the z-bands of the Xbox full-screen experience's windows (to see what could cover the panel).</summary>
    private static void LogShellBands(string when)
    {
        foreach (var n in new[] { "XboxPcAppFT", "XboxPcApp", "ShellHost", "GameBar" })
            PanelLog.Write($"{when}: {n}: {Win32.BandsOf(n)}");
    }

    public void TogglePanel()
    {
        if (PanelVisible) HidePanel(); else ShowPanel();
    }

    public void ShowPanel()
    {
        _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(400);
        Position();
        if (!PanelVisible) Win32.ShowWindow(_hwnd, 5 /*SW_SHOW*/);
        Position();
        if (Win32.GetWindowBand(_hwnd, out var band)) PanelLog.Write($"show: panel band={band}");
        LogShellBands("show");
        Win32.ForceForeground(_hwnd);
        UpdateClock();
        _ = Refresh(full: true);
        if (TabPad.IsChecked == true) _ = RefreshPad();
        _tick.Start();
        if (_cfg.Gamepad) { _padPrev = XInput.GetFirst()?.Gamepad.Buttons ?? 0; _pad.Start(); }
        if (Keyboard.FocusedElement is not DependencyObject d || !Root.IsAncestorOf(d) || d is not UIElement { IsEnabled: true })
            FocusFirst();
    }

    public void HidePanel()
    {
        _tick.Stop();
        _pad.Stop();
        Win32.ShowWindow(_hwnd, 0 /*SW_HIDE*/);
    }

    private void FocusFirst()
    {
        Control first = TabPerf.IsChecked == true ? PmEff : TabPad.IsChecked == true ? VibSlider
            : TabMap.IsChecked == true ? (Control)SrcGrid.Children[0] : WifiBtn;
        Keyboard.Focus(first);
        Scroller.ScrollToTop();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (BasicPage == null || PerfPage == null || PadPage == null || MapPage == null) return; // during InitializeComponent
        BasicPage.Visibility = sender == TabBasic ? Visibility.Visible : Visibility.Collapsed;
        PerfPage.Visibility = sender == TabPerf ? Visibility.Visible : Visibility.Collapsed;
        PadPage.Visibility = sender == TabPad ? Visibility.Visible : Visibility.Collapsed;
        MapPage.Visibility = sender == TabMap ? Visibility.Visible : Visibility.Collapsed;
        // The map tab is taller than the screen and has no sliders, so it may scroll by touch; others must not
        // (panning would steal the touch from slider thumbs).
        Scroller.PanningMode = sender == TabMap ? PanningMode.VerticalOnly : PanningMode.None;
        if (sender == TabMap && PanelVisible) _ = LoadMapping();
        Scroller.ScrollToTop();
        if (sender == TabPad && PanelVisible) _ = RefreshPad();
    }

    /// <summary>LB/RB (or PageUp/PageDown): cycle tabs and focus the first item.</summary>
    private void SwitchTab(bool next)
    {
        var tabs = new[] { TabBasic, TabPerf, TabPad, TabMap };
        int i = Array.FindIndex(tabs, t => t.IsChecked == true);
        tabs[(i + (next ? 1 : tabs.Length - 1)) % tabs.Length].IsChecked = true;
        Dispatcher.BeginInvoke(FocusFirst, DispatcherPriority.Input);
    }

    // ───────────────────────── controller tab ─────────────────────────

    private static readonly (LightEffect e, string name)[] Effects =
    {
        (LightEffect.Off, "Tắt"), (LightEffect.Rainbow, "Cầu vồng"), (LightEffect.Breathe, "Thở"),
        (LightEffect.Stars, "Sao"), (LightEffect.Fade, "Chuyển màu"), (LightEffect.Dance, "Nhảy"),
        (LightEffect.Flash, "Nháy"), (LightEffect.Wink, "Chớp"), (LightEffect.Random, "Ngẫu nhiên"),
    };
    private static readonly string[] Swatches = { "FF0000", "FF7A00", "FFD000", "00FF00", "00B4FF", "8A2BE2", "FFFFFF" };

    /// <summary>False until the controller has been read once; before that, control changes are not applied.</summary>
    private bool _padReady;

    private void BuildPadControls()
    {
        var seg = (Style)FindResource("Seg");
        var chip = (Style)FindResource("Chip");
        foreach (var (fx, name) in Effects)
        {
            var r = new RadioButton { Style = seg, GroupName = "fx", Content = L(name), Tag = fx, MinHeight = 38, FontSize = 13, Margin = new Thickness(2), Padding = new Thickness(1) };
            r.Checked += (_, _) => PadChange(r, () => _hw.SetLedAsync(null, (LightEffect)r.Tag, null));
            EffectGrid.Children.Add(r);
        }
        foreach (byte lvl in new byte[] { 0, 25, 50, 75, 100 })
        {
            var r = new RadioButton { Style = seg, GroupName = "ledb", Content = lvl == 0 ? "0" : $"{lvl}", Tag = lvl, MinHeight = 38, FontSize = 13, Margin = new Thickness(2), Padding = new Thickness(1) };
            r.Checked += (_, _) => PadChange(r, () => _hw.SetLedAsync((byte)r.Tag, null, null));
            LedBrightGrid.Children.Add(r);
        }
        foreach (var (sp, name) in new[] { (LightSpeed.Slow, "Chậm"), (LightSpeed.Normal, "Vừa"), (LightSpeed.Fast, "Nhanh") })
        {
            var r = new RadioButton { Style = seg, GroupName = "spd", Content = L(name), Tag = sp, MinHeight = 38, FontSize = 13, Margin = new Thickness(2), Padding = new Thickness(1) };
            r.Checked += (_, _) => PadChange(r, () => _hw.SetLedAsync(null, null, (LightSpeed)r.Tag));
            SpeedGrid.Children.Add(r);
        }
        foreach (var hex in Swatches)
        {
            var c = Rgb.Parse(hex);
            var b = new Button
            {
                Style = chip, Tag = c, MinHeight = 34, Margin = new Thickness(2),
                Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)),
            };
            b.Click += (_, _) =>
            {
                if (!_padReady) return;
                _ = Guard(async () => { await _hw.SetLedColorAsync((Rgb)b.Tag); Status(L("Màu đèn {0}", b.Tag)); await RefreshPad(); });
            };
            ColorGrid.Children.Add(b);
        }
    }

    // ───────────────────────── button mapping tab ─────────────────────────

    /// <summary>The side panel only remaps the two back buttons (full remapping is for a dedicated full-screen editor / zonectl).</summary>
    private static readonly (PadButton b, string label)[] Sources =
    {
        (PadButton.M1, "M1 (sau trái)"), (PadButton.M2, "M2 (sau phải)"),
    };

    /// <summary>A back button becomes one target or a combo of at most two.</summary>
    private const int MaxTargets = 2;

    /// <summary>(token understood by ButtonMapping.Parse, label).</summary>
    private static readonly (string token, string label)[] Targets =
    {
        ("a", "A"), ("b", "B"), ("x", "X"), ("y", "Y"), ("lb", "LB"), ("rb", "RB"), ("lt", "LT"), ("rt", "RT"),
        ("up", "↑"), ("down", "↓"), ("left", "←"), ("right", "→"), ("ls", "LS"), ("rs", "RS"), ("lmb", "🖱L"), ("rmb", "🖱R"),
        ("mmb", "🖱M"), ("wheelup", "🖱▲"), ("wheeldown", "🖱▼"), ("key:esc", "Esc"), ("key:enter", "Enter"), ("key:space", "Space"), ("key:tab", "Tab"), ("shift", "Shift"),
        ("ctrl", "Ctrl"), ("alt", "Alt"), ("key:f", "F"), ("key:e", "E"), ("key:r", "R"), ("key:q", "Q"), ("key:m", "M"), ("key:i", "I"),
        ("key:f13", "F13"), ("key:f14", "F14"), ("key:f15", "F15"), ("key:f16", "F16"), ("key:f17", "F17"), ("key:f18", "F18"), ("key:f19", "F19"), ("key:f20", "F20"),
    };

    private PadButton _mapSource = PadButton.M1;
    private readonly List<ToggleButton> _targetOrder = new();

    private void BuildMapControls()
    {
        var seg = (Style)FindResource("Seg");
        var tile = (Style)FindResource("Tile");
        foreach (var (b, label) in Sources)
        {
            var r = new RadioButton { Style = seg, GroupName = "src", Content = L(label), Tag = b, MinHeight = 40, FontSize = 14, Padding = new Thickness(1), Margin = new Thickness(2) };
            r.Checked += (_, _) => { _mapSource = (PadButton)r.Tag; if (!_suppress) _ = LoadMapping(); };
            SrcGrid.Children.Add(r);
        }
        ((RadioButton)SrcGrid.Children[0]).IsChecked = true;
        foreach (var (token, label) in Targets)
        {
            var t = new ToggleButton { Style = tile, Content = label, Tag = token, MinHeight = 34, FontSize = 12, Padding = new Thickness(1), Margin = new Thickness(2) };
            t.SetResourceReference(BackgroundProperty, "CardHi");
            t.Checked += (_, _) =>
            {
                // Keep at most MaxTargets selected: the newest wins, the oldest is released.
                if (_suppress) return;
                _targetOrder.Remove(t); _targetOrder.Add(t);
                while (_targetOrder.Count(x => x.IsChecked == true) > MaxTargets)
                {
                    var oldest = _targetOrder.First(x => x.IsChecked == true);
                    _targetOrder.Remove(oldest);
                    oldest.IsChecked = false;
                }
            };
            t.Unchecked += (_, _) => _targetOrder.Remove(t);
            TgtGrid.Children.Add(t);
        }
        foreach (var (act, label) in new[] { ("LT", "L2"), ("RT", "R2"), ("LB", "L1"), ("RB", "R1"), ("always", L("Luôn")), ("invx", L("Đảo X")), ("invy", L("Đảo Y")) })
        {
            ToggleButton t = act.StartsWith("inv")
                ? new ToggleButton { Style = tile }
                : new RadioButton { Style = seg, GroupName = "gyroact" };
            t.Content = label; t.Tag = act; t.MinHeight = 34; t.FontSize = 13; t.Padding = new Thickness(1); t.Margin = new Thickness(2);
            if (act.StartsWith("inv")) t.SetResourceReference(BackgroundProperty, "CardHi");
            t.Checked += (_, _) => GyroOption_Changed(t);
            t.Unchecked += (_, _) => GyroOption_Changed(t);
            GyroActGrid.Children.Add(t);
        }
        LoadGyroOptions();
    }

    private async Task LoadMapping()
    {
        try
        {
            var m = await _hw.GetButtonMapAsync(_mapSource);
            ShowMapping(m);
        }
        catch (Exception e) { MapCurrent.Text = L("Không đọc được tay cầm: ") + e.Message; }
    }

    private void ShowMapping(ButtonMapping m)
    {
        var tokens = m.Tokens.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool prev = _suppress;
        _suppress = true;
        _targetOrder.Clear();
        foreach (ToggleButton t in TgtGrid.Children)
        {
            t.IsChecked = tokens.Contains((string)t.Tag);
            if (t.IsChecked == true) _targetOrder.Add(t);
        }
        _suppress = prev;
        var label = Sources.First(s => s.b == _mapSource).label;
        MapCurrent.Text = $"{label} → {(m.IsEmpty ? L("(không làm gì)") : m.ToString())}" + (m.HasUnknownParts ? L(" · có phần chưa giải mã, Áp dụng sẽ thay thế") : "");
    }

    private MapperWindow? _mapper;

    /// <summary>Opens the full-screen mapping editor (the side panel hides meanwhile).</summary>
    private void Mapper_Click(object sender, RoutedEventArgs e)
    {
        if (_mapper != null) return;
        HidePanel();
        _mapper = new MapperWindow(_hw, _cfg, Osd, () => { _mapper = null; _ = LoadMapping(); });
        _mapper.Show();
    }

    private void MapApply_Click(object sender, RoutedEventArgs e) => _ = Guard(async () =>
    {
        var tokens = TgtGrid.Children.OfType<ToggleButton>().Where(t => t.IsChecked == true).Select(t => (string)t.Tag).ToList();
        var map = tokens.Count == 0 ? new ButtonMapping() : ButtonMapping.Parse(tokens);
        await _hw.SetButtonMapAsync(_mapSource, map);
        ShowMapping(await _hw.GetButtonMapAsync(_mapSource));
        Status(L("Đã đổi nút (chưa lưu vào tay cầm)."));
    });

    private void MapDefault_Click(object sender, RoutedEventArgs e) => _ = Guard(async () =>
    {
        await _hw.ResetButtonMapAsync(_mapSource);
        ShowMapping(await _hw.GetButtonMapAsync(_mapSource));
    });

    // ───────────────────────── gyro options (map tab) ─────────────────────────

    private static double SensToDps(double s) => 600.0 / Math.Max(1, s);
    private static double DpsToSens(double dps) => Math.Clamp(Math.Round(600.0 / Math.Max(1, dps)), 1, 20);

    private void LoadGyroOptions()
    {
        bool prev = _suppress;
        _suppress = true;
        try
        {
            var g = _cfg.Gyro;
            GyroSensText.Text = $"{DpsToSens(g.FullScaleDps):0}";
            foreach (ToggleButton t in GyroActGrid.Children)
            {
                var tag = (string)t.Tag;
                t.IsChecked = tag switch
                {
                    "invx" => g.InvertX,
                    "invy" => g.InvertY,
                    _ => string.Equals(tag, g.Activation, StringComparison.OrdinalIgnoreCase),
                };
            }
        }
        finally { _suppress = prev; }
    }

    private void GyroOption_Changed(ToggleButton t)
    {
        if (_suppress || GyroActGrid == null) return;
        var tag = (string)t.Tag;
        var g = _cfg.Gyro;
        if (tag == "invx") g.InvertX = t.IsChecked == true;
        else if (tag == "invy") g.InvertY = t.IsChecked == true;
        else if (t.IsChecked == true) g.Activation = tag;
        else return;
        Debounce(GyroActGrid, 500, () => { _cfg.Save(); return Task.CompletedTask; }); // engine reads settings live
        UpdateGyroText();
    }

    private void GyroSens_Click(object sender, RoutedEventArgs e)
    {
        double v = Math.Clamp(DpsToSens(_cfg.Gyro.FullScaleDps) + int.Parse((string)((Button)sender).Tag), 1, 20);
        _cfg.Gyro.FullScaleDps = SensToDps(v);
        GyroSensText.Text = $"{v:0}";
        Debounce(GyroSensText, 500, () => { _cfg.Save(); return Task.CompletedTask; }); // engine reads it live
    }

    private void UpdateGyroText()
    {
        var a = _cfg.Gyro.Activation;
        var name = a switch { "LT" => "L2", "RT" => "R2", "LB" => "L1", "RB" => "R1", _ => null };
        if (GyroBtn.IsChecked == true)
            GyroText.Text = name == null ? L("gyro luôn bật") : L("giữ {0} để ngắm bằng gyro", name);
    }

    // ───────────────────────── gyro aim ─────────────────────────

    private Gyro.GyroAim? _gyro;

    /// <summary>Starts gyro aim at panel start when it was left on.</summary>
    private void InitGyro()
    {
        _suppress = true;
        GyroBtn.IsChecked = _cfg.Gyro.Enabled;
        GyroBtn.Content = L(_cfg.Gyro.Enabled ? "Bật" : "Tắt");
        _suppress = false;
        if (_cfg.Gyro.Enabled) _ = Guard(() => SetGyro(true));
    }

    private async Task SetGyro(bool on)
    {
        if (on)
        {
            _gyro ??= new Gyro.GyroAim(_cfg.Gyro, msg => Dispatcher.BeginInvoke(() => Status(msg)));
            await Task.Run(_gyro.Start);
        }
        else if (_gyro != null)
        {
            await Task.Run(_gyro.Stop);
        }
        GyroText.Text = L("giữ L2 để ngắm bằng gyro");
        UpdateGyroText();
    }

    private void Gyro_Changed(object sender, RoutedEventArgs e)
    {
        if (GyroBtn == null) return;
        bool on = GyroBtn.IsChecked == true;
        GyroBtn.Content = L(on ? "Bật" : "Tắt");
        if (_suppress) return;
        _cfg.Gyro.Enabled = on;
        _cfg.Save();
        _ = Guard(async () =>
        {
            try { await SetGyro(on); }
            catch
            {
                _suppress = true; GyroBtn.IsChecked = false; GyroBtn.Content = L("Tắt"); _suppress = false;
                _cfg.Gyro.Enabled = false; _cfg.Save();
                throw;
            }
        });
    }

    /// <summary>Headless check over SSH: runs gyro aim for <paramref name="seconds"/>, printing stats every second.</summary>
    public static int GyroTest(PanelConfig cfg, int seconds)
    {
        var g = new Gyro.GyroAim(cfg.Gyro, Console.WriteLine);
        try
        {
            g.Start();
            for (int i = 0; i < seconds; i++) { Thread.Sleep(1000); Console.WriteLine(g.Stats()); }
            return 0;
        }
        catch (Exception e) { Console.WriteLine("error: " + e.Message); return 1; }
        finally { g.Stop(); }
    }

    private void PadChange(Control c, Func<Task> apply)
    {
        if (_suppress || !_padReady) return;
        Touch(c);
        _ = Guard(apply);
    }

    private async Task RefreshPad()
    {
        PadSnapshot snap;
        try { snap = await _hw.ReadPadAsync(); }
        catch (Exception e)
        {
            PadNote.Text = L("Không đọc được tay cầm: ") + e.Message;
            PadNote.Visibility = Visibility.Visible;
            return;
        }
        _suppress = true;
        try
        {
            if (!RecentlyTouched(VibSlider)) { VibSlider.Value = snap.Vibration.Left; VibText.Text = $"{snap.Vibration.Left}"; }
            if (!RecentlyTouched(DzSlider)) { DzSlider.Value = snap.Deadzone.LeftInner; DzText.Text = $"{snap.Deadzone.LeftInner}%"; }
            foreach (RadioButton r in EffectGrid.Children) r.IsChecked = (LightEffect)r.Tag == snap.Led.Effect;
            foreach (RadioButton r in LedBrightGrid.Children) r.IsChecked = (byte)r.Tag == snap.Led.Brightness;
            foreach (RadioButton r in SpeedGrid.Children) r.IsChecked = (LightSpeed)r.Tag == snap.Led.Speed;
            foreach (Button b in ColorGrid.Children)
                b.Content = (Rgb)b.Tag == snap.Color ? new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), Foreground = Brushes.Black, FontSize = 16 } : null;
        }
        finally { _suppress = false; _padReady = true; }
    }

    private void Vib_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VibText != null) VibText.Text = $"{(int)e.NewValue}";
        if (_suppress || !_padReady) return;
        Touch(VibSlider);
        byte v = (byte)e.NewValue;
        Debounce(VibSlider, 300, () => _hw.SetVibrationAsync(v));
    }

    private void Dz_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DzText != null) DzText.Text = $"{(int)e.NewValue}%";
        if (_suppress || !_padReady) return;
        Touch(DzSlider);
        byte v = (byte)e.NewValue;
        Debounce(DzSlider, 300, () => _hw.SetInnerDeadzoneAsync(v));
    }

    private async void PadSave_Click(object sender, RoutedEventArgs e) =>
        await Guard(async () => { await _hw.SavePadAsync(); Status(L("Đã lưu cài đặt vào tay cầm.")); });

    private async void PadRestore_Click(object sender, RoutedEventArgs e) =>
        await Guard(async () =>
        {
            var lines = await _hw.RestorePadAsync();
            var done = lines.Where(l => !l.EndsWith("nothing stored")).ToList();
            Status(done.Count == 0 ? L("Tay cầm: không có gì để khôi phục.") : string.Join(" | ", done));
            _userTouched.Clear();
            await RefreshPad();
        });

    // ───────────────────────── refresh ─────────────────────────

    private async Task OnTick()
    {
        _tickCount++;
        UpdateClock();
        if (_tickCount % 2 == 0) await Refresh(full: _tickCount % 4 == 0);
        if (_tickCount % 5 == 0 && TabPad.IsChecked == true) await RefreshPad();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString(_cfg.Use24hClock ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
        DateText.Text = now.ToString("dddd, dd/MM", Loc.Culture);
    }

    private bool RecentlyTouched(object control, double seconds = 2.5) =>
        _userTouched.TryGetValue(control, out var t) && (DateTime.UtcNow - t).TotalSeconds < seconds
        || control is Slider s && s.IsMouseCaptureWithin;

    private async Task Refresh(bool full)
    {
        var snap = await _hw.ReadAsync();
        (TdpReading? tdp, string? tdpErr) = full || _tdpUnknown ? await _hw.ReadTdpAsync() : (null, null);
        if (full) UpdateTdpAvailability();

        _suppress = true;
        try
        {
            if (snap.Battery is { Present: true } b)
            {
                BatteryText.Text = $"{b.Percent}%";
                ChargeIcon.Visibility = b.AcOnline == true ? Visibility.Visible : Visibility.Collapsed;
            }
            else BatteryText.Text = "AC";

            if (snap.Brightness is int br && !RecentlyTouched(BrightnessSlider)) { BrightnessSlider.Value = br; BrightnessText.Text = br.ToString(); }
            BrightnessSlider.IsEnabled = snap.Brightness != null;

            if (snap.Speaker is { } spk)
            {
                if (!RecentlyTouched(VolumeSlider)) { VolumeSlider.Value = spk.Percent; VolumeText.Text = spk.Percent.ToString(); }
                if (!RecentlyTouched(SpkMuteBtn)) SpkMuteBtn.IsChecked = spk.Muted;
                VolumeIcon.Text = spk.Muted ? "" : "";
            }
            if (snap.Mic is { } mic) { if (!RecentlyTouched(MicMuteBtn)) MicMuteBtn.IsChecked = mic.Muted; }
            MicMuteBtn.IsEnabled = snap.Mic != null;

            if (snap.PowerMode is { } pm && !RecentlyTouched(PmEff))
            {
                PmEff.IsChecked = pm == PowerModeKind.Efficiency;
                PmBal.IsChecked = pm == PowerModeKind.Balanced;
                PmPerf.IsChecked = pm == PowerModeKind.Performance;
            }

            if (snap.Epp is { } epp && !RecentlyTouched(EppSlider))
            {
                uint v = snap.Battery?.AcOnline == false ? epp.Dc : epp.Ac;
                EppSlider.Value = v;
                EppValueText.Text = v.ToString();
            }

            if (tdp != null)
            {
                _tdpUnknown = false;
                if (!RecentlyTouched(TdpSlider, 4))
                {
                    TdpSlider.Value = Math.Clamp(tdp.Limits.Stapm, TdpSlider.Minimum, TdpSlider.Maximum);
                    TdpValueText.Text = $"{tdp.Limits.Stapm:0.#} W";
                }
                var l = tdp.Limits;
                string lim = l.Stapm == l.Fast && l.Fast == l.Slow ? $"{l.Stapm:0.#} W" : $"{l.Stapm:0.#}/{l.Fast:0.#}/{l.Slow:0.#} W";
                TdpLiveText.Text = L("SMU: giới hạn {0} · đang dùng {1} W · {2} °C", lim, $"{tdp.StapmValue:0.0}", $"{tdp.TctlTemp:0}");
                UpdateFan();
            }
            else if (tdpErr != null)
            {
                _tdpUnknown = true;
                TdpLiveText.Text = Hardware.TdpAvailable ? L(tdpErr) : "";
                TdpValueText.Text = "-- W";
            }
        }
        finally { _suppress = false; _ready = true; }
    }

    private bool _tdpUnknown = true;

    // ───────────────────────── fan (via ZoneService) ─────────────────────────

    private void UpdateFan()
    {
        FanCard.Visibility = _hw.LastFanMode is null ? Visibility.Collapsed : Visibility.Visible;
        if (_hw.LastFan is { } f) FanText.Text = L("{0} rpm · {1}% · {2} °C", f.Rpm, f.DutyPercent, f.CpuTempC);
        if (_hw.LastFanMode is not { } mode || RecentlyTouched(FanAuto)) return;
        bool prev = _suppress;
        _suppress = true;
        try
        {
            FanAuto.IsChecked = mode == "Auto";
            FanCurve.IsChecked = mode == "Curve";
            FanFixed.IsChecked = mode == "Fixed";
            FanFixedRow.Visibility = mode == "Fixed" ? Visibility.Visible : Visibility.Collapsed;
            if (_hw.LastFanFixedDuty is int d && !RecentlyTouched(FanSlider)) { FanSlider.Value = d; FanDutyText.Text = $"{d}%"; }
        }
        finally { _suppress = prev; }
    }

    private void FanMode_Checked(object sender, RoutedEventArgs e)
    {
        if (FanFixedRow == null) return;
        FanFixedRow.Visibility = sender == FanFixed ? Visibility.Visible : Visibility.Collapsed;
        if (_suppress || !_ready) return;
        Touch(FanAuto);
        string mode = sender == FanFixed ? "fixed" : sender == FanCurve ? "curve" : "auto";
        int? duty = sender == FanFixed ? (int)FanSlider.Value : null;
        _ = Guard(async () => { await _hw.SetFanAsync(mode, duty); UpdateFan(); });
    }

    private void FanSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FanDutyText != null) FanDutyText.Text = $"{(int)e.NewValue}%";
        if (_suppress || !_ready) return;
        Touch(FanSlider);
        int v = (int)e.NewValue;
        Debounce(FanSlider, 400, () => _hw.SetFanAsync("fixed", v));
    }

    private void UpdateRadios()
    {
        _suppress = true;
        try
        {
            WifiBtn.IsEnabled = _radios.HasWifi;
            BtBtn.IsEnabled = _radios.HasBluetooth;
            if (!RecentlyTouched(WifiBtn)) WifiBtn.IsChecked = _radios.WifiOn;
            if (!RecentlyTouched(BtBtn)) BtBtn.IsChecked = _radios.BluetoothOn;
        }
        finally { _suppress = false; }
    }

    // ───────────────────────── user changes ─────────────────────────

    private void Touch(object c) => _userTouched[c] = DateTime.UtcNow;

    private sealed class Debouncer
    {
        public readonly DispatcherTimer Timer = new();
        public Func<Task>? Pending;
    }

    /// <summary>Runs the LAST action given for <paramref name="key"/> once input has been quiet for <paramref name="ms"/>.</summary>
    private void Debounce(object key, int ms, Func<Task> action)
    {
        if (!_debounce.TryGetValue(key, out var d))
        {
            d = new Debouncer();
            d.Timer.Tick += async (_, _) =>
            {
                d.Timer.Stop();
                if (d.Pending is { } a) { d.Pending = null; await Guard(a); }
            };
            _debounce[key] = d;
        }
        d.Pending = action;
        d.Timer.Stop();
        d.Timer.Interval = TimeSpan.FromMilliseconds(ms);
        d.Timer.Start();
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Status(ex.Message); }
    }

    private void Status(string msg)
    {
        StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {msg}";
        StatusText.Visibility = Visibility.Visible;
    }

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        BrightnessText.Text = ((int)e.NewValue).ToString();
        if (_suppress || !_ready) return;
        Touch(BrightnessSlider);
        int v = (int)e.NewValue;
        Debounce(BrightnessSlider, 120, () => _hw.SetBrightnessAsync(v));
    }

    private void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        VolumeText.Text = ((int)e.NewValue).ToString();
        if (_suppress || !_ready) return;
        Touch(VolumeSlider);
        int v = (int)e.NewValue;
        Debounce(VolumeSlider, 60, () => _hw.SetVolumeAsync(v));
    }

    private void SpkMute_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_ready) return;
        Touch(SpkMuteBtn);
        bool m = SpkMuteBtn.IsChecked == true;
        VolumeIcon.Text = m ? "" : "";
        _ = Guard(() => _hw.SetMuteAsync(AudioFlow.Render, m));
    }

    private void MicMute_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_ready) return;
        Touch(MicMuteBtn);
        bool m = MicMuteBtn.IsChecked == true;
        _ = Guard(() => _hw.SetMuteAsync(AudioFlow.Capture, m));
    }

    private void Wifi_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_ready) return;
        Touch(WifiBtn);
        bool on = WifiBtn.IsChecked == true;
        _ = Guard(async () => { if (!await _radios.SetWifiAsync(on)) Status(L("Windows từ chối đổi Wi-Fi.")); });
    }

    private void Bt_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_ready) return;
        Touch(BtBtn);
        bool on = BtBtn.IsChecked == true;
        _ = Guard(async () => { if (!await _radios.SetBluetoothAsync(on)) Status(L("Windows từ chối đổi Bluetooth.")); });
    }

    private void PowerMode_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_ready) return;
        Touch(PmEff);
        var mode = sender == PmEff ? PowerModeKind.Efficiency : sender == PmPerf ? PowerModeKind.Performance : PowerModeKind.Balanced;
        _ = Guard(() => _hw.SetPowerModeAsync(mode));
    }

    private void Epp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        EppValueText.Text = ((int)e.NewValue).ToString();
        if (_suppress || !_ready) return;
        Touch(EppSlider);
        uint v = (uint)e.NewValue;
        Debounce(EppSlider, 400, () => _hw.SetEppAsync(v));
    }

    private void Tdp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        TdpValueText.Text = $"{e.NewValue:0.#} W";
        if (_suppress || !_ready) return;
        Touch(TdpSlider);
        Debounce(TdpSlider, 500, ApplyTdp);
    }

    private void ApplyTdpNow()
    {
        Touch(TdpSlider);
        if (_debounce.TryGetValue(TdpSlider, out var d)) { d.Timer.Stop(); d.Pending = null; }
        _ = Guard(ApplyTdp);
    }

    private async Task ApplyTdp()
    {
        double w = TdpSlider.Value;
        await _hw.SetTdpAsync(w);
        Status(L("Đã đặt TDP {0} W", $"{w:0.#}"));
        await Refresh(full: true);
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        await Guard(async () =>
        {
            var lines = await _hw.RestorePerformanceAsync();
            Status(lines.Count == 0 ? L("Không có gì để khôi phục.") : string.Join(" | ", lines.Where(l => !l.EndsWith("nothing stored"))));
            _userTouched.Clear();
            await Refresh(full: true);
        });
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => App.QuitByUser();

    private void Oled_Click(object sender, RoutedEventArgs e)
    {
        var name = OledBtn.IsChecked == true ? Theme.Oled : Theme.Dark;
        Theme.Apply(name);
        _cfg.Theme = name;
        _cfg.Save();
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _ignoreDeactivateUntil = DateTime.UtcNow.AddSeconds(30);
            var exe = Environment.ProcessPath!;
            Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = true, Verb = "runas" });
            App.Quit();
        }
        catch (Win32Exception) { Status(L("Đã huỷ yêu cầu quyền admin.")); }
    }

    private async void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || !_cfg.ReapplyTdpOnResume || _hw.LastAppliedTdp is not double w) return;
        await Task.Delay(3000);
        await Dispatcher.InvokeAsync(() => Guard(async () => { await _hw.SetTdpAsync(w); Status(L("Áp lại TDP {0} W sau khi thức dậy", $"{w:0.#}")); }));
    }

    // ───────────────────────── keyboard / gamepad navigation ─────────────────────────

    private enum Nav { Up, Down, Left, Right, Accept, Back, PrevTab, NextTab }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Nav? n = e.Key switch
        {
            Key.Up => Nav.Up, Key.Down => Nav.Down, Key.Left => Nav.Left, Key.Right => Nav.Right,
            Key.Enter or Key.Space => Nav.Accept, Key.Escape => Nav.Back,
            Key.PageUp => Nav.PrevTab, Key.PageDown => Nav.NextTab,
            _ => null,
        };
        if (n is { } nav) { Navigate(nav); e.Handled = true; }
    }

    private void Navigate(Nav nav)
    {
        if (nav == Nav.Back) { HidePanel(); return; }
        if (nav is Nav.PrevTab or Nav.NextTab) { SwitchTab(nav == Nav.NextTab); return; }
        if (Keyboard.FocusedElement is not FrameworkElement el || !Root.IsAncestorOf(el))
        {
            FocusFirst();
            return;
        }
        switch (nav)
        {
            case Nav.Left or Nav.Right when el is Slider s:
                s.Value = Math.Clamp(s.Value + (nav == Nav.Right ? s.SmallChange : -s.SmallChange), s.Minimum, s.Maximum);
                break;
            case Nav.Up or Nav.Down or Nav.Left or Nav.Right:
                var dir = nav switch
                {
                    Nav.Up => FocusNavigationDirection.Up, Nav.Down => FocusNavigationDirection.Down,
                    Nav.Left => FocusNavigationDirection.Left, _ => FocusNavigationDirection.Right,
                };
                el.MoveFocus(new TraversalRequest(dir));
                if (Keyboard.FocusedElement is FrameworkElement now) now.BringIntoView();
                break;
            case Nav.Accept:
                Activate(el);
                break;
        }
    }

    private static void Activate(FrameworkElement el)
    {
        switch (el)
        {
            case RadioButton r: r.IsChecked = true; break;
            case ToggleButton t: t.IsChecked = t.IsChecked != true; break;
            case Button b when new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke) is IInvokeProvider p: p.Invoke(); break;
        }
    }

    private ushort _padPrev;
    private Nav? _heldDir;
    private DateTime _heldNext;

    private void PollGamepad()
    {
        if (XInput.GetFirst() is not { } st) return;
        var g = st.Gamepad;
        ushort pressed = (ushort)(g.Buttons & ~_padPrev);
        _padPrev = g.Buttons;

        if ((pressed & XInput.A) != 0) Navigate(Nav.Accept);
        if ((pressed & XInput.B) != 0) { Navigate(Nav.Back); return; }
        if ((pressed & XInput.LB) != 0) Navigate(Nav.PrevTab);
        if ((pressed & XInput.RB) != 0) Navigate(Nav.NextTab);

        const short T = 20000; // ~60% stick deflection
        Nav? dir =
            (g.Buttons & XInput.DPAD_UP) != 0 || g.ThumbLY > T ? Nav.Up :
            (g.Buttons & XInput.DPAD_DOWN) != 0 || g.ThumbLY < -T ? Nav.Down :
            (g.Buttons & XInput.DPAD_LEFT) != 0 || g.ThumbLX < -T ? Nav.Left :
            (g.Buttons & XInput.DPAD_RIGHT) != 0 || g.ThumbLX > T ? Nav.Right : null;

        var now = DateTime.UtcNow;
        if (dir != _heldDir)
        {
            _heldDir = dir;
            if (dir is { } d) { Navigate(d); _heldNext = now.AddMilliseconds(380); }
        }
        else if (dir is { } d && now >= _heldNext)
        {
            Navigate(d);
            _heldNext = now.AddMilliseconds(90);
        }
    }

    /// <summary>Debug aid: renders the panel (with live data) to a PNG without showing a window.</summary>
    /// <summary>Debug aid: renders the full-screen mapper (1600×900 layout) to a PNG.</summary>
    public async Task MapperSnapshotAsync(string path)
    {
        var root = MapperWindow.BuildForSnapshot(_hw, _cfg, out var w);
        await w.LoadAsync();
        var size = new Size(1600, 900);
        root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }

    public async Task SnapshotAsync(string path, string? tab = null, int? heightPx = null, bool flipTheme = false)
    {
        if (flipTheme)
        {
            // dev check: host the content like the real panel, then switch theme the way the OLED button does
            CreateHost();
            Theme.Apply(Theme.Current == Theme.Oled ? Theme.Dark : Theme.Oled);
            OledBtn.IsChecked = Theme.Current == Theme.Oled;
        }
        if (tab == "map") { TabMap.IsChecked = true; await LoadMapping(); }
        if (tab == "perf") TabPerf.IsChecked = true;
        if (tab == "pad") { TabPad.IsChecked = true; await RefreshPad(); }
        UpdateClock();
        AdminPanel.Visibility = Hardware.TdpAvailable ? Visibility.Collapsed : Visibility.Visible;
        await _radios.InitAsync();
        UpdateRadios();
        await Refresh(full: true);
        RootScale.ScaleX = RootScale.ScaleY = _cfg.UiScale;
        var work = Win32.PrimaryWorkArea();
        var size = new Size(_cfg.PhysicalWidth, heightPx ?? Math.Max(600, work.Bottom - work.Top));
        RootHost.SetResourceReference(Panel.BackgroundProperty, "Bg");
        RootHost.Measure(size);
        RootHost.Arrange(new Rect(size));
        RootHost.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(RootHost);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = System.IO.File.Create(path);
        enc.Save(f);
    }

    public void Cleanup()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _hook?.Dispose();
        _host?.Dispose();
        StopHotkeys();
        StopDials();
        _gyro?.Dispose();
        _hw.Dispose();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Alt+F4 etc. only hides; use "Thoát panel" or --exit to quit.
        if (App.Quitting) return;
        e.Cancel = true;
        HidePanel();
    }
}
