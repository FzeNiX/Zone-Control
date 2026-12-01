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
    private readonly Dictionary<PadButton, Ellipse> _dots = new();
    private readonly Dictionary<string, (ToggleButton spot, TextBlock label)> _dialLabels = new();

    private static readonly SolidColorBrush Line = new(Color.FromRgb(0xE4, 0xE8, 0xF2));
    private static readonly SolidColorBrush LineDim = new(Color.FromArgb(0x90, 0xE4, 0xE8, 0xF2));
    private static readonly SolidColorBrush Faint = new(Color.FromArgb(0x55, 0xE4, 0xE8, 0xF2));
    private const double Stroke = 1.6; // in drawing units (scaled ×1.49 on the canvas)

    /// <summary>
    /// Line-art of the ZONE, traced from ZOTAC's own controller illustration (coordinates are those of a 640×291
    /// reference drawing; the whole art canvas is scaled to the editor). D-pad top-left, left stick with its dial ring,
    /// left touchpad, ZOTAC button; ABXY top-right, right stick and ring, right touchpad, "…"/home buttons; View/Menu
    /// beside the screen. Hotspots are transparent shapes over the art and light up on hover, focus and selection.
    /// </summary>
    private Canvas BuildDevice()
    {
        var c = new Canvas { Width = 980, Height = 900 };
        var hint = new TextBlock { Text = "Chọn nút cần đổi trên máy", FontSize = 22, Foreground = Sub };
        Canvas.SetLeft(hint, 40); Canvas.SetTop(hint, 24); c.Children.Add(hint);

        var art = new Canvas { Width = 640, Height = 300 };
        var tg = new TransformGroup();
        tg.Children.Add(new TranslateTransform(-18, -17));
        tg.Children.Add(new ScaleTransform(1.49, 1.49));
        tg.Children.Add(new TranslateTransform(40, 150));
        art.RenderTransform = tg;
        c.Children.Add(art);

        // body: outer outline and an inner line along the top/shoulders
        art.Children.Add(P("M 40,40 Q 45,22 70,20 L 125,17 Q 133,17 136,22 L 504,22 Q 507,17 515,17 L 570,20 Q 595,22 600,40 " +
                           "L 612,95 Q 625,160 622,215 Q 618,262 600,270 Q 585,276 560,268 L 530,256 Q 515,250 505,250 L 135,250 " +
                           "Q 125,250 110,256 L 80,268 Q 55,276 40,270 Q 22,262 18,215 Q 15,160 28,95 Z"));
        art.Children.Add(P("M 34,96 Q 40,48 48,40 Q 56,28 74,27 L 124,24", dim: true));
        art.Children.Add(P("M 606,96 Q 600,48 592,40 Q 584,28 566,27 L 516,24", dim: true));
        art.Children.Add(P("M 28,110 Q 22,170 26,215 Q 30,255 50,262", dim: true));
        art.Children.Add(P("M 612,110 Q 618,170 614,215 Q 610,255 590,262", dim: true));
        // screen
        art.Children.Add(R(133, 32, 373, 215, 7));
        // View / Menu buttons and the small LEDs/buttons above them
        art.Children.Add(P("M 118,56 L 126,54 L 126,80 L 118,82 Z"));
        art.Children.Add(P("M 514,54 L 522,56 L 522,82 L 514,80 Z"));
        art.Children.Add(E(122, 44, 2));
        art.Children.Add(E(517, 44, 5)); art.Children.Add(E(517, 44, 2));
        // ZOTAC button and the two bottom-right buttons (slanted)
        art.Children.Add(P("M 92,221 L 126,221 L 126,229 L 98,229 Z"));
        art.Children.Add(P("M 513,221 L 534,221 L 530,229 L 513,229 Z"));
        art.Children.Add(P("M 538,221 L 560,221 L 560,229 L 534,229 Z"));

        // D-pad: rounded square with four arrows
        art.Children.Add(P("M 44,57 Q 62,50 80,57 Q 87,75 80,93 Q 62,100 44,93 Q 37,75 44,57 Z"));
        art.Children.Add(P("M 55,70 L 55,62 L 69,62 L 69,70 L 77,70 L 77,80 L 69,80 L 69,88 L 55,88 L 55,80 L 47,80 L 47,70 Z", dim: true));

        // sticks with their dial rings
        foreach (var (cx, cy) in new[] { (97.0, 128.0), (537.0, 128.0) })
        {
            art.Children.Add(E(cx, cy, 26, dashed: true));
            art.Children.Add(E(cx, cy, 21));
            art.Children.Add(E(cx, cy, 14));
            art.Children.Add(E(cx, cy, 9, dim: true));
        }
        // touchpads
        art.Children.Add(R(67, 162, 60, 48, 4));
        art.Children.Add(R(512, 162, 60, 48, 4));
        // face buttons
        foreach (var (cx, cy, l) in new[] { (575.0, 52.0, "Y"), (553.0, 74.0, "X"), (596.0, 74.0, "B"), (575.0, 96.0, "A") })
        {
            art.Children.Add(E(cx, cy, 9));
            var t = new TextBlock { Text = l, FontSize = 9, Foreground = LineDim, IsHitTestVisible = false };
            Canvas.SetLeft(t, cx - 3); Canvas.SetTop(t, cy - 6.5); art.Children.Add(t);
        }

        // ── hotspots (drawing coordinates) ──
        Spot(art, PadButton.LT, "LT", 40, -31, 78, 20, round: false, outline: true);
        Spot(art, PadButton.LB, "LB", 46, -8, 66, 19, round: false, outline: true);
        Spot(art, PadButton.RT, "RT", 522, -31, 78, 20, round: false, outline: true);
        Spot(art, PadButton.RB, "RB", 528, -8, 66, 19, round: false, outline: true);

        Spot(art, PadButton.Up, "", 55, 52, 14, 17, round: false);
        Spot(art, PadButton.Down, "", 55, 81, 14, 17, round: false);
        Spot(art, PadButton.Left, "", 39, 68, 17, 14, round: false);
        Spot(art, PadButton.Right, "", 68, 68, 17, 14, round: false);

        DialSpot(art, "left", 97, 128, 27);
        Spot(art, PadButton.LS, "", 97 - 15, 128 - 15, 30, 30, round: true);
        DialSpot(art, "right", 537, 128, 27);
        Spot(art, PadButton.RS, "", 537 - 15, 128 - 15, 30, 30, round: true);

        Spot(art, PadButton.Y, "", 565, 42, 20, 20, round: true);
        Spot(art, PadButton.X, "", 543, 64, 20, 20, round: true);
        Spot(art, PadButton.B, "", 586, 64, 20, 20, round: true);
        Spot(art, PadButton.A, "", 565, 86, 20, 20, round: true);

        Touchpad(art, 67, 162, left: true);
        Touchpad(art, 512, 162, left: false);

        // back buttons (not visible from the front)
        var back = new TextBlock { Text = "Mặt sau", FontSize = 18, Foreground = Sub };
        c.Children.Add(Deco(back, 455, 578));
        Spot(c, PadButton.M1, "M1", 300, 610, 150, 46, round: false, outline: true, dashed: true);
        Spot(c, PadButton.M2, "M2", 530, 610, 150, 46, round: false, outline: true, dashed: true);

        _summary.Foreground = Sub;
        c.Children.Add(Deco(_summary, 40, 690));
        return c;
    }

    private static Path P(string data, bool dim = false) => new()
    {
        Data = Geometry.Parse(data), Stroke = dim ? LineDim : Line, StrokeThickness = Stroke,
        StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
    };

    private static Rectangle R(double x, double y, double w, double h, double r)
    {
        var rect = new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Stroke = Line, StrokeThickness = Stroke, IsHitTestVisible = false };
        Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y);
        return rect;
    }

    private static Ellipse E(double cx, double cy, double r, bool dim = false, bool dashed = false)
    {
        var e = new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = dim ? LineDim : Line, StrokeThickness = Stroke, IsHitTestVisible = false };
        if (dashed) { e.StrokeDashArray = new DoubleCollection { 1.2, 2.2 }; e.StrokeThickness = 2.2; }
        Canvas.SetLeft(e, cx - r); Canvas.SetTop(e, cy - r);
        return e;
    }

    private static UIElement Deco(FrameworkElement e, double x, double y)
    {
        e.IsHitTestVisible = false;
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        return e;
    }

    private void Touchpad(Canvas c, double x, double y, bool left)
    {
        var (u, d, l, r) = left
            ? (PadButton.LTouchUp, PadButton.LTouchDown, PadButton.LTouchLeft, PadButton.LTouchRight)
            : (PadButton.RTouchUp, PadButton.RTouchDown, PadButton.RTouchLeft, PadButton.RTouchRight);
        Spot(c, u, "", x + 18, y + 1, 24, 15, round: false);
        Spot(c, d, "", x + 18, y + 32, 24, 15, round: false);
        Spot(c, l, "", x + 1, y + 13, 17, 22, round: false);
        Spot(c, r, "", x + 42, y + 13, 17, 22, round: false);
    }

    /// <summary>
    /// Transparent hotspot over the art: outlined in the accent colour on hover/focus, filled when selected.
    /// <paramref name="outline"/> draws a visible outline at rest (shoulders and back buttons, which the front view lacks).
    /// </summary>
    private ControlTemplate SpotTemplate(bool round, bool dashed, bool outline = false)
    {
        var shape = new FrameworkElementFactory(round ? typeof(Ellipse) : typeof(Rectangle), "s");
        shape.SetValue(Shape.FillProperty, new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))); // hit-testable
        shape.SetValue(Shape.StrokeProperty, outline ? (Brush)Line : Brushes.Transparent);
        shape.SetValue(Shape.StrokeThicknessProperty, outline ? Stroke : 1.2);
        if (!round) { shape.SetValue(Rectangle.RadiusXProperty, 3.0); shape.SetValue(Rectangle.RadiusYProperty, 3.0); }
        if (dashed) shape.SetValue(Shape.StrokeDashArrayProperty, new DoubleCollection { 3, 2 });
        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.AppendChild(shape);
        grid.AppendChild(text);
        var t = new ControlTemplate(typeof(ToggleButton)) { VisualTree = grid };
        var accentFill = new SolidColorBrush(Color.FromArgb(0x70, 0x3A, 0x9B, 0xFF));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Shape.StrokeProperty, Accent, "s"));
        t.Triggers.Add(hover);
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Shape.FillProperty, accentFill, "s"));
        on.Setters.Add(new Setter(Shape.StrokeProperty, Accent, "s"));
        t.Triggers.Add(on);
        var focus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Shape.StrokeProperty, Brushes.White, "s"));
        focus.Setters.Add(new Setter(Shape.StrokeThicknessProperty, 2.0, "s"));
        t.Triggers.Add(focus);
        return t;
    }

    private void Spot(Canvas c, PadButton b, string text, double x, double y, double w, double h, bool round, bool outline = false, bool dashed = false)
    {
        bool small = c.Width < 700; // the art canvas (drawing units, scaled up)
        var spot = new ToggleButton
        {
            Template = SpotTemplate(round, dashed, outline), Width = w, Height = h, Content = text,
            Foreground = outline ? Line : Faint, FontSize = small ? 8 : 18, FontWeight = FontWeights.SemiBold,
            FocusVisualStyle = null, Tag = b, Cursor = Cursors.Hand, ToolTip = Name(b),
        };
        spot.Click += (_, _) => Select(b);
        Canvas.SetLeft(spot, x); Canvas.SetTop(spot, y);
        c.Children.Add(spot);
        double d = small ? 6 : 12;
        var dot = new Ellipse { Width = d, Height = d, Fill = Accent, Stroke = Brushes.White, StrokeThickness = small ? 0.8 : 1.5, Visibility = Visibility.Collapsed };
        c.Children.Add(Deco(dot, x + w - d * 0.6, y - d * 0.4));
        _spots[b] = (spot, new TextBlock());
        _dots[b] = dot;
    }

    /// <summary>The dial is the ring around a stick; its hotspot sits behind the stick's own hotspot.</summary>
    private void DialSpot(Canvas c, string side, double cx, double cy, double r)
    {
        var ring = new ToggleButton
        {
            Template = SpotTemplate(true, false), Width = 2 * r, Height = 2 * r, Content = "",
            FocusVisualStyle = null, Tag = "dial-" + side, Cursor = Cursors.Hand,
            ToolTip = side == "left" ? L("Núm xoay trái") : L("Núm xoay phải"),
        };
        ring.Click += (_, _) => SelectDial(side);
        Canvas.SetLeft(ring, cx - r); Canvas.SetTop(ring, cy - r);
        c.Children.Add(ring);
        _dialLabels[side] = (ring, new TextBlock());
    }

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
