using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

public partial class DownloadListView : UserControl
{
    private const double MinColumnWidth = 48;
    private const double DragThreshold = 6;

    private DownloadColumnViewModel? _dragColumn;
    private double _dragStartX;
    private bool _dragging;

    private DownloadColumnViewModel? _resizeColumn;
    private double _resizeStartX;
    private double _resizeStartWidth;

    public DownloadListView()
    {
        InitializeComponent();

        // The header cell is a Button (click = sort); a plain bubbling handler would fire only after the
        // Button already handled the press/release and ran the sort. Tunnelling handlers see the pointer
        // first, so a drag can be recognised and the release swallowed before the Button's click.
        TrailingHeaders.AddHandler(PointerPressedEvent, OnHeaderPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        TrailingHeaders.AddHandler(PointerMovedEvent, OnHeaderPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        TrailingHeaders.AddHandler(PointerReleasedEvent, OnHeaderPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);

        // A right-click on a row that isn't part of the selection selects just that row first, so the
        // context menu (and Remove) act on what the user pointed at.
        Rows.AddHandler(PointerPressedEvent, OnRowsPointerPressed, RoutingStrategies.Tunnel);

        TableScroller.SizeChanged += (_, _) => UpdateTableWidth();
    }

    private DownloadColumnsViewModel? _layout;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_layout is not null)
            _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _layout = (DataContext as DownloadListViewModel)?.Columns;
        if (_layout is not null)
            _layout.PropertyChanged += OnLayoutPropertyChanged;
        UpdateTableWidth();
    }

