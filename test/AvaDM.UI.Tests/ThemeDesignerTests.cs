using Avalonia;
using Avalonia.Media;
using AvaDM.UI.Theming;
using AvaDM.UI.ViewModels;
using Xunit;

namespace AvaDM.UI.Tests;

public sealed class ThemeDesignerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("avadm-themes-").FullName;
    private long _now;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string ReadBuiltIn(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AvaDM.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "AvaDM.UI", "Assets", "Themes", file));
    }

    private static ThemeDefinition Dark() => ThemeDefinition.Parse(ReadBuiltIn("dark-glass.theme.json"), null, builtIn: true);

    private ThemeManager Manager() => new(new Application(), _dir, ReadBuiltIn);

    private static ThemeDefinition Named(string id, string name, ThemeDefinition from) =>
        new() { Id = id, Name = name, IsDark = from.IsDark, Colors = from.Colors, SolidGlass = from.SolidGlass };

    private ThemeDesignerViewModel Designer(bool isNew = false, Func<ThemeDefinition, Task>? save = null, Action? close = null) =>
        new(Named("mine", "Mine", Dark()), isNew, save ?? (_ => Task.CompletedTask), close ?? (() => { }), () => _now);

    // ----- palettes -----

    public static TheoryData<string, bool> Palettes
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var s in ThemePalette.Swatches) { data.Add(s.Name, true); data.Add(s.Name, false); }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void QuickPalette_DefinesEveryTokenAndIsReadable(string name, bool isDark)
    {
        var swatch = ThemePalette.Swatches.Single(s => s.Name == name);
        var (colors, solid) = ThemePalette.Build(isDark ? swatch.Dark : swatch.Light, isDark);

        Assert.Equal(ThemeDefinition.TokenNames.Order(), colors.Keys.Order());
        Assert.Equal(255, solid.A);
        Assert.Empty(ContrastReport.Problems(new ThemeDefinition { Id = "x", Name = "x", IsDark = isDark, Colors = colors, SolidGlass = solid }));
    }

    [Theory]
    [InlineData("#000000")]
    [InlineData("#FFFFFF")]
    [InlineData("#FFFF00")]
    [InlineData("#0000FF")]
    [InlineData("#808080")]
    public void FitAccent_MakesAnyAccentReadableInBothVariants(string accent)
    {
        foreach (var isDark in new[] { true, false })
        {
            var fitted = ThemePalette.FitAccent(Color.Parse(accent), isDark);
            var (_, solid) = ThemePalette.Build(fitted, isDark);
            Assert.True(ContrastReport.Ratio(fitted, solid) >= 4.4, $"{accent} dark={isDark}: {ContrastReport.Ratio(fitted, solid):0.00}");
        }
    }

    [Theory]
    [InlineData("dark-glass.theme.json")]
    [InlineData("frost.theme.json")]
    [InlineData("cherry-dark.theme.json")]
    [InlineData("grape-dark.theme.json")]
    public void BuiltInThemes_HaveNoReadabilityWarnings(string file) =>
        Assert.Empty(ContrastReport.Problems(ThemeDefinition.Parse(ReadBuiltIn(file), null)));

    [Fact]
    public void Problems_NameTheColourAndWhereItFails()
    {
        var colors = new Dictionary<string, Color>(Dark().Colors) { ["Sel"] = Color.Parse("#FFEEF3F6"), ["OnAccent"] = Color.Parse("#FF56BDDC") };
        var problems = ContrastReport.Problems(new ThemeDefinition { Id = "x", Name = "x", IsDark = true, Colors = colors, SolidGlass = Dark().SolidGlass });

        Assert.Contains(problems, p => p is { Token: "Fg", Surface: "Sel" });
        Assert.Contains(problems, p => p is { Token: "OnAccent", Surface: "Accent" });
    }

    // ----- designer -----

    [Fact]
    public void ThemeTokenList_CoversEveryTokenOnce() =>
        Assert.Equal(ThemeDefinition.TokenNames.Append(ThemeTokens.Solid).Order(), ThemeTokens.Groups.SelectMany(g => g.Tokens).Select(t => t.Token).Order());

    [Fact]
    public void Dragging_IsOneUndoStep_AndUndoRestoresTheOriginal()
    {
        var vm = Designer();
        var original = vm.Draft.Colors["Accent"];

        for (var i = 1; i <= 20; i++) { _now += 16; vm.Hue = i * 10; }
        Assert.NotEqual(original, vm.Draft.Colors["Accent"]);
        Assert.True(vm.HasChanges);

        vm.UndoCommand.Execute(null);
        Assert.Equal(original, vm.Draft.Colors["Accent"]);
        Assert.False(vm.HasChanges);
        Assert.False(vm.UndoCommand.CanExecute(null));

        vm.RedoCommand.Execute(null);
        Assert.NotEqual(original, vm.Draft.Colors["Accent"]);
    }

    [Fact]
    public void ChangesApartInTimeOrToDifferentColours_AreSeparateSteps()
    {
        var vm = Designer();
        vm.Hue = 10;
        _now += 5000;
        vm.Hue = 20;
        vm.SelectedToken = "Ok";
        vm.Hue = 30;

        var steps = 0;
        while (vm.UndoCommand.CanExecute(null)) { vm.UndoCommand.Execute(null); steps++; }
        Assert.Equal(3, steps);
    }

    [Fact]
    public void SelectingAColour_ChangesNothing()
    {
        var vm = Designer();
        foreach (var token in vm.Groups.SelectMany(g => g.Tokens)) vm.SelectedToken = token.Token;

        Assert.False(vm.HasChanges);
        Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public void Hue_SurvivesDraggingThroughBlack()
    {
        var vm = Designer();
        vm.Hue = 280;
        vm.Value = 0;
        vm.Value = 0.8;

        Assert.Equal(280, vm.Hue);
        Assert.Equal(280, vm.Draft.Colors["Accent"].ToHsv().H, 0);
    }

    [Fact]
    public void Hex_KeepsTheOpacityUnlessItIsGiven()
    {
        var vm = Designer();
        vm.SelectedToken = "Sel";
        vm.Hex = "#112233";
        Assert.Equal(Color.Parse("#26112233"), vm.Draft.Colors["Sel"]);

        vm.Hex = "80445566";
        Assert.Equal(Color.Parse("#80445566"), vm.Draft.Colors["Sel"]);

        vm.Hex = "#12";
        Assert.True(vm.IsHexInvalid);
        Assert.Equal(Color.Parse("#80445566"), vm.Draft.Colors["Sel"]);
        vm.CommitHex();
        Assert.False(vm.IsHexInvalid);
        Assert.Equal("#445566", vm.Hex);
    }

    [Fact]
    public void SolidWindow_IsAlwaysOpaque()
    {
        var vm = Designer();
        vm.SelectedToken = ThemeTokens.Solid;
        vm.Hex = "#80112233";

        Assert.Equal(Color.Parse("#FF112233"), vm.Draft.SolidGlass);
        Assert.False(vm.HasOpacity);
    }

    [Fact]
    public void SwitchingToLight_RebuildsAReadableThemeInOneStep()
    {
        var vm = Designer();
        vm.VariantIndex = 1;

        Assert.False(vm.Draft.IsDark);
        Assert.False(vm.HasProblems);
        vm.UndoCommand.Execute(null);
        Assert.Equal(0, vm.VariantIndex);
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public void Back_AsksOnlyWhenThereIsSomethingToLose()
    {
        var closed = 0;
        Designer(isNew: true, close: () => closed++).BackCommand.Execute(null);
        Assert.Equal(1, closed);

        var vm = Designer(close: () => closed++);
        vm.Name = "Other";
        vm.BackCommand.Execute(null);
        Assert.True(vm.IsConfirmingDiscard);
        Assert.Equal(1, closed);
        vm.DiscardCommand.Execute(null);
        Assert.Equal(2, closed);
    }

    [Fact]
    public async Task FailedSave_KeepsTheDesignerOpen()
    {
        var closed = false;
        var vm = Designer(isNew: true, save: _ => throw new IOException("disk full"), close: () => closed = true);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(closed);
        Assert.Contains("disk full", vm.Error);
    }

    [Fact]
    public void Save_NeedsAName()
    {
        var vm = Designer(isNew: true);
        vm.Name = "  ";
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    // ----- theme files -----

    [Fact]
    public void Serialize_RoundTrips()
    {
        var theme = Named("mine", "Mine \"quoted\" é", Dark());
        var again = ThemeDefinition.Parse(theme.Serialize(), null);

        Assert.Equal(theme.Name, again.Name);
        Assert.Equal(theme.IsDark, again.IsDark);
        Assert.Equal(theme.SolidGlass, again.SolidGlass);
        Assert.All(ThemeDefinition.TokenNames, t => Assert.Equal(theme.Colors[t], again.Colors[t]));
    }

    [Fact]
    public void SavingAgain_ReplacesTheSameFile()
    {
        var themes = Manager();
        themes.Save(Named("mine", "One", Dark()));
        themes.Save(Named("mine", "Two", Dark()));

        Assert.Single(Directory.GetFiles(_dir));
        Assert.Equal("Two", themes.Find("mine")!.Name);
        Assert.Equal("mine-2", themes.UniqueId("Mine"));
    }

    [Fact]
    public void ImportingAThemeThatIsAlreadyThere_UpdatesIt()
    {
        var themes = Manager();
        themes.Save(Named("my-theme", "Old", Dark()));
        var source = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName, "export.json");
        File.WriteAllText(source, Named("my-theme", "New", Dark()).Serialize());

        Assert.Equal("New", themes.Import(source).Name);
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void RemovingTheCurrentTheme_FallsBackToTheDefault()
    {
        var themes = Manager();
        themes.Apply(themes.Save(Named("mine", "Mine", Dark())));
        themes.Remove(themes.Find("mine")!);

        Assert.Empty(Directory.GetFiles(_dir));
        Assert.Equal(ThemeManager.DefaultThemeId, themes.Current.Id);
    }

    [Fact]
    public void BuiltInThemes_CantBeOverwrittenOrRemoved()
    {
        var themes = Manager();
        Assert.Throws<FormatException>(() => themes.Save(Named("cherry-dark", "Mine", Dark())));
        Assert.Throws<InvalidOperationException>(() => themes.Remove(themes.Find("grape-dark")!));
    }
}
