using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using AvaDM.UI.ViewModels;

namespace AvaDM.UI.Views;

/// <summary>The when-finished countdown window (see <see cref="CountdownViewModel"/>). Shown without taking focus; Esc cancels
/// once it has focus. <see cref="Services.CountdownWindowHost"/> places it and closes it when the countdown ends.</summary>
public partial class CountdownWindow : Window
{
    public CountdownWindow()
    {
        InitializeComponent();
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
            Classes.Set("opaque", ActualTransparencyLevel == WindowTransparencyLevel.None);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is CountdownViewModel countdown)
        {
            countdown.Cancel();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }
}
