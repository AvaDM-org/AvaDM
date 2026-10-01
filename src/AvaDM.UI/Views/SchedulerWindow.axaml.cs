using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

/// <summary>The Scheduler window (see SchedulerViewModel). Opened modally from the queue picker's "Manage queues…".</summary>
public partial class SchedulerWindow : Window
{
    public SchedulerWindow()
    {
        InitializeComponent();
        AvaDM.UI.Controls.WindowChrome.Attach(this);
        TransparencyLevelHint =
        [
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.Blur,
            WindowTransparencyLevel.Transparent,
        ];

        if (MainWindow.UseSystemDecorations)
        {
            WindowDecorations = WindowDecorations.Full;
            ExtendClientAreaToDecorationsHint = false;
            Background = (Avalonia.Media.IBrush?)Application.Current?.Resources["SolidGlass"];
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SchedulerViewModel vm)
        {
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(SchedulerViewModel.Selected)) return;
                var inOneTime = vm.Selected is not null && vm.OneTime.Contains(vm.Selected);
                if (inOneTime) { QueueList.SelectedItem = null; OneTimeList.SelectedItem = vm.Selected; }
                else { OneTimeList.SelectedItem = null; QueueList.SelectedItem = vm.Selected; }
            };
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
            Classes.Set("opaque", ActualTransparencyLevel == WindowTransparencyLevel.None && !MainWindow.UseSystemDecorations);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is SchedulerViewModel vm)
        {
            if (vm.IsDeleteDialogOpen) vm.CancelDeleteCommand.Execute(null);
            else Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    // The two lists share one selection: picking in one clears the other.
    private void OnQueueSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (QueueList.SelectedItem is QueueItemViewModel item && DataContext is SchedulerViewModel vm)
        {
            OneTimeList.SelectedItem = null;
            vm.Select(item);
        }
    }

    private void OnOneTimeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (OneTimeList.SelectedItem is QueueItemViewModel item && DataContext is SchedulerViewModel vm)
        {
            QueueList.SelectedItem = null;
            vm.Select(item);
        }
    }
}
