using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ZonePanel.Native;

namespace ZonePanel;

/// <summary>
/// Click-through, never-activated, topmost text window. Used as the OSD (top centre, hides itself after a moment)
/// and as the stats overlay (top left, stays). Built on an HwndSource created with WS_EX_TOPMOST from the start so it
/// lands in the UIAccess z-band when the panel runs with the UIAccess flag (see MainWindow.CreateHost) and shows
/// above the Xbox full-screen experience. Exclusive-fullscreen games still draw above it.
/// </summary>
internal sealed class OverlayWindow
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOSIZE = 0x1;

    private readonly bool _osd;
    private readonly TextBlock _text;
    private readonly Border _root;
    private readonly HwndSource _host;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    public OverlayWindow(bool osd)
    {
        _osd = osd;
        _text = new TextBlock
        {
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = osd ? 20 : 13,
            FontWeight = osd ? FontWeights.SemiBold : FontWeights.Normal,
        };
        _root = new Border
        {
            Background = OverlayBg(osd),
            CornerRadius = new CornerRadius(osd ? 10 : 6),
            Padding = osd ? new Thickness(18, 8, 18, 8) : new Thickness(8, 3, 8, 3),
            Child = _text,
            IsHitTestVisible = false,
        };
        Theme.Changed += () => _root.Background = OverlayBg(osd);
        _host = new HwndSource(new HwndSourceParameters("ZonePanelOverlay")
        {
            WindowStyle = WS_POPUP,
            ExtendedWindowStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED,
            UsesPerPixelOpacity = true,
            Width = 10, Height = 10,
        })
        {
            RootVisual = _root,
            SizeToContent = SizeToContent.WidthAndHeight,
        };
        _host.SizeToContentChanged += (_, _) => Place();
        _root.SizeChanged += (_, _) => Place();
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
        Win32.GetWindowBand(_host.Handle, out var band);
        PanelLog.Write($"{(osd ? "OSD" : "overlay")} window band={band}");
    }

    public bool IsVisible => Win32.IsWindowVisible(_host.Handle);

    private void Place()
    {
        var work = Win32.PrimaryWorkArea();
        var toDevice = _host.CompositionTarget.TransformToDevice;
        int w = (int)Math.Ceiling(_root.ActualWidth * toDevice.M11);
        int top = (int)Math.Round((_osd ? 36 : 6) * toDevice.M22);
        int x = _osd ? work.Left + (work.Right - work.Left - w) / 2 : work.Left + (int)(10 * toDevice.M11);
        Win32.SetWindowPos(_host.Handle, Win32.HWND_TOPMOST, x, work.Top + top, 0, 0, SWP_NOACTIVATE | SWP_NOSIZE | (IsVisible ? SWP_SHOWWINDOW : 0));
    }

    /// <summary>Shows <paramref name="text"/>; the OSD variant hides again after 1.5 s.</summary>
    public void ShowText(string text)
    {
        _text.Text = text;
        _root.UpdateLayout();
        Place();
        if (!IsVisible) Win32.ShowWindow(_host.Handle, 4 /*SW_SHOWNOACTIVATE*/);
        Place();
        if (_osd) { _hide.Stop(); _hide.Start(); }
    }

    public void Hide() => Win32.ShowWindow(_host.Handle, 0 /*SW_HIDE*/);

    public void Close()
    {
        _hide.Stop();
        _host.Dispose();
    }

    private static Brush OverlayBg(bool osd)
    {
        var c = Theme.ColorOf("Bg");
        return new SolidColorBrush(Color.FromArgb(osd ? (byte)0xE0 : (byte)0xA8, c.R, c.G, c.B));
    }
}
