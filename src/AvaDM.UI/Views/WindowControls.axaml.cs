using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AvaDM.UI.Views;

public partial class WindowControls : UserControl
{
    public WindowControls()
    {
        InitializeComponent();
        IsVisible = !MainWindow.UseSystemDecorations;
    }

    private Window? Host => TopLevel.GetTopLevel(this) as Window;

    private void OnMinimize(object? sender, RoutedEventArgs e)
    {
        if (Host is { } w) w.WindowState = WindowState.Minimized;
    }

    private void OnMaximize(object? sender, RoutedEventArgs e)
    {
        if (Host is { } w)
            w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Host?.Close();
}
