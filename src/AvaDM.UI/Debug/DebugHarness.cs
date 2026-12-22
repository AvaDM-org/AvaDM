#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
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
        args.Contains("--gallery") || args.Contains("--shot") || args.Contains("--demo");

    public static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Applies --theme / --no-glass to the theme manager.</summary>
    public static void ApplyLook(ThemeManager themes, string[] args)
    {
        if (Arg(args, "--theme") is { } id && themes.Find(id) is { } t) themes.Apply(t);
        if (args.Contains("--no-glass")) themes.SetGlass(0, osTransparency: true);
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

    /// <summary>With <c>--show status|type|sort|limit</c>: puts that dropdown's flyout content into the overlay
    /// layer under its button, because a real popup is a separate surface that a window render doesn't include.</summary>
    public static void ShowFlyoutInline(Window window, string name)
    {
        var buttonName = name switch { "status" => "StatusButton", "type" => "TypeButton", "sort" => "SortButton", "limit" => "LimitChip", "picker" => "PickerButton", _ => null };
        if (buttonName is null) return;
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == buttonName);
        if (button?.Flyout is not Flyout { Content: Control content } flyout) return;
        var layer = OverlayLayer.GetOverlayLayer(window);
        if (layer is null) return;

        flyout.Content = null;
        var origin = button.TranslatePoint(new Point(0, 0), window) ?? default;
        var up = flyout.Placement is PlacementMode.TopEdgeAlignedLeft or PlacementMode.Top;
        var host = new FlyoutPresenter { Content = content, DataContext = button.DataContext };
        Canvas.SetLeft(host, origin.X);
        Canvas.SetTop(host, origin.Y + button.Bounds.Height + 6);
        var canvas = new Canvas { IsHitTestVisible = false };
        canvas.Children.Add(host);
        layer.Children.Add(canvas);
        // Placed after the first layout pass, when the presenter's real size is known (opens upward for the status bar).
        DispatcherTimer.RunOnce(() =>
        {
            if (up) Canvas.SetTop(host, origin.Y - host.Bounds.Height - 6);
        }, TimeSpan.FromMilliseconds(250));
        if (button.Classes.Contains("dropdown")) button.Classes.Add("open");
    }

    /// <summary>Scripted UI state for screenshots: <c>--select 1,2</c> (row indexes) or <c>--select all</c> (timed Select all), <c>--search text</c>,
    /// <c>--show status|type|sort|limit</c>, <c>--page settings</c>.</summary>
    public static void AfterOpened(Window window, ViewModels.MainWindowViewModel vm, string[] args)
    {
        DispatcherTimer.RunOnce(() =>
        {
            var list = vm.DownloadListViewModel;
            if (Arg(args, "--search") is { } search) list.SearchText = search;
            if (Arg(args, "--countdown") is { } cd)
                vm.ShowDebugCountdown(cd switch { "sleep" => Core.QueueFinishedAction.Sleep, "quit" => Core.QueueFinishedAction.QuitApp, _ => Core.QueueFinishedAction.Shutdown });
            if (Arg(args, "--drop") is { } drop)
            {
                vm.DropIsWarning = drop == "nolink";
                vm.DropLinkCount = drop == "link" ? 3 : null;
                vm.IsDropActive = true;
            }
            if (Arg(args, "--status") is { } status && list.StatusOptions.FirstOrDefault(o => o.Label.Equals(status, StringComparison.OrdinalIgnoreCase)) is { } so)
                so.SelectCommand.Execute(null);
            if (Arg(args, "--page") == "settings")
            {
                vm.NavigateToSettingsCommand.Execute(null);
                if (int.TryParse(Arg(args, "--spage"), out var sp)) vm.SettingsViewModel.PageIndex = sp;
                // --designer <theme id> [--token Sel] [--swatch N]: the theme designer on a copy of that theme.
                if (Arg(args, "--designer") is { } designed && vm.SettingsViewModel.ThemeCards.FirstOrDefault(c => c.Theme.Id == designed) is { } card)
                {
                    vm.SettingsViewModel.EditTheme(card);
                    var designer = vm.SettingsViewModel.Designer!;
                    if (Arg(args, "--token") is { } token) designer.SelectedToken = token;
                    if (args.Contains("--light")) designer.VariantIndex = 1;
                    if (int.TryParse(Arg(args, "--swatch"), out var swatch)) designer.UseSwatchCommand.Execute(designer.Swatches[swatch]);
                    if (Arg(args, "--hex") is { } hex) designer.Hex = hex;
                    if (args.Contains("--leave")) designer.BackCommand.Execute(null);
                }
                if (args.Contains("--remove-theme")) vm.SettingsViewModel.RemovingTheme = vm.SettingsViewModel.ThemeCards[^1];
                if (int.TryParse(Arg(args, "--update"), out var us))
                {
                    var settingsVm = vm.SettingsViewModel;
                    settingsVm.LatestUpdateCheck = new Services.UpdateCheckResult(true, "3.1.0", "3.2.0", "https://example.com", Services.UpdateChannel.LinuxAppImage,
                        new Services.GitHubReleaseAsset("AvaDM.AppImage", "https://example.com/a", 34_190_000), null);
                    settingsVm.UpdateTotalBytes = 34_190_000;
                    settingsVm.UpdateBytes = 13_000_000;
                    settingsVm.UpdateSpeedText = "2.1 MB/s";
                    settingsVm.UpdateEtaText = "about 10 s left";
                    settingsVm.UpdateError = "The checksum didn't match the published one. Try again in a few minutes.";
                    settingsVm.FinishMessage = "Opened the release page - update the .deb through your package manager, or download it there.";
                    settingsVm.UpdateState = (ViewModels.UpdateState)us;
                }
            }
        }, TimeSpan.FromMilliseconds(300));

        DispatcherTimer.RunOnce(() =>
        {
            var list = vm.DownloadListViewModel;
            if (Arg(args, "--select") == "all")
            {
                // The header checkbox path, timed: `--select all --many 3000` is the Select all performance check.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                list.SelectAllState = true;
                Console.WriteLine($"[harness] Select all: {list.SelectedDownloads.Count} of {list.FilteredDownloads.Count} rows in {sw.ElapsedMilliseconds} ms");
            }
            else if (Arg(args, "--select") is { } sel)
                foreach (var part in sel.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(part, out var i) && i >= 0 && i < list.FilteredDownloads.Count)
                        list.SelectedDownloads.Add(list.FilteredDownloads[i]);
        }, TimeSpan.FromMilliseconds(800));

        DispatcherTimer.RunOnce(() =>
        {
            var list = vm.DownloadListViewModel;
            if (int.TryParse(Arg(args, "--tab"), out var tab)) list.SetDetailTabCommand.Execute(tab.ToString());
            if (Arg(args, "--dialog") is "add" or "import")
            {
                if (Arg(args, "--dialog") == "add") list.AddDownloadCommand.Execute(null);
                else list.AddFromText(Arg(args, "--url") ?? string.Join('\n', SampleLinks()));
                if (list.ActiveAddDownload is { } add)
                {
                    add.Url = Arg(args, "--url") ?? SampleLinks()[0];
                    ApplyStartFlags(add.StartOptions);
                    if (args.Contains("--advanced")) add.IsAdvancedExpanded = true;
                    // Presses Add, e.g. to show the conflict panel for a --url whose file name is taken.
                    if (args.Contains("--submit"))
                        DispatcherTimer.RunOnce(() => add.SubmitCommand.Execute(null), TimeSpan.FromMilliseconds(500));
                }
                else if (list.ActiveBulkImport is { } bulk)
                {
                    ApplyStartFlags(bulk.StartOptions);
                    if (args.Contains("--advanced")) bulk.IsAdvancedExpanded = true;
                }

                void ApplyStartFlags(ViewModels.StartOptionsViewModel start)
                {
                    if (Arg(args, "--startmode") is { } sm && int.TryParse(sm, out var smi)) start.StartModeIndex = smi;
                    if (args.Contains("--pickdate")) start.IsPickingDate = true;
                }
            }
            else if (Arg(args, "--dialog") is { } dialog && list.SelectedDownloads.FirstOrDefault() is { } row)
            {
                switch (dialog)
                {
                    case "cancel": row.CancelCommand.Execute(null); break;
                    case "remove": row.RemoveCommand.Execute(null); break;
                    case "delete": row.DeleteFilesCommand.Execute(null); break;
                    case "add": list.AddDownloadCommand.Execute(null); break;
                    case "import": list.AddFromText(string.Join('\n', SampleLinks())); break;
                }
            }
        }, TimeSpan.FromMilliseconds(1000));

        DispatcherTimer.RunOnce(() =>
        {
            if (!args.Contains("--scheduler")) return;
            var lifetime = (IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            if (lifetime.Windows.OfType<Views.SchedulerWindow>().FirstOrDefault()?.DataContext is not ViewModels.SchedulerViewModel svm) return;
            if (int.TryParse(Arg(args, "--queue"), out var qi) && qi < svm.Queues.Count) svm.Select(svm.Queues[qi]);
            if (args.Contains("--delete")) svm.AskDeleteCommand.Execute(null);
        }, TimeSpan.FromMilliseconds(2600));

        DispatcherTimer.RunOnce(() =>
        {
            if (Arg(args, "--show") is { } show) ShowFlyoutInline(window, show);
            if (Arg(args, "--focus") is { } focus)
            {
                // Keyboard focus ring check: focus the named control the way Tab would.
                var target = window.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == focus)
                    ?? window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains(focus) && b.IsEffectivelyVisible);
                target?.Focus(Avalonia.Input.NavigationMethod.Tab);
            }
        }, TimeSpan.FromMilliseconds(1100));
    }

    private static string[] SampleLinks()
    {
        var b = $"http://127.0.0.1:{DemoData.Port}";
        return
        [
            $"{b}/blender-5.2.2-linux-x64.tar.xz",
            $"{b}/fedora-44-workstation-live.iso",
            $"{b}/Sintel_4K_Open_Movie_Remastered_Collection_2010.part2.zip",
            $"{b}/expired/old-installer-2019.exe",
            $"{b}/debian-13.1.0-amd64-netinst.iso",
        ];
    }

    /// <summary>With --shot: after <c>--delay</c> ms (default 1500) saves the window and shuts down.</summary>
    public static void ScheduleShot(Window window, string[] args, IClassicDesktopStyleApplicationLifetime desktop, Visual? target = null)
    {
        var path = Arg(args, "--shot");
        if (path is null) return;
        var delay = int.TryParse(Arg(args, "--delay"), out var d) ? d : 1500;
        DispatcherTimer.RunOnce(() =>
        {
            try
            {
                // With --scheduler the Scheduler window is the one to capture (--queue N picks its selected queue).
                Visual shot = target ?? window;
                if (args.Contains("--scheduler") && desktop.Windows.OfType<Views.SchedulerWindow>().FirstOrDefault() is { } sw)
                {
                    shot = sw;
                }

                Capture(shot, path);

                // --countdown also saves the separate countdown window next to the main shot (<name>.countdown.png).
                if (args.Contains("--countdown") && desktop.Windows.OfType<Views.CountdownWindow>().FirstOrDefault() is { } cw)
                    Capture(cw, Path.ChangeExtension(path, ".countdown.png"));
            }
            finally { desktop.Shutdown(); }
        }, TimeSpan.FromMilliseconds(delay));
    }

    public static void Capture(Visual window, string path)
    {
        var scale = (window as Window)?.RenderScaling ?? TopLevel.GetTopLevel(window)?.RenderScaling ?? 1;
        var bounds = window.Bounds;
        var size = new PixelSize((int)(bounds.Width * scale), (int)(bounds.Height * scale));
        var dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var dpi = new Vector(96 * scale, 96 * scale);
        var wallpaper = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = dark
                ? [new GradientStop(Color.Parse("#1F7896"), 0), new GradientStop(Color.Parse("#090E14"), 0.5), new GradientStop(Color.Parse("#6240AA"), 1)]
                : [new GradientStop(Color.Parse("#BFD9EA"), 0), new GradientStop(Color.Parse("#E8F0F6"), 0.5), new GradientStop(Color.Parse("#C9C2EC"), 1)],
        };

        // The stand-in wallpaper has to be painted by the window itself: text drawn onto transparent pixels
        // and composited afterwards gets fringed, and Render clears the target first.
        using var bitmap = new RenderTargetBitmap(size, dpi);
        if (window is Window w)
        {
            var old = w.Background;
            w.Background = wallpaper;
            try { bitmap.Render(window); }
            finally { w.Background = old; }
        }
        else
        {
            var host = window as Control;
            var old = (host as Panel)?.Background;
            if (host is Panel panel)
            {
                var glass = Application.Current!.Resources.TryGetValue("Glass", out var gv) ? gv as IBrush : null;
                panel.Background = new SolidColorBrush(Color.Parse(dark ? "#11161D" : "#F3F7FA"));
                _ = glass;
            }
            try { bitmap.Render(window); }
            finally { if (host is Panel p2) p2.Background = old; }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
#pragma warning disable CS0618 // the replacement overload takes an abstract options type with no public implementation in this version
        bitmap.Save(path, (int?)null);
#pragma warning restore CS0618
    }
}
#endif
