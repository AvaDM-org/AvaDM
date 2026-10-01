#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaDM.UI.Theming;

namespace AvaDM.UI.Debug;

/// <summary>
/// Debug-only developer flags (not compiled into Release):
/// <c>--gallery</c> opens the style gallery instead of the app; <c>--theme &lt;id&gt;</c>, <c>--no-glass</c>
/// pick the look; <c>--shot &lt;file.png&gt;</c> renders the window to a PNG after a short delay over a
/// stand-in wallpaper (so translucent Glass shows) and exits; <c>--size WxH</c> sets the window size.
/// These skip the single-instance lock, so they can run beside a real AvaDM.
/// </summary>
public static class DebugHarness
{
    public static bool IsHarnessRun(string[] args) =>
        args.Contains("--gallery") || args.Contains("--shot");

    public static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Applies --theme / --no-glass to the theme manager.</summary>
    public static void ApplyLook(ThemeManager themes, string[] args)
    {
        if (Arg(args, "--theme") is { } id && themes.Find(id) is { } t) themes.Apply(t);
        if (args.Contains("--no-glass")) themes.SetGlass(false, osTransparency: true);
    }

    public static void ApplySize(Window w, string[] args)
    {
        if (Arg(args, "--size") is { } s && s.Split('x') is [var ws, var hs]
            && double.TryParse(ws, out var width) && double.TryParse(hs, out var height))
        {
            w.Width = width;
            w.Height = height;
        }
    }

    /// <summary>With --shot: after <c>--delay</c> ms (default 1500) saves the window and shuts down.</summary>
    public static void ScheduleShot(Window window, string[] args, IClassicDesktopStyleApplicationLifetime desktop, Visual? target = null)
    {
        var path = Arg(args, "--shot");
        if (path is null) return;
        var delay = int.TryParse(Arg(args, "--delay"), out var d) ? d : 1500;
        DispatcherTimer.RunOnce(() =>
        {
            try { Capture(target ?? window, path); }
            finally { desktop.Shutdown(); }
        }, TimeSpan.FromMilliseconds(delay));
    }

    public static void Capture(Visual window, string path)
    {
        var scale = (window as Window)?.RenderScaling ?? TopLevel.GetTopLevel(window)?.RenderScaling ?? 1;
        var bounds = window.Bounds;
        var size = new PixelSize((int)(bounds.Width * scale), (int)(bounds.Height * scale));
        var dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            // Stand-in wallpaper so the translucent Glass is visible, like the mockups' backdrop.
            var wallpaper = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = dark
                    ? [new GradientStop(Color.Parse("#1F7896"), 0), new GradientStop(Color.Parse("#090E14"), 0.5), new GradientStop(Color.Parse("#6240AA"), 1)]
                    : [new GradientStop(Color.Parse("#BFD9EA"), 0), new GradientStop(Color.Parse("#E8F0F6"), 0.5), new GradientStop(Color.Parse("#C9C2EC"), 1)],
            };
            ctx.DrawRectangle(wallpaper, null, new Rect(0, 0, bounds.Width, bounds.Height));
            // A non-window target (the gallery's scrolled content) has no window background of its own.
            if (window is not Window && Application.Current!.Resources.TryGetValue("Glass", out var glass) && glass is IBrush g)
                ctx.DrawRectangle(g, null, new Rect(0, 0, bounds.Width, bounds.Height));
        }
        bitmap.Render(window);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        bitmap.Save(path);
    }
}
#endif
