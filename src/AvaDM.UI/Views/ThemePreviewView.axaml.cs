using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaDM.UI.Theming;

namespace AvaDM.UI.Views;

/// <summary>Draws a small AvaDM window in <see cref="EditedTheme"/>'s colours. See the axaml for how.</summary>
public partial class ThemePreviewView : UserControl
{
    /// <summary>The colour tokens a part of the preview is drawn with, separated by spaces, main one first.</summary>
    public static readonly AttachedProperty<string?> TokensProperty =
        AvaloniaProperty.RegisterAttached<ThemePreviewView, Control, string?>("Tokens");
    public static string? GetTokens(Control c) => c.GetValue(TokensProperty);
    public static void SetTokens(Control c, string? value) => c.SetValue(TokensProperty, value);

    public static readonly StyledProperty<ThemeDefinition?> EditedThemeProperty =
        AvaloniaProperty.Register<ThemePreviewView, ThemeDefinition?>(nameof(EditedTheme));
    public static readonly StyledProperty<string?> SelectedTokenProperty =
        AvaloniaProperty.Register<ThemePreviewView, string?>(nameof(SelectedToken), defaultBindingMode: BindingMode.TwoWay);
    /// <summary>The user's glass strength, 0 to 1.</summary>
    public static readonly StyledProperty<double> GlassStrengthProperty =
        AvaloniaProperty.Register<ThemePreviewView, double>(nameof(GlassStrength), 1);

    private readonly List<(Control Control, string[] Tokens)> _parts = [];
    private Control? _hovered;

    public ThemePreviewView()
    {
        InitializeComponent();
        Surround.PointerPressed += OnPressed;
        Surround.PointerMoved += (_, e) => SetHovered(PartAt(e.GetPosition(Surround))?.Control);
        Surround.PointerExited += (_, _) => SetHovered(null);
        Loaded += OnLoaded;
    }

    public ThemeDefinition? EditedTheme { get => GetValue(EditedThemeProperty); set => SetValue(EditedThemeProperty, value); }
    public string? SelectedToken { get => GetValue(SelectedTokenProperty); set => SetValue(SelectedTokenProperty, value); }
    public double GlassStrength { get => GetValue(GlassStrengthProperty); set => SetValue(GlassStrengthProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EditedThemeProperty || change.Property == GlassStrengthProperty) ApplyTheme();
        else if (change.Property == SelectedTokenProperty)
        {
            ApplyTheme(); // the window shows its solid or its glass look while that colour is being edited
            DrawMarks();
        }
    }

    private void OnLoaded(object? sender, EventArgs e)
    {
        _parts.Clear();
        foreach (var control in Scope.GetVisualDescendants().OfType<Control>())
            if (GetTokens(control) is { } tokens) _parts.Add((control, tokens.Split(' ')));
        DrawMarks();
    }

    private void ApplyTheme()
    {
        if (EditedTheme is not { } theme) return;
        var strength = SelectedToken switch { ThemeTokens.Solid => 0, "Glass" => 1, _ => GlassStrength };

        // One new dictionary instead of forty replaced entries: the controls inside re-resolve once per change.
        var resources = new ResourceDictionary();
        foreach (var (token, color) in theme.Colors)
        {
            var effective = token == "Glass" ? ThemeManager.BlendGlass(color, theme.SolidGlass, strength) : color;
            resources[token + "Color"] = effective;
            resources[token] = new SolidColorBrush(effective);
        }
        resources["SolidGlassColor"] = theme.SolidGlass;
        resources["SolidGlass"] = new SolidColorBrush(theme.SolidGlass);
        Scope.Resources = resources;
        Scope.RequestedThemeVariant = theme.Variant;

        // A stand-in desktop in the theme's own hue, so the glass has something to let through.
        var accent = theme.Colors["Accent"];
        var glow = ThemeDefinition.Composite(Color.FromArgb(0x80, accent.R, accent.G, accent.B), theme.SolidGlass);
        Backdrop.Background = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = RelativePoint.BottomRight,
            GradientStops = [new GradientStop(glow, 0), new GradientStop(theme.SolidGlass, 0.55), new GradientStop(glow, 1)],
        };
    }

    private Rect? BoundsOf(Control control) =>
        control.TranslatePoint(default, Surround) is { } at ? new Rect(at, control.Bounds.Size) : null;

    /// <summary>The innermost part under a point: parts are listed outside in, and later ones are drawn on top.</summary>
    private (Control Control, string[] Tokens)? PartAt(Point point)
    {
        for (var i = _parts.Count - 1; i >= 0; i--)
            if (BoundsOf(_parts[i].Control) is { } r && r.Contains(point)) return _parts[i];
        return null;
    }

    /// <summary>Selects the part's main colour; clicking the same part again goes through its other ones.</summary>
    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (PartAt(e.GetPosition(Surround)) is not { } part) return;
        var index = Array.IndexOf(part.Tokens, SelectedToken);
        SelectedToken = part.Tokens[(index + 1) % part.Tokens.Length];
        e.Handled = true;
    }

    private void SetHovered(Control? control)
    {
        if (ReferenceEquals(control, _hovered)) return;
        _hovered = control;
        DrawMarks();
    }

    private void DrawMarks()
    {
        Marks.Children.Clear();
        foreach (var (control, tokens) in _parts)
        {
            var selected = SelectedToken is { } t && tokens.Contains(t);
            if (!selected && !ReferenceEquals(control, _hovered)) continue;
            if (BoundsOf(control) is not { } bounds) continue;

            var r = bounds.Inflate(3).Intersect(new Rect(Surround.Bounds.Size).Deflate(2));
            // White over a dark halo: visible on any theme being edited, whatever the app's own theme is.
            Marks.Children.Add(Mark(r, new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), selected ? 4 : 3));
            Marks.Children.Add(Mark(r, Brushes.White, selected ? 2 : 1));
        }
    }

    private static Rectangle Mark(Rect r, IBrush stroke, double thickness)
    {
        var mark = new Rectangle { Width = r.Width, Height = r.Height, RadiusX = 6, RadiusY = 6, Stroke = stroke, StrokeThickness = thickness };
        Canvas.SetLeft(mark, r.X);
        Canvas.SetTop(mark, r.Y);
        return mark;
    }
}
