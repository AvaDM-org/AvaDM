using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

public partial class StartOptionsView : UserControl
{
    public StartOptionsView()
    {
        InitializeComponent();
    }

    /// <summary>The queue picker flyout starts on its list page.</summary>
    private void OnPickerOpened(object? sender, EventArgs e)
    {
        if (DataContext is StartOptionsViewModel viewModel)
            viewModel.IsPickingDate = false;
    }

    /// <summary>A queue, preset or picked time was chosen: close the picker flyout. Click fires before the button's
    /// Command; hide after it has run or the closing popup drops the command.</summary>
    private void OnPickerChoiceClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => PickerButton.Flyout?.Hide());
}
