using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Metadata;

namespace AvaDM.UI.Controls;

/// <summary>A row's trailing cells, side by side. Unlike an <see cref="ItemsControl"/>, which builds every cell again when
/// it is given another list, this keeps the cells it has and hands each its new data. The download list reuses its rows
/// while scrolling and sorting, so with an ItemsControl every row on screen rebuilt all of its cells each time (#138).
/// All rows have the same columns in the same order, so a cell is always reused for the same column.</summary>
public sealed class CellsPanel : StackPanel
{
    public static readonly StyledProperty<IReadOnlyList<object>?> ItemsSourceProperty =
        AvaloniaProperty.Register<CellsPanel, IReadOnlyList<object>?>(nameof(ItemsSource));

    public static readonly StyledProperty<IDataTemplate?> ItemTemplateProperty =
        AvaloniaProperty.Register<CellsPanel, IDataTemplate?>(nameof(ItemTemplate));

    private INotifyCollectionChanged? _observed;

    public IReadOnlyList<object>? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    [InheritDataTypeFromItems(nameof(ItemsSource))]
    public IDataTemplate? ItemTemplate
    {
        get => GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsSourceProperty)
        {
            Observe();
            UpdateCells();
        }
        else if (change.Property == ItemTemplateProperty)
        {
            Children.Clear();
            UpdateCells();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Observe();
        UpdateCells();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopObserving();
    }

    private void Observe()
    {
        StopObserving();
        _observed = ItemsSource as INotifyCollectionChanged;
        if (_observed is not null)
            _observed.CollectionChanged += OnItemsChanged;
    }

    private void StopObserving()
    {
        if (_observed is not null)
            _observed.CollectionChanged -= OnItemsChanged;
        _observed = null;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateCells();

    private void UpdateCells()
    {
        if (ItemTemplate is not { } template)
            return;

        var items = ItemsSource;
        var count = items?.Count ?? 0;
        while (Children.Count > count)
            Children.RemoveAt(Children.Count - 1);

        for (var i = 0; i < count; i++)
        {
            if (i < Children.Count)
            {
                Children[i].DataContext = items![i];
            }
            else if (template.Build(items![i]) is { } cell)
            {
                cell.DataContext = items[i];
                Children.Add(cell);
            }
        }
    }
}
