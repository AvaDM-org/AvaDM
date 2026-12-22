using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private async void OnBrowseDirectoryClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
            return;

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
            return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose the default download folder",
            AllowMultiple = false,
        });

        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } localPath)
            viewModel.DownloadDirectory = localPath;
    }

    /// <summary>"Import theme…": pick a theme .json (validated, copied into the themes folder and applied).</summary>
    private async void OnImportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel viewModel)
            return;

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
            return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a theme file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("AvaDM theme") { Patterns = ["*.json"] },
                FilePickerFileTypes.All,
            ],
        });

        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            await viewModel.ImportThemeAsync(path);
    }

    // The card menu's items live in a popup: the card is their inherited DataContext, the page's view model is ours.
    private void OnEditThemeClick(object? sender, RoutedEventArgs e) => WithCard(sender, (vm, card) => vm.EditTheme(card));
    private void OnDuplicateThemeClick(object? sender, RoutedEventArgs e) => WithCard(sender, (vm, card) => vm.DuplicateTheme(card));
    private void OnRemoveThemeClick(object? sender, RoutedEventArgs e) => WithCard(sender, (vm, card) => vm.RemovingTheme = card);

    private void WithCard(object? sender, Action<SettingsViewModel, ThemeCardViewModel> action)
    {
        if (DataContext is SettingsViewModel vm && (sender as Control)?.DataContext is ThemeCardViewModel card) action(vm, card);
    }

    private async void OnExportThemeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || (sender as Control)?.DataContext is not ThemeCardViewModel card
            || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export {card.Name}",
            SuggestedFileName = $"{card.Theme.Id}.theme.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("AvaDM theme") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is { } path) await vm.ExportThemeAsync(card, path);
    }
}
