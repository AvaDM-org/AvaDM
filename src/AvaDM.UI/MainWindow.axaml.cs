using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaDM.UI.Theming;
using AvaDM.UI.Services;
using AvaDM.UI.ViewModels;
using Avalonia.Threading;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using AvaDM.UI.Views;

namespace AvaDM.UI;

public partial class MainWindow : Window
{
    /// <summary>Fallback to the OS title bar (<c>AVADM_SYSTEM_DECORATIONS=1</c>): the custom title bar needs
    /// client-area extension, which some Linux compositors don't provide (docs/DESIGN.md section 13).</summary>
    public static bool UseSystemDecorations { get; } =
        Environment.GetEnvironmentVariable("AVADM_SYSTEM_DECORATIONS") == "1";

    public MainWindow()
    {
        InitializeComponent();
        InitializeDragDrop();
        AvaDM.UI.Controls.WindowChrome.Attach(this);

        if (UseSystemDecorations)
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = false;
            Background = (Avalonia.Media.IBrush?)Application.Current?.Resources["SolidGlass"];
            this.FindControl<Panel>("ResizeGrips")!.IsVisible = false;
        }

        // Ask for the best blur the OS offers; the fallback list ends at plain transparency (for the
        // rounded frame). ActualTransparencyLevel tells us what we really got.
        TransparencyLevelHint =
        [
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.Transparent,
        ];

