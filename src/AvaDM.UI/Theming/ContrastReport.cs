using Avalonia.Media;

namespace AvaDM.UI.Theming;

/// <summary>One measured text/surface pair.</summary>
public sealed record ContrastRow(string Text, string Surface, double Ratio, bool Glass)
{
    public const double Minimum = 4.5;
    public bool Passes => Ratio >= Minimum;
}

/// <summary>A colour that is hard to read: the text token, what it sits on, its contrast and what it needs.</summary>
public sealed record ContrastProblem(string Token, string Surface, double Ratio, double Needed);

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

    /// <summary>Every token drawn as text on the window.</summary>
    private static readonly string[] TextTokens = ["Fg", "Fg2", "Fg3", "Accent", "Ok", "Warn", "Bad"];

    /// <summary>The tones laid over the window that text also sits on.</summary>
    private static readonly string[] Tones = ["Bar", "Panel", "Surface", "Field", "Hover", "Sel", "Menu"];

    /// <summary>Text on any tone may drop below 4.5:1 (Frost does), but under this it can't be read at all.</summary>
    public const double ToneMinimum = 3;

    /// <summary>What the theme designer warns about: a text colour under 4.5:1 on the solid window, or under 3:1 on
    /// one of the tones over it, and button text under 4.5:1 on the accent. One entry per colour, its worst case.</summary>
    public static IReadOnlyList<ContrastProblem> Problems(ThemeDefinition theme)
    {
        var problems = new List<ContrastProblem>();
        foreach (var token in TextTokens)
        {
            var onWindow = OnTone(theme, token, null);
            var (tone, ratio) = Tones.Select(t => (t, OnTone(theme, token, t))).MinBy(x => x.Item2);
            if (ratio < ToneMinimum) problems.Add(new ContrastProblem(token, tone, ratio, ToneMinimum));
            else if (onWindow < ContrastRow.Minimum) problems.Add(new ContrastProblem(token, "Glass", onWindow, ContrastRow.Minimum));
        }
        var button = WindowOrAccentRatio(theme, "OnAccent")!.Value;
        if (button < ContrastRow.Minimum) problems.Add(new ContrastProblem("OnAccent", "Accent", button, ContrastRow.Minimum));
        return problems;
    }

    /// <summary>Contrast of a text token where it is mainly used: button text on the accent, the rest on the solid
    /// window. Null for a token that isn't text.</summary>
    public static double? WindowOrAccentRatio(ThemeDefinition theme, string token)
    {
        if (token == "OnAccent")
        {
            var accent = ThemeDefinition.Composite(theme.Colors["Accent"], theme.SolidGlass);
            return Ratio(ThemeDefinition.Composite(theme.Colors["OnAccent"], accent), accent);
        }
        return TextTokens.Contains(token) ? OnTone(theme, token, null) : null;
    }

    private static double OnTone(ThemeDefinition theme, string token, string? tone)
    {
        var bg = tone is null ? theme.SolidGlass : ThemeDefinition.Composite(theme.Colors[tone], theme.SolidGlass);
        return Ratio(ThemeDefinition.Composite(theme.Colors[token], bg), bg);
    }
}
