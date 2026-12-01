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
            RefreshSummary();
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

    private readonly TextBlock _summary = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Width = 900, LineHeight = 24 };

    /// <summary>
    /// Front view traced from a product photo of the ZONE: D-pad top-left with the left stick below-inside and the left
    /// touchpad under it; ABXY top-right, right stick, right touchpad; the dials are the rings around the sticks;
    /// small View/Menu/ZOTAC buttons are drawn but cannot be remapped by the firmware. M1/M2 sit on the back.
    /// </summary>
    private Canvas BuildDevice()
    {
        var c = new Canvas { Width = 980, Height = 900 };
        var hint = new TextBlock { Text = "Chọn nút cần đổi trên máy", FontSize = 22, Foreground = Sub };
        Canvas.SetLeft(hint, 40); Canvas.SetTop(hint, 24); c.Children.Add(hint);

        var bodyFill = new SolidColorBrush(Color.FromRgb(0x2B, 0x2E, 0x35));
        var edge = new SolidColorBrush(Color.FromRgb(0x44, 0x48, 0x52));
        c.Children.Add(new Path
        {
            Fill = bodyFill, Stroke = edge, StrokeThickness = 3,
            Data = Geometry.Parse("M 95,150 L 885,150 Q 935,150 942,200 L 958,560 Q 962,642 892,646 L 815,646 Q 768,646 748,604 L 732,566 L 248,566 L 232,604 Q 212,646 165,646 L 88,646 Q 18,642 22,560 L 38,200 Q 45,150 95,150 Z"),
        });
        // shoulder hints on the top edge
        c.Children.Add(Deco(new Rectangle { Width = 150, Height = 10, RadiusX = 5, RadiusY = 5, Fill = edge }, 60, 145));
        c.Children.Add(Deco(new Rectangle { Width = 150, Height = 10, RadiusX = 5, RadiusY = 5, Fill = edge }, 770, 145));
        // screen
        c.Children.Add(Deco(new Rectangle { Width = 560, Height = 316, RadiusX = 10, RadiusY = 10, Fill = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x25)) }, 210, 168));
        c.Children.Add(Deco(new Rectangle { Width = 528, Height = 290, Fill = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x0E)) }, 226, 181));
        var brand = new TextBlock { Text = "ZONE", FontSize = 40, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x33, 0x3D)) };
        c.Children.Add(Deco(brand, 445, 300));
        // small non-remappable buttons (View/Menu near the screen, ZOTAC and "…"/home at the bottom)
        foreach (var (x, y, w, h) in new[] { (186.0, 205.0, 14.0, 34.0), (780.0, 205.0, 14.0, 34.0), (150.0, 504.0, 40.0, 20.0), (768.0, 514.0, 40.0, 20.0), (816.0, 514.0, 26.0, 20.0) })
            c.Children.Add(Deco(new Rectangle { Width = w, Height = h, RadiusX = 6, RadiusY = 6, Fill = new SolidColorBrush(Color.FromRgb(0x22, 0x25, 0x2C)), Stroke = edge, StrokeThickness = 1.5 }, x, y));

        // shoulders, drawn above the top edge
        Spot(c, PadButton.LT, "LT", 70, 70, 140, 34, round: false);
        Spot(c, PadButton.LB, "LB", 80, 108, 120, 30, round: false);
        Spot(c, PadButton.RT, "RT", 770, 70, 140, 34, round: false);
        Spot(c, PadButton.RB, "RB", 780, 108, 120, 30, round: false);

        // left: D-pad (top-left), stick with its dial ring, touchpad
        Spot(c, PadButton.Up, "▲", 75, 166, 36, 38, round: false);
        Spot(c, PadButton.Left, "◀", 37, 204, 38, 36, round: false);
        Spot(c, PadButton.Right, "▶", 111, 204, 38, 36, round: false);
        Spot(c, PadButton.Down, "▼", 75, 240, 36, 38, round: false);
        DialSpot(c, "left", 100, 276, 104);
        Spot(c, PadButton.LS, "LS", 123, 299, 58, 58, round: true);
        Touchpad(c, 74, 388, left: true);

        // right: ABXY (top-right), stick with its dial ring, touchpad
        Spot(c, PadButton.Y, "Y", 846, 170, 40, 40, round: true);
        Spot(c, PadButton.X, "X", 806, 208, 40, 40, round: true);
        Spot(c, PadButton.B, "B", 886, 208, 40, 40, round: true);
        Spot(c, PadButton.A, "A", 846, 246, 40, 40, round: true);
        DialSpot(c, "right", 756, 286, 104);
        Spot(c, PadButton.RS, "RS", 779, 309, 58, 58, round: true);
        Touchpad(c, 766, 398, left: false);

        // back buttons
        var back = new TextBlock { Text = "Mặt sau", FontSize = 18, Foreground = Sub };
        c.Children.Add(Deco(back, 455, 668));
        Spot(c, PadButton.M1, "M1", 300, 700, 150, 46, round: false, dashed: true);
        Spot(c, PadButton.M2, "M2", 530, 700, 150, 46, round: false, dashed: true);

        _summary.Foreground = Sub;
        c.Children.Add(Deco(_summary, 40, 768));
        return c;
    }

    private static UIElement Deco(FrameworkElement e, double x, double y)
    {
        e.IsHitTestVisible = false;
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        return e;
    }

    private void Touchpad(Canvas c, double x, double y, bool left)
    {
        c.Children.Add(Deco(new Rectangle { Width = 142, Height = 104, RadiusX = 14, RadiusY = 14, Fill = new SolidColorBrush(Color.FromRgb(0x24, 0x27, 0x2E)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x3A, 0x3E, 0x48)), StrokeThickness = 2 }, x, y));
        var (u, d, l, r) = left
            ? (PadButton.LTouchUp, PadButton.LTouchDown, PadButton.LTouchLeft, PadButton.LTouchRight)
            : (PadButton.RTouchUp, PadButton.RTouchDown, PadButton.RTouchLeft, PadButton.RTouchRight);
        Spot(c, u, "▲", x + 51, y + 4, 40, 28, round: false);
        Spot(c, d, "▼", x + 51, y + 72, 40, 28, round: false);
        Spot(c, l, "◀", x + 4, y + 38, 32, 28, round: false);
        Spot(c, r, "▶", x + 106, y + 38, 32, 28, round: false);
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
            FontSize = Math.Min(18, h * 0.48), FontWeight = FontWeights.SemiBold, FocusVisualStyle = null, Tag = b, Cursor = Cursors.Hand,
            ToolTip = Name(b),
        };
        spot.Click += (_, _) => Select(b);
        Canvas.SetLeft(spot, x); Canvas.SetTop(spot, y);
        c.Children.Add(spot);
        // "changed" marker: small accent dot on the control's top-right corner
        var dot = new Ellipse { Width = 12, Height = 12, Fill = Accent, Stroke = Brushes.White, StrokeThickness = 1.5, Visibility = Visibility.Collapsed };
        c.Children.Add(Deco(dot, x + w - 8, y - 4));
        _spots[b] = (spot, new TextBlock());
        _dots[b] = dot;
    }

    private readonly Dictionary<PadButton, Ellipse> _dots = new();

    /// <summary>The dial is the ring around a stick; the ring is a hotspot behind the stick's own hotspot.</summary>
    private void DialSpot(Canvas c, string side, double x, double y, double d)
    {
        var ring = new ToggleButton
        {
            Template = SpotTemplate(true, false), Width = d, Height = d, Content = "", Foreground = Fg,
            FocusVisualStyle = null, Tag = "dial-" + side, Cursor = Cursors.Hand,
            ToolTip = side == "left" ? L("Núm xoay trái") : L("Núm xoay phải"),
        };
        ring.Click += (_, _) => SelectDial(side);
        Canvas.SetLeft(ring, x); Canvas.SetTop(ring, y);
        c.Children.Add(ring);
        // ticks around the ring so it reads as a dial
        for (int i = 0; i < 12; i++)
        {
            double a = i * Math.PI / 6, rOut = d / 2 - 3, rIn = d / 2 - 9, cx = x + d / 2, cy = y + d / 2;
            c.Children.Add(Deco(new Line
            {
                X1 = cx + rIn * Math.Cos(a), Y1 = cy + rIn * Math.Sin(a), X2 = cx + rOut * Math.Cos(a), Y2 = cy + rOut * Math.Sin(a),
                Stroke = new SolidColorBrush(Color.FromRgb(0x5A, 0x60, 0x6D)), StrokeThickness = 2,
            }, 0, 0));
        }
        _dialLabels[side] = (ring, new TextBlock());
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
        _dots[b].Visibility = m.Raw.SequenceEqual(ButtonMapping.Default(b).Raw) ? Visibility.Collapsed : Visibility.Visible;
        RefreshSummary();
    }

    /// <summary>Text under the drawing: every non-default mapping plus the dial functions.</summary>
    private void RefreshSummary()
    {
        var parts = _maps
            .Where(kv => !kv.Value.Raw.SequenceEqual(ButtonMapping.Default(kv.Key).Raw))
            .Select(kv => $"{Name(kv.Key)} → {(kv.Value.IsEmpty ? L("(không làm gì)") : Pretty(kv.Value))}")
            .ToList();
        var dials = $"{L("Núm xoay trái")}: {DialName(_cfg.Dials.Left)} · {L("Núm xoay phải")}: {DialName(_cfg.Dials.Right)}";
        _summary.Text = (parts.Count == 0 ? L("Mọi nút đang như mặc định.") : L("Đã đổi: ") + string.Join("   ·   ", parts)) + "\n" + dials;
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
        RefreshSummary();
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
