using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

public partial class ThemeDesignerView : UserControl
{
    private ThemeDesignerViewModel? _vm;

    public ThemeDesignerView()
    {
        InitializeComponent();
        HexBox.LostFocus += (_, _) => _vm?.CommitHex();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
            _vm = DataContext as ThemeDesignerViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
        };
    }

    /// <summary>A colour picked in the preview may be scrolled out of the list.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ThemeDesignerViewModel.SelectedToken)) return;
        TokenScroller.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => (b.DataContext as ThemeTokenViewModel)?.Token == _vm?.SelectedToken)?.BringIntoView();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _vm is null) return;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var command = e.Key switch
        {
            Key.Escape => _vm.IsConfirmingDiscard ? _vm.KeepEditingCommand : _vm.BackCommand,
            Key.Z when e.KeyModifiers.HasFlag(KeyModifiers.Control) => shift ? _vm.RedoCommand : _vm.UndoCommand,
            Key.Y when e.KeyModifiers.HasFlag(KeyModifiers.Control) => _vm.RedoCommand,
            Key.S when e.KeyModifiers.HasFlag(KeyModifiers.Control) => (System.Windows.Input.ICommand)_vm.SaveCommand,
            _ => null,
        };
        if (command?.CanExecute(null) != true) return;
        command.Execute(null);
        e.Handled = true;
    }
}