        Opened += (_, _) =>
        {
            if (Application.Current is App { ThemeManager: { } themes })
                themes.Changed += UpdateGlass;
            UpdateGlass();
        };
    }

    /// <summary>Glass needs OS transparency. When the compositor gives none (<c>ActualTransparencyLevel</c> is
    /// None) the theme switches to its solid Glass colour and the window loses its rounded corners,
    /// which would otherwise show black.</summary>
    private void UpdateGlass()
    {
        var opaque = ActualTransparencyLevel == WindowTransparencyLevel.None;
        Classes.Set("opaque", opaque && !UseSystemDecorations);

        // Tell the theme what the OS actually provides (no-op when unchanged).
        if (Application.Current is App { ThemeManager: { } themes })
            themes.SetGlass(themes.GlassStrength, !opaque);
    }

    // ----- drag and drop: links, text with links, .txt / .metalink files; .json themes on Settings > Appearance -----

    private static readonly string[] ListExtensions = [".txt", ".list", ".lst", ".metalink", ".meta4", ".xml", ".url"];
    private DispatcherTimer? _dragLeaveTimer;

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void InitializeDragDrop()
    {
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnDragEnter);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDragLeaveHandler(this, OnDragLeave);
        DragDrop.AddDropHandler(this, OnDrop);
    }

    /// <summary>Is there anything in the drag we could use? Browsers hand links over as <c>text/uri-list</c>, <c>text/x-moz-url</c> or
    /// plain text, and this differs between X11 and Wayland, so every text-like format counts; the actual links are pulled out
    /// of whatever text can be read. The count is only shown when the text is readable during the drag.</summary>
    private (bool Usable, int? Count) Inspect(IDataTransfer data)
    {
        var formats = data.Formats;
        var hasText = formats.Contains(DataFormat.Text) || formats.Any(f => IsTextLike(f.Identifier));
        var hasFile = formats.Contains(DataFormat.File);

        int? count = null;
        if (hasText)
        {
            try
            {
                var links = LinkExtractor.Extract(data.TryGetText()).Concat(LinkExtractor.ExtractFromHtml(ReadHtml(data)))
                    .Select(l => l.AbsoluteUri).Distinct().Count();
                if (links > 0 || data.TryGetText() is not null)
                {
                    count = links;
                    return (links > 0 || hasFile, count);
                }
            }
            catch
            {
                // Not readable until the drop on this platform.
            }
        }

        // Files: a list or metalink file may hold links; a theme file is handled on Settings > Appearance.
        return (hasText || hasFile, null);
    }

    private static bool IsTextLike(string identifier) =>
        identifier.Contains("uri-list", StringComparison.OrdinalIgnoreCase)
        || identifier.Contains("x-moz-url", StringComparison.OrdinalIgnoreCase)
        || identifier.Contains("text/plain", StringComparison.OrdinalIgnoreCase)
        || identifier.Contains("html", StringComparison.OrdinalIgnoreCase)
        || identifier.Contains("UniformResourceLocator", StringComparison.OrdinalIgnoreCase);

    /// <summary>The HTML flavours of a drag, where a browser keeps the real links of a multi-selection (its plain text is only the
    /// visible labels). A source can offer several HTML-ish formats (Firefox adds <c>text/_moz_htmlcontext</c>, which is only the
    /// enclosing markup, ahead of the real <c>text/html</c>), so every one is read and joined. Some hand over bytes (UTF-8 or
    /// UTF-16) instead of a string.</summary>
    private static string? ReadHtml(IDataTransfer data)
    {
        var parts = new List<string>();
        foreach (var format in data.Formats)
        {
            if (!format.Identifier.Contains("html", StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                if (format is DataFormat<string> stringFormat && data.TryGetValue(stringFormat) is { } html)
                    parts.Add(html);
                else if (format is DataFormat<byte[]> bytesFormat && data.TryGetValue(bytesFormat) is { Length: > 0 } bytes)
                {
                    // UTF-16 payloads (Windows/X11 browsers) start with a BOM or alternate NUL bytes.
                    var utf16 = bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] || (bytes.Length > 1 && bytes[1] == 0);
                    parts.Add(utf16 ? System.Text.Encoding.Unicode.GetString(bytes) : System.Text.Encoding.UTF8.GetString(bytes));
                }
            }
            catch
            {
                // Not readable on this platform; try the next format.
            }
        }

        return parts.Count == 0 ? null : string.Join('\n', parts);
    }

    private void ShowDropOverlay(DragEventArgs e)
    {
        _dragLeaveTimer?.Stop();
        if (Vm is not { } vm)
            return;

        var (usable, count) = Inspect(e.DataTransfer);
        vm.DropIsWarning = !usable;
        vm.DropLinkCount = count;
        vm.IsDropActive = true;
        e.DragEffects = usable ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDragEnter(object? sender, DragEventArgs e) => ShowDropOverlay(e);

    private void OnDragOver(object? sender, DragEventArgs e) => ShowDropOverlay(e);

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        // DragLeave also fires when the pointer moves between child controls; only hide if no DragOver follows.
        _dragLeaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _dragLeaveTimer.Stop();
        _dragLeaveTimer.Tick -= HideDropOverlay;
        _dragLeaveTimer.Tick += HideDropOverlay;
        _dragLeaveTimer.Start();
    }

    private void HideDropOverlay(object? sender, EventArgs e)
    {
        _dragLeaveTimer?.Stop();
        if (Vm is { } vm)
            vm.IsDropActive = false;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        _dragLeaveTimer?.Stop();
        if (Vm is not { } vm)
            return;

        vm.IsDropActive = false;
        var text = new System.Text.StringBuilder();
        string? themeFile = null;
        string? html = null;

        try
        {
            if (e.DataTransfer.Formats.Contains(DataFormat.Text) || e.DataTransfer.Formats.Any(f => IsTextLike(f.Identifier)))
                text.AppendLine(e.DataTransfer.TryGetText());

            html = ReadHtml(e.DataTransfer);

            if (e.DataTransfer.TryGetFiles() is { } files)
            {
                foreach (var file in files)
                {
                    if (file.TryGetLocalPath() is not { } path)
                        continue;

                    var extension = Path.GetExtension(path).ToLowerInvariant();
                    if (extension == ".json")
                        themeFile = path;
                    else if (ListExtensions.Contains(extension) && new FileInfo(path).Length <= 2 * 1024 * 1024)
                        text.AppendLine(await File.ReadAllTextAsync(path));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.ShowToast($"Couldn't read the dropped file: {ex.Message}");
            return;
        }

        if (themeFile is not null)
        {
            // A theme file dropped anywhere opens Appearance and is imported.
            vm.SettingsViewModel.ShowAppearance();
            vm.NavigateToSettingsCommand.Execute(null);
            await vm.SettingsViewModel.ImportThemeAsync(themeFile);
            return;
        }

        var links = LinkExtractor.Extract(text.ToString()).Concat(LinkExtractor.ExtractFromHtml(html))
            .DistinctBy(l => l.AbsoluteUri).ToList();
        if (links.Count == 0)
        {
            vm.ShowToast("No download link found in that item.");
            return;
        }

        vm.NavigateToDownloadsCommand.Execute(null);
        vm.DownloadListViewModel.AddFromText(string.Join('\n', links.Select(l => l.AbsoluteUri)));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
            UpdateGlass();
    }

    private async Task PasteLinksAsync(DownloadListViewModel list)
    {
        try
        {
            var text = await (Clipboard?.TryGetTextAsync() ?? Task.FromResult<string?>(null));
            list.AddFromText(text);
        }
        catch
        {
            // Nothing useful on the clipboard, or it's unavailable - not worth surfacing.
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.K && e.KeyModifiers == KeyModifiers.Control)
        {
            this.GetVisualDescendants().OfType<DownloadListView>().FirstOrDefault()?.FocusSearch();
            e.Handled = true;
            return;
        }

        // Ctrl+V on the Downloads page, outside a text field (which pastes its own text) and with no dialog open,
        // adds the clipboard's links exactly like dropping them: one opens Add download, several open Import downloads.
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control
            && DataContext is MainWindowViewModel { CurrentPageViewModel: DownloadListViewModel { IsAnyDialogOpen: false } pasteTarget }
            && FocusManager?.GetFocusedElement() is not TextBox)
        {
            _ = PasteLinksAsync(pasteTarget);
            e.Handled = true;
            return;
        }

        // Esc on the downloads page clears the selection. Dialogs, menus and text boxes that use Esc
        // mark the event handled first, so this only runs when nothing else claimed it.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None
            && DataContext is MainWindowViewModel { CurrentPageViewModel: DownloadListViewModel list }
            && list.SelectedDownloads.Count > 0)
        {
            list.ClearSelectionCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
