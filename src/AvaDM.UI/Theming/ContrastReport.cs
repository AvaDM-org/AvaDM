using Avalonia.Media;

namespace AvaDM.UI.Theming;

/// <summary>One measured text/surface pair.</summary>
public sealed record ContrastRow(string Text, string Surface, double Ratio, bool Glass)
{
    public const double Minimum = 4.5;
    public bool Passes => Ratio >= Minimum;
}

/// <summary>
/// WCAG contrast of a theme's secondary text (<c>Fg2</c>, <c>Fg3</c>) over the surfaces it sits on
/// (docs/DESIGN.md section 3). Text colours are translucent, so each ratio composites the text's own
/// alpha over the surface, and the surface's own layers over what is behind it:
/// solid look = <c>solidFallback.Glass</c> as the backdrop; glass on = <c>Glass</c> over pure white
/// and over pure black (the bounds of whatever the OS blurs behind the window). The report is
/// advisory: it never fails a build.
/// </summary>
public static class ContrastReport
{
    public static IReadOnlyList<ContrastRow> Compute(ThemeDefinition theme)
    {
        var rows = new List<ContrastRow>();
        var c = theme.Colors;

        // (label, layers drawn bottom to top over the backdrop)
        var surfaces = new (string Name, Color[] Layers)[]
        {
            ("Glass", []),
            ("Glass + Bar", [c["Bar"]]),
            ("Glass + Panel", [c["Panel"]]),
            ("Glass + Surface", [c["Surface"]]),
            ("Glass + Field", [c["Field"]]),
            ("Glass + Bar + Surface", [c["Bar"], c["Surface"]]),
            ("Glass + Panel + Field", [c["Panel"], c["Field"]]),
        };

        foreach (var (name, layers) in surfaces)
        {
            Add(rows, theme, "solid", name, theme.SolidGlass, layers, glass: false);
            // Glass on: the translucent Glass token over white, then over black.
            foreach (var (backName, back) in new[] { ("white", Colors.White), ("black", Colors.Black) })
            {
                var basis = ThemeDefinition.Composite(c["Glass"], back);
                Add(rows, theme, backName, name, basis, layers, glass: true);
            }
        }
        return rows;
    }

    private static void Add(List<ContrastRow> rows, ThemeDefinition theme, string backdrop, string surface,
        Color basis, Color[] layers, bool glass)
    {
        var bg = basis;
        foreach (var layer in layers) bg = ThemeDefinition.Composite(layer, bg);
        foreach (var token in new[] { "Fg2", "Fg3" })
        {
            var text = ThemeDefinition.Composite(theme.Colors[token], bg);
            var label = glass ? $"{surface} over {backdrop}" : $"{surface} (solid)";
            rows.Add(new ContrastRow(token, label, Ratio(text, bg), glass));
        }
    }

    public static double Ratio(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        var (hi, lo) = la >= lb ? (la, lb) : (lb, la);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>The solid-look failures for Fg2/Fg3 on the window background: the warning shown in Appearance.</summary>
    public static IReadOnlyList<ContrastRow> WindowFailures(ThemeDefinition theme) =>
        Compute(theme).Where(r => !r.Glass && r.Surface == "Glass (solid)" && !r.Passes).ToList();
}
