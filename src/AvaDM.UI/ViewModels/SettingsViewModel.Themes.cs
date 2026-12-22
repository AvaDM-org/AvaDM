using AvaDM.UI.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AvaDM.UI.ViewModels;

/// <summary>Settings > Appearance: making, editing, copying, exporting and removing themes (docs/DESIGN.md section 7).</summary>
public sealed partial class SettingsViewModel
{
    /// <summary>The open theme designer, or null. It covers Settings and keeps its draft if the user leaves for the downloads page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDesigning))]
    private ThemeDesignerViewModel? _designer;

    public bool IsDesigning => Designer is not null;

    /// <summary>The theme the Remove dialog asks about, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemovingTheme))]
    private ThemeCardViewModel? _removingTheme;

    public bool IsRemovingTheme => RemovingTheme is not null;

    [RelayCommand]
    private void NewTheme() => OpenDesigner(Copy(_themes.Current, "My theme"), isNew: true);

    /// <summary>Built-in themes can't change, so editing one designs a copy; nothing is written until it is saved.</summary>
    public void EditTheme(ThemeCardViewModel card)
    {
        if (card.Theme.IsBuiltIn) OpenDesigner(Copy(card.Theme, $"{card.Name} copy"), isNew: true);
        else OpenDesigner(card.Theme, isNew: false);
    }

    private void OpenDesigner(ThemeDefinition theme, bool isNew)
    {
        ThemeError = null;
        Designer = new ThemeDesignerViewModel(theme, isNew, edited => UseThemeAsync(_themes.Save(isNew ? edited.WithId(_themes.UniqueId(edited.Name)) : edited)),
            () => Designer = null)
        {
            GlassStrength = _themes.IsGlassActive ? _themes.GlassStrength : 0,
        };
    }

    public void DuplicateTheme(ThemeCardViewModel card) =>
        TryThemeFile("duplicate", () =>
        {
            _themes.Save(Copy(card.Theme, $"{card.Name} copy"));
            RebuildThemeCards();
        });

    public async Task ExportThemeAsync(ThemeCardViewModel card, string path)
    {
        ThemeError = null;
        try { await File.WriteAllTextAsync(path, card.Theme.Serialize()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ThemeError = $"Couldn't export that theme: {ex.Message}"; }
    }

    [RelayCommand]
    private void CancelRemoveTheme() => RemovingTheme = null;

    [RelayCommand]
    private async Task ConfirmRemoveTheme()
    {
        if (RemovingTheme is not { } card) return;
        RemovingTheme = null;
        var wasCurrent = _themes.Current.Id == card.Theme.Id;
        TryThemeFile("remove", () => _themes.Remove(card.Theme));
        if (wasCurrent && _themes.Current.Id != card.Theme.Id) await UseThemeAsync(_themes.Current);
    }

    private void TryThemeFile(string verb, Action action)
    {
        ThemeError = null;
        try { action(); }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) { ThemeError = $"Couldn't {verb} that theme: {ex.Message}"; }
    }

    /// <summary>A new theme with the same colours, under a free name and id.</summary>
    private ThemeDefinition Copy(ThemeDefinition theme, string name)
    {
        var free = name;
        for (var n = 2; _themes.Themes.Any(t => string.Equals(t.Name, free, StringComparison.OrdinalIgnoreCase)); n++) free = $"{name} {n}";
        return new ThemeDefinition
        {
            Id = _themes.UniqueId(free), Name = free, IsDark = theme.IsDark, Colors = theme.Colors, SolidGlass = theme.SolidGlass,
        };
    }
}
