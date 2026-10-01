using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.LogicalTree;

namespace AvaDM.UI.Controls;

/// <summary>
/// The shared dialog shell (docs/DESIGN.md section 5): <c>Menu</c>-coloured, radius 18, title top-left with a close
/// button top-right, body, and a footer with a short hint on the left and the buttons on the right (Cancel first,
/// the primary action last). <b>Esc</b> runs <see cref="CloseCommand"/>; <b>Enter</b> or <b>Ctrl+Enter</b> runs
/// <see cref="ConfirmCommand"/> (Enter is left alone while a button has focus).
/// </summary>
public class DialogShell : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<DialogShell, string?>(nameof(Title));
    public static readonly StyledProperty<object?> HeaderExtraProperty = AvaloniaProperty.Register<DialogShell, object?>(nameof(HeaderExtra));
    public static readonly StyledProperty<string?> HintProperty = AvaloniaProperty.Register<DialogShell, string?>(nameof(Hint));
    public static readonly StyledProperty<object?> FooterProperty = AvaloniaProperty.Register<DialogShell, object?>(nameof(Footer));
    public static readonly StyledProperty<ICommand?> CloseCommandProperty = AvaloniaProperty.Register<DialogShell, ICommand?>(nameof(CloseCommand));
    public static readonly StyledProperty<ICommand?> ConfirmCommandProperty = AvaloniaProperty.Register<DialogShell, ICommand?>(nameof(ConfirmCommand));

    public string? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    /// <summary>Content between the title and the close button (the Add download "Import list" menu).</summary>
    public object? HeaderExtra { get => GetValue(HeaderExtraProperty); set => SetValue(HeaderExtraProperty, value); }
    public string? Hint { get => GetValue(HintProperty); set => SetValue(HintProperty, value); }
    public object? Footer { get => GetValue(FooterProperty); set => SetValue(FooterProperty, value); }
    public ICommand? CloseCommand { get => GetValue(CloseCommandProperty); set => SetValue(CloseCommandProperty, value); }
    public ICommand? ConfirmCommand { get => GetValue(ConfirmCommandProperty); set => SetValue(ConfirmCommandProperty, value); }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Focus the first field (or the shell itself so Esc / Enter work at once).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var first = this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible && t.IsEnabled);
            (first as Control ?? this).Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;

        if (e.Key == Key.Escape && CloseCommand?.CanExecute(null) == true)
        {
            CloseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ConfirmCommand?.CanExecute(null) == true
                 && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Source is not Button))
        {
            ConfirmCommand.Execute(null);
            e.Handled = true;
        }
    }
}
