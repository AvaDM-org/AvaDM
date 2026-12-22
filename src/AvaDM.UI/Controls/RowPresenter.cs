using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;

namespace AvaDM.UI.Controls;

/// <summary>Shows a list row and keeps its controls when the row is reused for another item. A list clears a row and takes
/// it out of the tree before reusing it, and a plain <see cref="ContentPresenter"/> drops its child when that happens,
/// so every row on screen was built from scratch on each sort and while scrolling (#138). This one builds the row's
/// controls once and only gives them the next item.</summary>
public sealed class RowPresenter : ContentPresenter
{
    public static readonly StyledProperty<object?> RowProperty =
        AvaloniaProperty.Register<RowPresenter, object?>(nameof(Row));

    public static readonly StyledProperty<IDataTemplate?> RowTemplateProperty =
        AvaloniaProperty.Register<RowPresenter, IDataTemplate?>(nameof(RowTemplate));

    private Control? _view;
    private IDataTemplate? _viewTemplate;

    protected override Type StyleKeyOverride => typeof(ContentPresenter);

    public object? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public IDataTemplate? RowTemplate
    {
        get => GetValue(RowTemplateProperty);
        set => SetValue(RowTemplateProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RowProperty || change.Property == RowTemplateProperty)
            ShowRow();
    }

    private void ShowRow()
    {
        // One of them is empty while the list clears the row or fills it again: keep what is there.
        if (Row is not { } row || RowTemplate is not { } template)
            return;

        if (_view is null || _viewTemplate != template)
        {
            var view = template.Build(row);
            if (view is null)
                return;

            view.DataContext = row;
            (_view, _viewTemplate) = (view, template);
            Content = view;
        }
        else
        {
            _view.DataContext = row;
        }
    }
}
