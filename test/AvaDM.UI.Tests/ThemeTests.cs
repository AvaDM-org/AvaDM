using System.Xml.Linq;
using Avalonia.Media;
using AvaDM.UI.Theming;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class ThemeTests
{
    private static string UiProjectDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AvaDM.slnx"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "AvaDM.UI");
    }

    private static string ThemeJson(string file) => File.ReadAllText(Path.Combine(UiProjectDirectory(), "Assets", "Themes", file));

    public static TheoryData<string, string> BuiltIns => new()
    {
        { "dark-glass.theme.json", "DarkGlass.axaml" },
        { "frost.theme.json", "Frost.axaml" },
    };

    /// <summary>Every shipped theme file; only the default of each variant also has a static axaml copy (BuiltIns).</summary>
    public static TheoryData<string> ThemeFiles => new(Directory
        .EnumerateFiles(Path.Combine(UiProjectDirectory(), "Assets", "Themes"), "*.theme.json").Select(f => Path.GetFileName(f)).Order());

    [Theory]
    [MemberData(nameof(ThemeFiles))]
    public void BuiltInTheme_ParsesEveryToken(string json)
    {
        var theme = ThemeDefinition.Parse(ThemeJson(json), fallback: null, builtIn: true);

        Assert.Empty(theme.FallbackTokens);
        Assert.Equal(ThemeDefinition.TokenNames.Length, theme.Colors.Count);
    }

    [Theory]
    [MemberData(nameof(BuiltIns))]
    public void StaticAxamlDictionary_MatchesTheThemeJson(string json, string axaml)
    {
        var theme = ThemeDefinition.Parse(ThemeJson(json), fallback: null);
        var xaml = XDocument.Load(Path.Combine(UiProjectDirectory(), "Themes", axaml));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var colors = xaml.Descendants().Where(e => e.Name.LocalName == "Color")
            .ToDictionary(e => (string)e.Attribute(x + "Key")!, e => Color.Parse(e.Value));

        foreach (var (token, color) in theme.Colors)
            Assert.Equal(color, colors[token + "Color"]);
        Assert.Equal(theme.SolidGlass, colors["SolidGlassColor"]);
    }

    [Fact]
    public void MissingOrInvalidToken_FallsBackPerToken()
    {
        var dark = ThemeDefinition.Parse(ThemeJson("dark-glass.theme.json"), null, builtIn: true);
        const string json = """{"id":"mine","name":"Mine","variant":"Light","colors":{"Fg":"#FF000000","Accent":"nonsense"}}""";

        var theme = ThemeDefinition.Parse(json, dark);

        Assert.Equal(Color.Parse("#FF000000"), theme.Colors["Fg"]);
        Assert.Equal(dark.Colors["Accent"], theme.Colors["Accent"]);
        Assert.Contains("Accent", theme.FallbackTokens);
        Assert.False(theme.IsDark);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"id":"a","name":"A","variant":"Sepia","colors":{}}""")]
    [InlineData("""{"name":"A","variant":"Dark"}""")]
    public void NotATheme_Throws(string json)
    {
        var dark = ThemeDefinition.Parse(ThemeJson("dark-glass.theme.json"), null, builtIn: true);
        Assert.Throws<FormatException>(() => ThemeDefinition.Parse(json, dark));
    }

    [Fact]
    public void MissingSolidFallback_IsGlassCompositedOverTheVariantBackdrop()
    {
        var dark = ThemeDefinition.Parse(ThemeJson("dark-glass.theme.json"), null, builtIn: true);
        const string json = """{"id":"x","name":"X","variant":"Dark"}""";

        var theme = ThemeDefinition.Parse(json, dark);

        Assert.Equal(255, theme.SolidGlass.A);
    }

    [Fact]
    public void ContrastRatio_BlackOnWhiteIs21()
    {
        Assert.Equal(21.0, ContrastReport.Ratio(Colors.Black, Colors.White), 3);
    }

    [Theory]
    [MemberData(nameof(ThemeFiles))]
    public void BuiltInThemes_SecondaryTextReaches4_5OnTheSolidWindow(string json)
    {
        var theme = ThemeDefinition.Parse(ThemeJson(json), null, builtIn: true);

        Assert.Empty(ContrastReport.WindowFailures(theme));
    }

    [Theory]
    [InlineData(0, 0xFF, 0x12, 0x16, 0x1E)]
    [InlineData(1, 0x99, 0x10, 0x14, 0x1C)]
    [InlineData(0.5, 0xCC, 0x11, 0x15, 0x1D)]
    public void BlendGlass_InterpolatesFromSolidToGlass(double strength, byte a, byte r, byte g, byte b)
    {
        var glass = Color.FromArgb(0x99, 0x10, 0x14, 0x1C);
        var solid = Color.FromArgb(0xFF, 0x12, 0x16, 0x1E);

        var blended = ThemeManager.BlendGlass(glass, solid, strength);

        Assert.Equal(Color.FromArgb(a, r, g, b), blended);
    }

    [Fact]
    public void BlendGlass_ClampsOutOfRangeStrength()
    {
        var glass = Color.FromArgb(0x99, 0x10, 0x14, 0x1C);
        var solid = Color.FromArgb(0xFF, 0x12, 0x16, 0x1E);

        Assert.Equal(glass, ThemeManager.BlendGlass(glass, solid, 2));
        Assert.Equal(solid, ThemeManager.BlendGlass(glass, solid, -1));
    }
}