    private void OnLayoutPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadColumnsViewModel.NameGridLength))
            UpdateTableWidth();
    }

    /// <summary>While Name is flexible the table is exactly as wide as the window (otherwise a long file name,
    /// measured without a width limit, would always force a scrollbar). Once Name is fixed the table takes the
    /// width of its columns, at least the window's, and the scroller scrolls when it is wider.</summary>
    private void UpdateTableWidth()
    {
        var viewport = TableScroller.Bounds.Width;
        if (_layout is null || _layout.NameGridLength.IsStar)
        {
            TableContent.MinWidth = 0;
            TableContent.Width = viewport > 0 ? viewport : double.NaN;
        }
        else
        {
            TableContent.Width = double.NaN;
            TableContent.MinWidth = viewport;
        }
    }

    /// <summary>Ctrl+K: focus the search field.</summary>
    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ----- menus (close the flyout once an item was picked) -----

    /// <summary>Click is raised before the button's Command runs; closing the flyout right away detaches its content and
    /// clears the bound command, so the choice would never apply. Hide once the command has executed.</summary>
    private static void HideAfterCommand(Button owner) =>
        Dispatcher.UIThread.Post(() => owner.Flyout?.Hide());

    private void OnStatusOptionClick(object? sender, RoutedEventArgs e) => HideAfterCommand(StatusButton);

    private void OnTypeOptionClick(object? sender, RoutedEventArgs e) => HideAfterCommand(TypeButton);

    private void OnSortOptionClick(object? sender, RoutedEventArgs e) => HideAfterCommand(SortButton);

    /// <summary>Clipboard button: one link opens Add download prefilled, several open Import downloads.</summary>
    private async void OnPasteClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DownloadListViewModel vm)
            return;

        try
        {
            var text = await (TopLevel.GetTopLevel(this)?.Clipboard?.TryGetTextAsync() ?? Task.FromResult<string?>(null));
            vm.AddFromText(text);
        }
        catch
        {
            // Nothing useful on the clipboard, or it's unavailable - not worth surfacing.
        }
    }

    // ----- rows -----

    private void OnRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        // Double-click: a completed row runs the user's double-click action; anything else opens the detail panel.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>()?.DataContext is not DownloadRowViewModel row)
            return;

        if (row.OpenDownloadCommand.CanExecute(null))
            row.OpenDownloadCommand.Execute(null);
    }

    private void OnRowsPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(Rows).Properties.IsRightButtonPressed)
            return;

        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is { DataContext: DownloadRowViewModel row } item
            && !item.IsSelected && DataContext is DownloadListViewModel vm)
        {
            vm.SelectedDownloads.Clear();
            vm.SelectedDownloads.Add(row);
        }
    }

    /// <summary>Row menu "Speed limit…": opens the popover anchored at the row.</summary>
    private void OnSpeedLimitMenuClick(object? sender, RoutedEventArgs e)
    {
        var target = ((sender as Visual)?.FindAncestorOfType<ContextMenu>())?.PlacementTarget;
        var anchor = target?.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "LimitAnchor");
        if (anchor is not null)
            FlyoutBase.ShowAttachedFlyout(anchor);
    }

    // ----- column-resize grip -----
    // Track the pointer against a stable coordinate space (this control) and set width from the total
    // offset since the press - not an incremental delta, which fed the column's own layout shift back
    // into itself and ran away.

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: DownloadColumnViewModel column } grip
            && e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
        {
            if (DataContext is DownloadListViewModel vm)
                vm.Columns.FreezeNameWidth(NameHeader.Bounds.Width);
            _resizeColumn = column;
            _resizeStartX = e.GetPosition(this).X;
            _resizeStartWidth = column.Id == DownloadColumnId.Name ? NameHeader.Bounds.Width : column.Width;
            e.Pointer.Capture(grip);
            e.Handled = true;
        }
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_resizeColumn is null)
            return;

        var offset = e.GetPosition(this).X - _resizeStartX;
        if (_resizeColumn.Id == DownloadColumnId.Name)
            (DataContext as DownloadListViewModel)?.Columns.SetNameWidth(_resizeStartWidth + offset);
        else
            _resizeColumn.Width = Math.Max(MinColumnWidth, _resizeStartWidth + offset);
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizeColumn is null)
            return;

        _resizeColumn = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    // ----- header drag-to-reorder -----
    // A press that turns into a horizontal drag reorders the column; a press that stays put falls
    // through to the header Button's click-to-sort.

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // A press on the resize grip is a resize, not a reorder.
        if (e.Source is Visual v
            && v.GetSelfAndVisualAncestors().OfType<Border>().Any(b => b.Classes.Contains("colGrip")))
        {
            return;
        }

        if (ColumnFromSource(e.Source) is { CanReorder: true } column
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragColumn = column;
            _dragStartX = e.GetPosition(this).X;
            _dragging = false;
        }
    }

    private void OnHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragColumn is not null && !_dragging
            && Math.Abs(e.GetPosition(this).X - _dragStartX) > DragThreshold)
        {
            _dragging = true;
        }
    }

    private void OnHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragColumn is not null && _dragging && DataContext is DownloadListViewModel vm)
        {
            var target = TrailingHeaderColumnAt(e.GetPosition(TrailingHeaders).X, vm);
            if (target is not null)
                vm.Columns.MoveColumnBefore(_dragColumn, target);

            // Swallow the release so the header Button underneath doesn't also fire its click-to-sort.
            e.Handled = true;
        }

        _dragColumn = null;
        _dragging = false;
    }

    private static DownloadColumnViewModel? ColumnFromSource(object? source) =>
        (source as StyledElement)?.DataContext as DownloadColumnViewModel;

    /// <summary>Which visible trailing column the given x offset (within the trailing-header strip) falls over.</summary>
    private static DownloadColumnViewModel? TrailingHeaderColumnAt(double x, DownloadListViewModel vm)
    {
        var acc = 0.0;
        foreach (var column in vm.Columns.VisibleTrailingColumns)
        {
            acc += column.Width;
            if (x < acc)
                return column;
        }

        return vm.Columns.VisibleTrailingColumns.Count > 0
            ? vm.Columns.VisibleTrailingColumns[^1]
            : null;
    }
}
