using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;

namespace ZonePanel;

/// <summary>
/// Minimal SVG reader for the embedded ZONE illustration (assets/zone-controller.svg, MIT, victor-borges/
/// handheld-controller-glyphs): only &lt;g&gt;/&lt;path&gt; with inherited stroke/stroke-width, no transforms — which
/// is all that file uses. SVG path data is parsed by WPF's geometry mini-language (same commands).
/// </summary>
internal static class SvgArt
{
    public const double Width = 169.18, Height = 71.88;

    public static Canvas Load(Brush stroke, double strokeScale = 1)
    {
        using var s = typeof(SvgArt).Assembly.GetManifestResourceStream("ZonePanel.zone-controller.svg")
                      ?? throw new FileNotFoundException("zone-controller.svg resource missing");
        var doc = XDocument.Load(s);
        var c = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
        Walk(doc.Root!, 0.3, c, stroke, strokeScale);
        return c;
    }

    private static void Walk(XElement e, double width, Canvas c, Brush stroke, double scale)
    {
        if (double.TryParse((string?)e.Attribute("stroke-width"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w))
            width = w;
        if (e.Name.LocalName == "path" && (string?)e.Attribute("d") is string d)
        {
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(d), Stroke = stroke, StrokeThickness = width * scale,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }
        foreach (var child in e.Elements()) Walk(child, width, c, stroke, scale);
    }

    /// <summary>Development aid: bounding boxes of every path (to place hotspots).</summary>
    public static IEnumerable<string> Bounds()
    {
        using var s = typeof(SvgArt).Assembly.GetManifestResourceStream("ZonePanel.zone-controller.svg")!;
        int i = 0;
        foreach (var p in XDocument.Load(s).Descendants().Where(x => x.Name.LocalName == "path"))
        {
            var b = Geometry.Parse((string)p.Attribute("d")!).Bounds;
            yield return $"{i++,2}: x {b.X,7:0.00} y {b.Y,6:0.00} w {b.Width,6:0.00} h {b.Height,6:0.00}  c=({b.X + b.Width / 2:0.00},{b.Y + b.Height / 2:0.00})";
        }
    }
}
