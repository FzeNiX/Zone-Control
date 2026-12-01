using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ZonePanel.Native;

namespace ZonePanel;

/// <summary>
/// Click-through, never-activated, topmost text window. Used as the OSD (top centre, hides itself after a moment)
/// and as the stats overlay (top left, stays). Does not take focus from the game. Works over borderless-windowed
/// games; exclusive-fullscreen games draw above it.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;

    private readonly bool _osd;
    private readonly TextBlock _text;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    public OverlayWindow(bool osd)
    {
        _osd = osd;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        _text = new TextBlock
        {
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = osd ? 20 : 13,
            FontWeight = osd ? FontWeights.SemiBold : FontWeights.Normal,
        };
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(osd ? (byte)0xE0 : (byte)0xA8, 0x15, 0x17, 0x1C)),
            CornerRadius = new CornerRadius(osd ? 10 : 6),
            Padding = osd ? new Thickness(18, 8, 18, 8) : new Thickness(8, 3, 8, 3),
            Child = _text,
        };
        _hide.Tick += (_, _) => { _hide.Stop(); Hide(); };
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = Win32.GetWindowLongPtr(h, Win32.GWL_EXSTYLE).ToInt64();
            Win32.SetWindowLongPtr(h, Win32.GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };
    }

    private void Place()
    {
        var wa = SystemParameters.WorkArea;
        Left = _osd ? wa.Left + (wa.Width - ActualWidth) / 2 : wa.Left + 10;
        Top = wa.Top + (_osd ? 36 : 6);
    }

    /// <summary>Shows <paramref name="text"/>; the OSD variant hides again after 1.5 s.</summary>
    public void ShowText(string text)
    {
        _text.Text = text;
        if (!IsVisible) Show();
        Place();
        if (_osd) { _hide.Stop(); _hide.Start(); }
    }
}
