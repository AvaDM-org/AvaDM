using Avalonia.Media;

namespace AvaDM.UI.Theming;

/// <summary>One of the theme designer's ready-made accents, with a value for each variant (a light theme needs a
/// darker accent to stay readable).</summary>
public sealed record ThemeSwatch(string Name, Color Dark, Color Light);

/// <summary>
/// Builds a whole set of theme colours from one accent (docs/DESIGN.md section 7): the window, panels and menus take
/// a faint tint of the accent's hue, text is near-white or near-black in the same hue, lines and fills are the same
/// translucent white or ink the built-in themes use, and the status colours stay as they are so green, amber and red
/// keep their meaning. The recipe is the one Cherry dark and Grape dark were made with; light themes follow Frost.
/// </summary>
public static class ThemePalette
{
    public static readonly IReadOnlyList<ThemeSwatch> Swatches =
    [
        new("Teal", Color.Parse("#56BDDC"), Color.Parse("#1F7A99")),
        new("Blue", Color.Parse("#6CA8FF"), Color.Parse("#2563C9")),
        new("Grape", Color.Parse("#A583F5"), Color.Parse("#6B3FC4")),
        new("Pink", Color.Parse("#F272B6"), Color.Parse("#B02A78")),
        new("Cherry", Color.Parse("#EF4765"), Color.Parse("#BE2142")),
        new("Orange", Color.Parse("#F5924E"), Color.Parse("#A3480B")),
        new("Green", Color.Parse("#4FCB8D"), Color.Parse("#1B7547")),
        new("Grey", Color.Parse("#A9B4BF"), Color.Parse("#51606E")),
    ];

    /// <summary>Every token plus the solid window colour. The accent is used as given; <see cref="FitAccent"/> makes
    /// one readable first.</summary>
    public static (Dictionary<string, Color> Colors, Color Solid) Build(Color accent, bool isDark)
    {
        accent = Opaque(accent);
        var hsv = accent.ToHsv();
        // A grey accent gets a grey window; a washed-out one gets less tint.
        var tint = Math.Min(1, hsv.S / 0.5);
        Color Tone(double saturation, double value, byte alpha = 255)
        {
            var c = new HsvColor(1, hsv.H, saturation * tint, value).ToRgb();
            return Color.FromArgb(alpha, c.R, c.G, c.B);
        }
        static Color White(byte alpha) => Color.FromArgb(alpha, 255, 255, 255);

        var solid = SolidFor(accent, isDark);
        var fg = isDark ? Tone(0.036, 0.97) : Tone(0.53, 0.17);
        Color Ink(byte alpha) => Color.FromArgb(alpha, fg.R, fg.G, fg.B);

        var colors = new Dictionary<string, Color>
        {
            ["Fg"] = fg,
            ["Fg2"] = Ink(0xCC),
            ["Accent"] = accent,
            ["OnAccent"] = TextOn(accent, Tone(0.8, 0.17), preferDark: isDark),
            ["Sel"] = Color.FromArgb(isDark ? (byte)0x29 : (byte)0x1F, accent.R, accent.G, accent.B),
        };
        if (isDark)
        {
            colors["Glass"] = Color.FromArgb(0x9E, solid.R, solid.G, solid.B);
            colors["Edge"] = White(0x1A);
            colors["Fg3"] = Ink(0x99);
            colors["Hair"] = White(0x12);
            colors["Line"] = White(0x21);
            colors["LineStrong"] = White(0x57);
            colors["Field"] = White(0x0F);
            colors["Surface"] = White(0x12);
            colors["Hover"] = White(0x0D);
            colors["Bar"] = White(0x09);
            colors["Panel"] = Tone(0.65, 0.055, 0x52);
            colors["Track"] = White(0x21);
            colors["Ok"] = Color.Parse("#5FD8A0");
            colors["Warn"] = Color.Parse("#F0B45A");
            colors["Bad"] = Color.Parse("#FF8A8A");
            colors["Menu"] = Tone(0.47, 0.17, 0xEB);
            colors["Scrim"] = Tone(0.6, 0.06, 0x73);
        }
        else
        {
            colors["Glass"] = White(0x9E);
            colors["Edge"] = White(0xBF);
            colors["Fg3"] = Ink(0xA6);
            colors["Hair"] = Ink(0x1A);
            colors["Line"] = Ink(0x24);
            colors["LineStrong"] = Ink(0x61);
            colors["Field"] = White(0xB2);
            colors["Surface"] = White(0xBF);
            colors["Hover"] = Ink(0x0A);
            colors["Bar"] = White(0x66);
            colors["Panel"] = Ink(0x12);
            colors["Track"] = Ink(0x1A);
            colors["Ok"] = Color.Parse("#147A4E");
            colors["Warn"] = Color.Parse("#9A6100");
            colors["Bad"] = Color.Parse("#B3261E");
            colors["Menu"] = White(0xEB);
            colors["Scrim"] = Tone(0.07, 0.95, 0x80);
        }
        return (colors, solid);
    }

    /// <summary>The accent moved lighter (dark theme) or darker (light theme), only as far as it takes to read as text
    /// on the window built from it.</summary>
    public static Color FitAccent(Color accent, bool isDark)
    {
        accent = Opaque(accent);
        var solid = SolidFor(accent, isDark);
        var hsl = accent.ToHsl();
        for (var l = hsl.L; ; l += isDark ? 0.01 : -0.01)
        {
            var candidate = Math.Abs(l - hsl.L) < 0.001 ? accent : new HslColor(1, hsl.H, hsl.S, Math.Clamp(l, 0, 1)).ToRgb();
            if (l is < 0 or > 1 || ContrastReport.Ratio(candidate, solid) >= ContrastRow.Minimum) return candidate;
        }
    }

    private static Color SolidFor(Color accent, bool isDark)
    {
        var hsv = accent.ToHsv();
        var tint = Math.Min(1, hsv.S / 0.5);
        return new HsvColor(1, hsv.H, (isDark ? 0.48 : 0.028) * tint, isDark ? 0.11 : 0.98).ToRgb();
    }

    /// <summary>White or the dark ink for text on the accent: the variant's usual one while it is readable, else the better of the two.</summary>
    private static Color TextOn(Color accent, Color ink, bool preferDark)
    {
        var (first, second) = preferDark ? (ink, Colors.White) : (Colors.White, ink);
        var ratio = ContrastReport.Ratio(first, accent);
        return ratio >= ContrastRow.Minimum || ratio >= ContrastReport.Ratio(second, accent) ? first : second;
    }

    private static Color Opaque(Color c) => Color.FromArgb(255, c.R, c.G, c.B);
}
