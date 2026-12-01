using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ZoneCore.Hid;
using ZonePanel.Native;
using ZonePanel.Services;
using static ZonePanel.Loc;

namespace ZonePanel;

/// <summary>
/// Full-screen button-mapping editor: a drawing of the ZOTAC ZONE where every remappable control is a hotspot,
/// and a target picker on the right. Hosted like the panel (HwndSource created topmost, so it shows above the Xbox
/// full-screen experience when started with UIAccess). Designed at 1600×900 and scaled uniformly to the screen.
/// Gamepad: D-pad/left stick move, A select, B close. Touch works everywhere.
/// </summary>
internal sealed class MapperWindow
{
    private const double W = 1600, H = 900;

    private readonly Hardware _hw;
    private readonly PanelConfig _cfg;
    private readonly Action<string> _osd;
    private readonly Action _closed;
    private readonly HwndSource _host;
    private readonly Grid _root;
    private readonly Dictionary<PadButton, (ToggleButton spot, TextBlock label)> _spots = new();
    private readonly Dictionary<PadButton, ButtonMapping> _maps = new();
    private readonly List<ToggleButton> _targets = new();
    private readonly WrapPanel _targetPanel = new();
    private readonly StackPanel _dialPanel = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _title = new() { FontSize = 30, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _current = new() { FontSize = 18, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    private readonly TextBlock _status = new() { FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
    private readonly DispatcherTimer _pad = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private PadButton? _selected;
    private string? _selectedDial; // "left" / "right"
    private ushort _padPrev;
    private int _heldDir = -1;
    private DateTime _heldNext;

    private Brush Fg => (Brush)Application.Current.FindResource("Fg");
    private Brush Sub => (Brush)Application.Current.FindResource("Sub");
    private Brush Accent => (Brush)Application.Current.FindResource("Accent");
    private Brush Card => (Brush)Application.Current.FindResource("Card");
    private Brush CardHi => (Brush)Application.Current.FindResource("CardHi");

    public MapperWindow(Hardware hw, PanelConfig cfg, Action<string> osd, Action closed)
    {
        _hw = hw; _cfg = cfg; _osd = osd; _closed = closed;
        _root = new Grid { Width = W, Height = H, Background = (Brush)Application.Current.FindResource("Bg") };
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(980) });
        _root.ColumnDefinitions.Add(new ColumnDefinition());
        _root.Children.Add(BuildDevice());
        var right = BuildPicker();
        Grid.SetColumn(right, 1);
        _root.Children.Add(right);
        Loc.Apply(_root);
        _root.PreviewKeyDown += OnKey;

        var view = new Viewbox { Stretch = Stretch.Uniform, Child = _root };
        const int WS_POPUP = unchecked((int)0x80000000), WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;
        _host = new HwndSource(new HwndSourceParameters("ZoneMapper")
        {
            WindowStyle = WS_POPUP, ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW, Width = 800, Height = 450,
        }) { RootVisual = new Border { Background = _root.Background, Child = view } };
        _host.CompositionTarget.BackgroundColor = ((SolidColorBrush)_root.Background).Color;
        _pad.Tick += (_, _) => PollGamepad();
    }

    /// <summary>Headless render for documentation/checks.</summary>
    public static FrameworkElement BuildForSnapshot(Hardware hw, PanelConfig cfg, out MapperWindow w)
    {
        w = new MapperWindow(hw, cfg, _ => { }, () => { });
        return w._root;
    }

    public async Task LoadAsync()
    {
        _status.Text = L("Đang đọc map từ tay cầm…");
        try
        {
            foreach (var b in Enum.GetValues<PadButton>()) _maps[b] = await _hw.GetButtonMapAsync(b);
            foreach (var b in _maps.Keys) UpdateSpotLabel(b);
            _status.Text = "";
        }
        catch (Exception e) { _status.Text = L("Không đọc được tay cầm: ") + e.Message; }
        Select(PadButton.M1);
    }

    public void Show()
    {
        var mon = Win32.PrimaryMonitor();
        Win32.SetWindowPos(_host.Handle, Win32.HWND_TOPMOST, mon.Left, mon.Top, mon.Right - mon.Left, mon.Bottom - mon.Top, 0x40 /*SWP_SHOWWINDOW*/);
        Win32.ForceForeground(_host.Handle);
        _padPrev = XInput.GetFirst()?.Gamepad.Buttons ?? 0;
        _pad.Start();
        _ = LoadAsync();
        Keyboard.Focus(_spots[PadButton.M1].spot);
    }

    public void Close()
    {
        _pad.Stop();
        _host.Dispose();
        _closed();
    }

    // ───────────────────────── device drawing ─────────────────────────

    private Canvas BuildDevice()
    {
        var c = new Canvas { Width = 980, Height = 900 };
        var hint = new TextBlock { Text = "Chọn nút cần đổi trên máy", FontSize = 22, Foreground = Sub };
        Canvas.SetLeft(hint, 40); Canvas.SetTop(hint, 30); c.Children.Add(hint);

        // body, grips, screen
        var body = new Path
        {
            Fill = new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x37)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x3C, 0x41, 0x4D)), StrokeThickness = 3,
            Data = Geometry.Parse("M 150,190 Q 150,150 200,150 L 780,150 Q 830,150 830,190 L 940,560 Q 955,640 880,660 L 820,670 Q 760,680 735,620 L 700,560 L 280,560 L 245,620 Q 220,680 160,670 L 100,660 Q 25,640 40,560 Z"),
        };
        c.Children.Add(body);
        var screen = new Rectangle { Width = 380, Height = 300, RadiusX = 14, RadiusY = 14, Fill = new SolidColorBrush(Color.FromRgb(0x0C, 0x0E, 0x12)) };
        Canvas.SetLeft(screen, 300); Canvas.SetTop(screen, 205); c.Children.Add(screen);
        var brand = new TextBlock { Text = "ZOTAC ZONE", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0x30, 0x35, 0x40)) };
        Canvas.SetLeft(brand, 410); Canvas.SetTop(brand, 335); c.Children.Add(brand);

        // shoulders (top edge)
        Spot(c, PadButton.LT, "LT", 175, 70, 140, 36, round: false);
        Spot(c, PadButton.LB, "LB", 185, 112, 120, 32, round: false);
        Spot(c, PadButton.RT, "RT", 665, 70, 140, 36, round: false);
        Spot(c, PadButton.RB, "RB", 675, 112, 120, 32, round: false);

        // left side: stick, dial, D-pad, touchpad
        Spot(c, PadButton.LS, "LS", 175, 200, 80, 80, round: true);
        DialSpot(c, "left", 186, 292, 58);
        Spot(c, PadButton.Up, "↑", 197, 360, 36, 36, round: false);
        Spot(c, PadButton.Left, "←", 159, 398, 36, 36, round: false);
        Spot(c, PadButton.Right, "→", 235, 398, 36, 36, round: false);
        Spot(c, PadButton.Down, "↓", 197, 436, 36, 36, round: false);
        Touchpad(c, 140, 490, left: true);

        // right side: ABXY, stick, dial, touchpad
        Spot(c, PadButton.Y, "Y", 727, 196, 42, 42, round: true);
        Spot(c, PadButton.X, "X", 683, 238, 42, 42, round: true);
        Spot(c, PadButton.B, "B", 771, 238, 42, 42, round: true);
        Spot(c, PadButton.A, "A", 727, 280, 42, 42, round: true);
        Spot(c, PadButton.RS, "RS", 708, 345, 80, 80, round: true);
        DialSpot(c, "right", 719, 437, 58);
        Touchpad(c, 700, 490, left: false);

        // back buttons
        var back = new TextBlock { Text = "Mặt sau", FontSize = 18, Foreground = Sub };
        Canvas.SetLeft(back, 445); Canvas.SetTop(back, 700); c.Children.Add(back);
        Spot(c, PadButton.M1, "M1", 300, 735, 150, 46, round: false, dashed: true);
        Spot(c, PadButton.M2, "M2", 530, 735, 150, 46, round: false, dashed: true);
        return c;
    }

    private void Touchpad(Canvas c, double x, double y, bool left)
    {
        var pad = new Rectangle { Width = 140, Height = 120, RadiusX = 18, RadiusY = 18, Fill = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x2E)) };
        Canvas.SetLeft(pad, x); Canvas.SetTop(pad, y); c.Children.Add(pad);
        var (u, d, l, r) = left
            ? (PadButton.LTouchUp, PadButton.LTouchDown, PadButton.LTouchLeft, PadButton.LTouchRight)
            : (PadButton.RTouchUp, PadButton.RTouchDown, PadButton.RTouchLeft, PadButton.RTouchRight);
        Spot(c, u, "▲", x + 50, y + 4, 40, 30, round: false);
        Spot(c, d, "▼", x + 50, y + 86, 40, 30, round: false);
        Spot(c, l, "◀", x + 4, y + 45, 34, 30, round: false);
        Spot(c, r, "▶", x + 102, y + 45, 34, 30, round: false);
    }

    private ControlTemplate SpotTemplate(bool round, bool dashed)
    {
        var shape = new FrameworkElementFactory(round ? typeof(Ellipse) : typeof(Rectangle), "s");
        shape.SetValue(Shape.FillProperty, CardHi);
        shape.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromRgb(0x50, 0x56, 0x63)));
        shape.SetValue(Shape.StrokeThicknessProperty, 2.0);
        if (!round) { shape.SetValue(Rectangle.RadiusXProperty, 8.0); shape.SetValue(Rectangle.RadiusYProperty, 8.0); }
        if (dashed) shape.SetValue(Shape.StrokeDashArrayProperty, new DoubleCollection { 3, 2 });
        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(shape);
        grid.AppendChild(text);
        var t = new ControlTemplate(typeof(ToggleButton)) { VisualTree = grid };
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Shape.FillProperty, Accent, "s"));
        t.Triggers.Add(on);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "s"));
        focus.Setters.Add(new Setter(Shape.StrokeThicknessProperty, 4.0, "s"));
        t.Triggers.Add(focus);
        return t;
    }

    private void Spot(Canvas c, PadButton b, string text, double x, double y, double w, double h, bool round, bool dashed = false)
    {
        var spot = new ToggleButton
        {
            Template = SpotTemplate(round, dashed), Width = w, Height = h, Content = text, Foreground = Fg,
            FontSize = Math.Min(20, h * 0.5), FontWeight = FontWeights.SemiBold, FocusVisualStyle = null, Tag = b, Cursor = Cursors.Hand,
        };
        spot.Click += (_, _) => Select(b);
        Canvas.SetLeft(spot, x); Canvas.SetTop(spot, y);
        c.Children.Add(spot);
        var label = new TextBlock { FontSize = 13, Foreground = Accent, MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        // labels sit outside the body edge on the side of the control
        double lx = x < 490 ? Math.Max(8, x - 150) : x + w + 8;
        if (b is PadButton.LT or PadButton.LB or PadButton.RT or PadButton.RB or PadButton.M1 or PadButton.M2) lx = x + 4;
        double ly = b is PadButton.LT or PadButton.RT ? y - 20 : b is PadButton.M1 or PadButton.M2 ? y + h + 4 : y + h / 2 - 9;
        if (b is PadButton.LB or PadButton.RB) { lx = x < 490 ? x - 150 : x + w + 8; ly = y + 6; }
        Canvas.SetLeft(label, lx); Canvas.SetTop(label, ly);
        c.Children.Add(label);
        _spots[b] = (spot, label);
    }

    private void DialSpot(Canvas c, string side, double x, double y, double d)
    {
        var dial = new ToggleButton
        {
            Template = SpotTemplate(true, false), Width = d, Height = d, Content = "⟳", Foreground = Fg, FontSize = 22,
            FocusVisualStyle = null, Tag = "dial-" + side, Cursor = Cursors.Hand,
        };
        dial.Click += (_, _) => SelectDial(side);
        Canvas.SetLeft(dial, x); Canvas.SetTop(dial, y);
        c.Children.Add(dial);
        var label = new TextBlock { FontSize = 13, Foreground = Sub, IsHitTestVisible = false, Text = DialName(side == "left" ? _cfg.Dials.Left : _cfg.Dials.Right) };
        Canvas.SetLeft(label, side == "left" ? x - 140 : x + d + 8); Canvas.SetTop(label, y + d / 2 - 9);
        c.Children.Add(label);
        _dialLabels[side] = (dial, label);
    }

    private readonly Dictionary<string, (ToggleButton spot, TextBlock label)> _dialLabels = new();

    private static readonly (string mode, string label)[] DialModes =
    {
        ("brightness", "Độ sáng"), ("volume", "Âm lượng"), ("tdp", "TDP"), ("rgb", "Đèn RGB"), ("scroll", "Cuộn chuột"), ("media", "Media"), ("none", "Tắt"),
    };

    private static string DialName(string mode) => L(DialModes.FirstOrDefault(m => m.mode == mode).label ?? mode);

    private void UpdateSpotLabel(PadButton b)
    {
        if (!_maps.TryGetValue(b, out var m)) return;
        bool isDefault = m.Raw.SequenceEqual(ButtonMapping.Default(b).Raw);
        _spots[b].label.Text = isDefault ? "" : "→ " + (m.IsEmpty ? L("(không làm gì)") : Pretty(m));
    }

    private static string Pretty(ButtonMapping m) => string.Join(" + ", m.Tokens.Select(t => t.StartsWith("key:") ? t[4..].ToUpperInvariant() : t.ToUpperInvariant()));

    // ───────────────────────── picker ─────────────────────────

    private static readonly (string group, (string token, string label)[] items)[] Groups =
    {
        ("Tay cầm", new[] { ("a","A"),("b","B"),("x","X"),("y","Y"),("lb","LB"),("rb","RB"),("lt","LT"),("rt","RT"),("up","↑"),("down","↓"),("left","←"),("right","→"),("ls","LS"),("rs","RS") }),
        ("Chuột", new[] { ("lmb","Chuột trái"),("rmb","Chuột phải"),("mmb","Chuột giữa"),("mb4","Chuột 4"),("mb5","Chuột 5"),("wheelup","Cuộn lên"),("wheeldown","Cuộn xuống") }),
        ("Phím bổ trợ", new[] { ("ctrl","Ctrl"),("shift","Shift"),("alt","Alt"),("win","Win") }),
        ("Phím", "esc enter space tab backspace uparrow downarrow leftarrow rightarrow q w e r t y u i o p a s d f g h j k l z x c v b n m 1 2 3 4 5 6 7 8 9 0 f1 f2 f3 f4 f5 f6 f7 f8 f9 f10 f11 f12"
            .Split(' ').Select(k => ("key:" + k, k switch { "uparrow" => "↑", "downarrow" => "↓", "leftarrow" => "←", "rightarrow" => "→", _ => k.Length == 1 ? k.ToUpperInvariant() : char.ToUpperInvariant(k[0]) + k[1..] })).ToArray()),
    };

    private FrameworkElement BuildPicker()
    {
        var p = new StackPanel { Margin = new Thickness(10, 40, 40, 30) };
        _title.Foreground = Fg; _current.Foreground = Sub; _status.Foreground = Sub;
        p.Children.Add(_title);
        p.Children.Add(_current);
        foreach (var (group, items) in Groups)
        {
            _targetPanel.Children.Add(new TextBlock { Text = group, FontSize = 16, Foreground = Sub, Width = 560, Margin = new Thickness(2, 10, 0, 4) });
            foreach (var (token, label) in items)
            {
                var t = Chip(label, token);
                _targets.Add(t);
                _targetPanel.Children.Add(t);
            }
        }
        var scroll = new ScrollViewer
        {
            Content = _targetPanel, Height = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.VerticalOnly, Focusable = false,
        };
        p.Children.Add(scroll);
        foreach (var (mode, label) in DialModes)
        {
            var r = Chip(label, mode, radio: true);
            r.Click += (_, _) => ApplyDial(mode);
            _dialPanel.Children.Add(r);
        }
        p.Children.Add(_dialPanel);
        _actions.Children.Add(Action("Áp dụng", async () => await Apply()));
        _actions.Children.Add(Action("Mặc định", async () => await ResetOne()));
        _actions.Children.Add(Action("Lưu vào tay cầm", async () => { await _hw.SavePadAsync(); _status.Text = L("Đã lưu cài đặt vào tay cầm."); }));
        _actions.Children.Add(Action("Khôi phục tất cả", async () => await RestoreAll()));
        _actions.Children.Add(Action("Đóng", () => { Close(); return Task.CompletedTask; }));
        p.Children.Add(_actions);
        p.Children.Add(_status);
        return p;
    }

    private ToggleButton Chip(string label, string tag, bool radio = false)
    {
        ToggleButton t = radio ? new RadioButton { GroupName = "dialmode" } : new ToggleButton();
        t.Style = (Style)Application.Current.FindResource(radio ? "Seg" : "Tile");
        t.Content = L(label); t.Tag = tag; t.MinHeight = 46; t.MinWidth = 66; t.FontSize = 17;
        t.Padding = new Thickness(10, 2, 10, 2); t.Margin = new Thickness(3); t.Background = CardHi;
        return t;
    }

    private Button Action(string text, Func<Task> run)
    {
        var b = new Button { Style = (Style)Application.Current.FindResource("Chip"), Content = L(text), FontSize = 17, MinHeight = 48, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 10, 0) };
        b.Click += async (_, _) =>
        {
            try { await run(); }
            catch (Exception e) { _status.Text = e.Message; }
        };
        return b;
    }

    private void Select(PadButton b)
    {
        _selected = b; _selectedDial = null;
        foreach (var (pb, (spot, _)) in _spots) spot.IsChecked = pb == b;
        foreach (var (_, (spot, _)) in _dialLabels) spot.IsChecked = false;
        _targetPanel.Parent.SetValue(UIElement.VisibilityProperty, Visibility.Visible);
        _dialPanel.Visibility = Visibility.Collapsed;
        _actions.Children[0].Visibility = _actions.Children[1].Visibility = Visibility.Visible;
        _title.Text = L("Nút {0}", Name(b));
        var m = _maps.TryGetValue(b, out var mm) ? mm : null;
        _current.Text = m == null ? "" : L("Hiện tại: {0}", m.IsEmpty ? L("(không làm gì)") : Pretty(m)) + (m.HasUnknownParts ? L(" · có phần chưa giải mã, Áp dụng sẽ thay thế") : "");
        var tokens = m?.Tokens.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
        foreach (var t in _targets) t.IsChecked = tokens.Contains((string)t.Tag);
    }

    private void SelectDial(string side)
    {
        _selected = null; _selectedDial = side;
        foreach (var (_, (spot, _)) in _spots) spot.IsChecked = false;
        foreach (var (s, (spot, _)) in _dialLabels) spot.IsChecked = s == side;
        _targetPanel.Parent.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        _dialPanel.Visibility = Visibility.Visible;
        _actions.Children[0].Visibility = _actions.Children[1].Visibility = Visibility.Collapsed;
        _title.Text = side == "left" ? L("Núm xoay trái") : L("Núm xoay phải");
        _current.Text = L("Xoay lên = tăng, xoay xuống = giảm. Chọn chức năng:");
        var mode = side == "left" ? _cfg.Dials.Left : _cfg.Dials.Right;
        foreach (ToggleButton r in _dialPanel.Children) r.IsChecked = (string)r.Tag == mode;
    }

    private void ApplyDial(string mode)
    {
        if (_selectedDial == null) return;
        if (_selectedDial == "left") _cfg.Dials.Left = mode; else _cfg.Dials.Right = mode;
        _cfg.Save();
        _dialLabels[_selectedDial].label.Text = DialName(mode);
        _status.Text = L("Đã đổi chức năng núm xoay.");
    }

    private static string Name(PadButton b) => b switch
    {
        PadButton.M1 => "M1", PadButton.M2 => "M2", PadButton.Up => "D-pad ↑", PadButton.Down => "D-pad ↓",
        PadButton.Left => "D-pad ←", PadButton.Right => "D-pad →",
        PadButton.LTouchUp => "Touchpad trái ▲", PadButton.LTouchDown => "Touchpad trái ▼",
        PadButton.LTouchLeft => "Touchpad trái ◀", PadButton.LTouchRight => "Touchpad trái ▶",
        PadButton.RTouchUp => "Touchpad phải ▲", PadButton.RTouchDown => "Touchpad phải ▼",
        PadButton.RTouchLeft => "Touchpad phải ◀", PadButton.RTouchRight => "Touchpad phải ▶",
        _ => b.ToString(),
    };

    private async Task Apply()
    {
        if (_selected is not PadButton b) return;
        var tokens = _targets.Where(t => t.IsChecked == true).Select(t => (string)t.Tag).ToList();
        var map = tokens.Count == 0 ? new ButtonMapping() : ButtonMapping.Parse(tokens);
        await _hw.SetButtonMapAsync(b, map);
        _maps[b] = await _hw.GetButtonMapAsync(b);
        UpdateSpotLabel(b);
        Select(b);
        _status.Text = L("Đã đổi nút (chưa lưu vào tay cầm).");
    }

    private async Task ResetOne()
    {
        if (_selected is not PadButton b) return;
        await _hw.ResetButtonMapAsync(b);
        _maps[b] = await _hw.GetButtonMapAsync(b);
        UpdateSpotLabel(b);
        Select(b);
    }

    private async Task RestoreAll()
    {
        var lines = await _hw.RestoreMapsAsync();
        await LoadAsync();
        _status.Text = lines.Count == 0 ? L("Không có gì để khôi phục.") : L("Đã khôi phục {0} nút.", lines.Count);
    }

    // ───────────────────────── keyboard / gamepad ─────────────────────────

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Up: Move(FocusNavigationDirection.Up); e.Handled = true; break;
            case Key.Down: Move(FocusNavigationDirection.Down); e.Handled = true; break;
            case Key.Left: Move(FocusNavigationDirection.Left); e.Handled = true; break;
            case Key.Right: Move(FocusNavigationDirection.Right); e.Handled = true; break;
            case Key.Enter or Key.Space: Press(); e.Handled = true; break;
        }
    }

    private void Move(FocusNavigationDirection d)
    {
        if (Keyboard.FocusedElement is FrameworkElement el && _root.IsAncestorOf(el))
        {
            el.MoveFocus(new TraversalRequest(d));
            (Keyboard.FocusedElement as FrameworkElement)?.BringIntoView();
        }
        else Keyboard.Focus(_spots[PadButton.M1].spot);
    }

    private void Press()
    {
        switch (Keyboard.FocusedElement)
        {
            case RadioButton r: r.IsChecked = true; r.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); break;
            case ToggleButton t when t.Tag is PadButton b: Select(b); break;
            case ToggleButton t when t.Tag is string s && s.StartsWith("dial-"): SelectDial(s[5..]); break;
            case ToggleButton t: t.IsChecked = t.IsChecked != true; break;
            case Button btn when new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke) is IInvokeProvider p: p.Invoke(); break;
        }
    }

    private void PollGamepad()
    {
        if (XInput.GetFirst() is not { } st) return;
        var g = st.Gamepad;
        ushort pressed = (ushort)(g.Buttons & ~_padPrev);
        _padPrev = g.Buttons;
        if ((pressed & XInput.A) != 0) Press();
        if ((pressed & XInput.B) != 0) { Close(); return; }
        const short T = 20000;
        int dir =
            (g.Buttons & XInput.DPAD_UP) != 0 || g.ThumbLY > T ? 0 :
            (g.Buttons & XInput.DPAD_DOWN) != 0 || g.ThumbLY < -T ? 1 :
            (g.Buttons & XInput.DPAD_LEFT) != 0 || g.ThumbLX < -T ? 2 :
            (g.Buttons & XInput.DPAD_RIGHT) != 0 || g.ThumbLX > T ? 3 : -1;
        var now = DateTime.UtcNow;
        if (dir != _heldDir) { _heldDir = dir; if (dir >= 0) { MoveDir(dir); _heldNext = now.AddMilliseconds(380); } }
        else if (dir >= 0 && now >= _heldNext) { MoveDir(dir); _heldNext = now.AddMilliseconds(110); }
    }

    private void MoveDir(int dir) => Move(dir switch
    {
        0 => FocusNavigationDirection.Up, 1 => FocusNavigationDirection.Down, 2 => FocusNavigationDirection.Left, _ => FocusNavigationDirection.Right,
    });
}
