using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaDM.UI.ViewModels;
using AvaDM.UI.Services;

namespace AvaDM.UI.Views;

public partial class AddDownloadView : UserControl
{
    public AddDownloadView()
    {
        InitializeComponent();
    }

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AddDownloadViewModel viewModel)
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null)
            return;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a destination folder",
            AllowMultiple = false,
        });

        var folder = folders.FirstOrDefault();
        if (folder?.TryGetLocalPath() is { } localPath)
            viewModel.SaveDirectory = localPath;
    }

    private async void OnPasteLinkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AddDownloadViewModel viewModel)
            return;

        try
        {
            var text = await (TopLevel.GetTopLevel(this)?.Clipboard?.TryGetTextAsync() ?? System.Threading.Tasks.Task.FromResult<string?>(null));
            if (BulkImportParser.Parse(text).FirstOrDefault() is { } uri)
                viewModel.Url = uri.AbsoluteUri;
            else if (!string.IsNullOrWhiteSpace(text))
                viewModel.Url = text.Trim();
        }
        catch
        {
            // Clipboard unavailable.
        }
    }

    /// <summary>The queue picker flyout starts on its list page.</summary>
    private void OnPickerOpened(object? sender, EventArgs e)
    {
        if (DataContext is AddDownloadViewModel viewModel)
            viewModel.IsPickingDate = false;
    }

    /// <summary>A queue, preset or picked time was chosen: close the picker flyout.</summary>
    /// <summary>Click fires before the button's Command; hide after it has run or the closing popup drops the command.</summary>
    private void OnPickerChoiceClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => PickerButton.Flyout?.Hide());

    private async void OnImportClipboardClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AddDownloadViewModel viewModel)
            return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;

        string? text = null;
        try
        {
            text = await clipboard.TryGetTextAsync();
        }
        catch
        {
            // Clipboard unavailable - treated the same as empty below.
        }

        viewModel.ImportLinks(text, "clipboard");
    }

    private async void OnImportFileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AddDownloadViewModel viewModel)
            return;

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
            return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a text file with one link per line",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Text files") { Patterns = ["*.txt", "*.list", "*.lst"] },
                FilePickerFileTypes.All,
            ],
        });

        var file = files.FirstOrDefault();
        if (file is null)
            return;

        try
        {
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            viewModel.ImportLinks(await reader.ReadToEndAsync(), "file");
        }
        catch (Exception ex)
        {
            viewModel.ErrorMessage = $"Could not read the file: {ex.Message}";
        }
    }
}
