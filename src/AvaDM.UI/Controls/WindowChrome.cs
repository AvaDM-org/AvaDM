using Avalonia.Controls.Chrome;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AvaDM.UI.Controls;

/// <summary>Drives move, resize and double-click-to-maximize for a borderless window. Avalonia only acts on
/// <c>WindowDecorationProperties.ElementRole</c> on some platforms; on Linux the resize cursor shows but the
/// press is ignored, so the roles are honoured here with <c>BeginMoveDrag</c> / <c>BeginResizeDrag</c>.
/// Interactive controls (buttons, text boxes) handle the press themselves and never reach this.</summary>
public static class WindowChrome
{
    public static void Attach(Window window)
    {
        if (MainWindow.UseSystemDecorations) return;
        window.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Bubble);
    }

    private static void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Window window || e.Handled) return;
        if (!e.GetCurrentPoint(window).Properties.IsLeftButtonPressed) return;

        for (var visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            var role = WindowDecorationProperties.GetElementRole(visual);
            if (role == WindowDecorationsElementRole.None) continue;

            var maximized = window.WindowState == WindowState.Maximized;
            switch (role)
            {
                case WindowDecorationsElementRole.TitleBar:
                    if (e.ClickCount == 2 && window.CanMaximize)
                        window.WindowState = maximized ? WindowState.Normal : WindowState.Maximized;
                    else if (e.ClickCount == 1)
                        window.BeginMoveDrag(e);
                    break;
                case WindowDecorationsElementRole.ResizeN: Resize(window, WindowEdge.North, e); break;
                case WindowDecorationsElementRole.ResizeS: Resize(window, WindowEdge.South, e); break;
                case WindowDecorationsElementRole.ResizeE: Resize(window, WindowEdge.East, e); break;
                case WindowDecorationsElementRole.ResizeW: Resize(window, WindowEdge.West, e); break;
                case WindowDecorationsElementRole.ResizeNE: Resize(window, WindowEdge.NorthEast, e); break;
                case WindowDecorationsElementRole.ResizeNW: Resize(window, WindowEdge.NorthWest, e); break;
                case WindowDecorationsElementRole.ResizeSE: Resize(window, WindowEdge.SouthEast, e); break;
                case WindowDecorationsElementRole.ResizeSW: Resize(window, WindowEdge.SouthWest, e); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
    }

    private static void Resize(Window window, WindowEdge edge, PointerPressedEventArgs e)
    {
        if (window.CanResize && window.WindowState == WindowState.Normal)
            window.BeginResizeDrag(edge, e);
    }
}
