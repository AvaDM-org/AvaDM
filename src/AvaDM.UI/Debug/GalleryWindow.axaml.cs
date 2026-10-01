using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using AvaDM.UI.Controls;
using AvaDM.UI.Theming;

namespace AvaDM.UI.Debug;

/// <summary>Debug-only style gallery (<c>--gallery</c>). See GalleryWindow.axaml.</summary>
public partial class GalleryWindow : Window
{
    private readonly ThemeManager? _themes;

    public GalleryWindow() => InitializeComponent();

    /// <summary>The whole scrolled content, for full-height screenshots (--full).</summary>
    public Visual CaptureRoot => this.FindControl<StackPanel>("Root")!;

    /// <summary>Scrolls the page (the --scroll flag) so long pages can be captured in window-sized pieces.</summary>
    public void ScrollTo(double y) => this.FindControl<ScrollViewer>("Scroller")!.Offset = new Vector(0, y);

    public GalleryWindow(ThemeManager themes) : this()
    {
        _themes = themes;
        this.FindControl<Button>("DarkButton")!.Click += (_, _) => Switch("dark-glass");
        this.FindControl<Button>("FrostButton")!.Click += (_, _) => Switch("frost");
        this.FindControl<ToggleSwitch>("GlassSwitch")!.IsCheckedChanged += (_, e) =>
            _themes.SetGlass(((ToggleSwitch)e.Source!).IsChecked == true, osTransparency: false);
        BuildIcons();
        Rebuild();
        themes.Changed += Rebuild;
    }

    private static IBrush? Res(string key) => Application.Current!.Resources.TryGetValue(key, out var v) ? v as IBrush : null;

    private void Switch(string id)
    {
        if (_themes?.Find(id) is { } t) _themes.Apply(t);
    }

    private void BuildIcons()
    {
        var list = this.FindControl<ItemsControl>("IconList")!;
        var items = new List<Control>();
        var dict = Application.Current!.Resources.MergedDictionaries.OfType<ResourceDictionary>();
        foreach (var d in dict)
            foreach (var (key, value) in d)
                if (key is string k && k.StartsWith("Icon") && value is Geometry g)
                    items.Add(new StackPanel
                    {
                        Width = 84, Margin = new Thickness(0, 0, 0, 12), Spacing = 6,
                        Children =
                        {
                            new Icon { Data = g, Size = 24, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Res("Fg") },
                            new TextBlock { Text = k[4..], Classes = { "helper" }, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center },
                        },
                    });
        list.ItemsSource = items;
    }

    private void Rebuild()
    {
        if (_themes is null) return;
        var theme = _themes.Current;

        var tokens = new List<Control>();
        foreach (var (name, color) in theme.Colors)
            tokens.Add(new StackPanel
            {
                Width = 110, Margin = new Thickness(0, 0, 8, 8), Spacing = 4,
                Children =
                {
                    new Border { Height = 36, CornerRadius = new CornerRadius(8), BorderBrush = Res("Line"), BorderThickness = new Thickness(1), Background = new SolidColorBrush(color) },
                    new TextBlock { Text = name, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = color.ToString(), Classes = { "helper" }, FontSize = 10 },
                },
            });
        this.FindControl<ItemsControl>("TokenList")!.ItemsSource = tokens;

        var rows = ContrastReport.Compute(theme);
        var failing = rows.Count(r => !r.Passes);
        this.FindControl<TextBlock>("ContrastSummary")!.Text =
            $"{theme.Name}: {rows.Count - failing} of {rows.Count} pairs reach 4.5:1; {failing} below (reported, not enforced).";
        var list = new List<Control>();
        foreach (var r in rows)
            list.Add(new TextBlock
            {
                Text = $"{r.Text,-4} on {r.Surface,-34} {r.Ratio,5:0.00}:1  {(r.Passes ? "ok" : "BELOW 4.5")}",
                FontFamily = FontFamily.Parse("monospace"), FontSize = 11,
                Classes = { r.Passes ? "fg2" : "bad" },
            });
        this.FindControl<ItemsControl>("ContrastList")!.ItemsSource = list;
    }
}
