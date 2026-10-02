using Avalonia;
using Avalonia.Controls;
using AvaDM.UI.ViewModels;
using AvaDM.UI.Views;

namespace AvaDM.UI.Services;

/// <summary>Shows the <see cref="CountdownWindow"/> while <see cref="MainWindowViewModel.Countdown"/> is set and closes it when it ends,
/// whichever way (the window's buttons, the status-bar chip, the tray item, zero). Lives in the host, not in the main window, so the
/// countdown is visible while AvaDM is in the tray.</summary>
public sealed class CountdownWindowHost
{
    /// <summary>Distance from the work area's right and bottom edges (DESIGN.md: 16 to 20 px).</summary>
    private const int EdgeMargin = 20;

    private readonly MainWindow _mainWindow;
    private CountdownWindow? _window;

    public CountdownWindowHost(MainWindow mainWindow, MainWindowViewModel viewModel)
    {
        _mainWindow = mainWindow;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Countdown))
                Update(viewModel.Countdown);
        };
    }

    private void Update(CountdownViewModel? countdown)
    {
        _window?.Close();
        _window = null;
        if (countdown is null)
            return;

        var window = new CountdownWindow { DataContext = countdown };
        _window = window;
        window.Opened += (_, _) => Place(window);
        window.SizeChanged += (_, _) => Place(window);
        // ShowActivated is false in the XAML, so this never takes focus from whatever the user is typing in.
        window.Show();
    }

    /// <summary>Bottom-right of the work area of the screen the main window is on; the primary screen when the main window is hidden (tray).</summary>
    private void Place(CountdownWindow window)
    {
        var screens = window.Screens;
        var screen = (_mainWindow.IsVisible ? screens.ScreenFromWindow(_mainWindow) : null) ?? screens.Primary;
        if (screen is null)
            return;

        var scale = window.RenderScaling;
        var area = screen.WorkingArea;
        var x = area.Right - (int)Math.Round(window.Bounds.Width * scale) - (int)Math.Round(EdgeMargin * scale);
        var y = area.Bottom - (int)Math.Round(window.Bounds.Height * scale) - (int)Math.Round(EdgeMargin * scale);
        window.Position = new PixelPoint(x, y);
    }
}
