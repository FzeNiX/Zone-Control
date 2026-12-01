using System.Windows;
using System.Windows.Media;

namespace ZonePanel;

/// <summary>
/// Colour palettes. The XAML refers to these keys with DynamicResource, so <see cref="Apply"/> restyles open windows
/// immediately. "oled" is true black everywhere (pixels off on the ZONE's OLED); cards and buttons get a thin
/// <c>CardEdge</c> outline instead of a grey fill.
/// </summary>
public static class Theme
{
    public const string Dark = "dark", Oled = "oled";

    private static readonly Dictionary<string, Dictionary<string, Color>> Palettes = new()
    {
        [Dark] = new()
        {
            ["Bg"] = C(0x15, 0x17, 0x1C), ["Card"] = C(0x22, 0x25, 0x2D), ["CardHi"] = C(0x2D, 0x31, 0x3B),
            ["Accent"] = C(0x3A, 0x9B, 0xFF), ["AccentDim"] = C(0x24, 0x50, 0x7F),
            ["Fg"] = C(0xEC, 0xEE, 0xF1), ["Sub"] = C(0x9B, 0xA1, 0xAA), ["FocusRing"] = C(0xFF, 0xFF, 0xFF),
            ["SliderTrack"] = C(0x45, 0x4A, 0x55), ["ScrollThumbBg"] = C(0x4A, 0x50, 0x5C), ["ScrollThumbHi"] = C(0x6A, 0x71, 0x7F),
            ["ScrollTrack"] = C(0x22, 0x25, 0x2C), ["CardEdge"] = Colors.Transparent,
        },
        [Oled] = new()
        {
            // true black everywhere; controls are told apart by a thin edge instead of a grey fill
            ["Bg"] = C(0x00, 0x00, 0x00), ["Card"] = C(0x00, 0x00, 0x00), ["CardHi"] = C(0x00, 0x00, 0x00),
            ["Accent"] = C(0x3A, 0x9B, 0xFF), ["AccentDim"] = C(0x1B, 0x3E, 0x66),
            ["Fg"] = C(0xF2, 0xF3, 0xF5), ["Sub"] = C(0x8C, 0x92, 0x9C), ["FocusRing"] = C(0xFF, 0xFF, 0xFF),
            ["SliderTrack"] = C(0x2C, 0x2F, 0x36), ["ScrollThumbBg"] = C(0x33, 0x36, 0x3E), ["ScrollThumbHi"] = C(0x55, 0x5A, 0x66),
            ["ScrollTrack"] = C(0x00, 0x00, 0x00), ["CardEdge"] = C(0x26, 0x29, 0x30),
        },
    };

    public static string Current { get; private set; } = Dark;

    public static string Normalize(string? name) => name?.ToLowerInvariant() == Oled ? Oled : Dark;

    private static readonly List<WeakReference<FrameworkElement>> Roots = new();

    /// <summary>
    /// Replaces the palette brushes in the application resources and in every registered root.
    /// WPF only re-resolves DynamicResource for app-level changes inside its own Windows; the panel, mapper and overlay
    /// live in HwndSources, so their roots also carry the palette and get it rewritten here.
    /// </summary>
    public static void Apply(string? name)
    {
        Current = Normalize(name);
        Write(Application.Current.Resources);
        foreach (var w in Roots.ToList())
        {
            if (w.TryGetTarget(out var root)) Write(root.Resources);
            else Roots.Remove(w);
        }
        Changed?.Invoke();
    }

    /// <summary>Makes <paramref name="root"/> follow theme changes (needed for trees hosted outside a WPF Window).</summary>
    public static void Register(FrameworkElement root)
    {
        Write(root.Resources);
        Roots.Add(new WeakReference<FrameworkElement>(root));
    }

    private static void Write(ResourceDictionary res)
    {
        foreach (var (key, color) in Palettes[Current])
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            res[key] = b;
        }
    }

    public static Color ColorOf(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;

    public static event Action? Changed;

    private static Color C(byte r, byte g, byte b) => System.Windows.Media.Color.FromRgb(r, g, b);
}
