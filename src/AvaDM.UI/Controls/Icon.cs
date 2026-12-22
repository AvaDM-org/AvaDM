using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AvaDM.UI.Controls;

/// <summary>
/// Draws one of the stroke icons from Controls/Icons.axaml: a geometry on a 24-unit grid drawn as a
/// 1.8-unit stroke with round caps and joins, scaled to <see cref="Size"/> (stroke scales with it, as
/// in the mockups). Colour comes from the inherited Foreground, so it follows a Button's states.
/// </summary>
public class Icon : Control
{
    private const double Grid = 24;
    private const double StrokeWidth = 1.8;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<Icon, double>(nameof(Size), 16);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<Icon>();

    /// <summary>Icon by key without the "Icon" prefix ("Check", "Alert"), for icons chosen by a view model.
    /// Resolved against the application resources; null or an unknown key draws nothing.</summary>
    public static readonly StyledProperty<string?> GlyphProperty =
        AvaloniaProperty.Register<Icon, string?>(nameof(Glyph));

    static Icon()
    {
        AffectsMeasure<Icon>(SizeProperty);
        AffectsRender<Icon>(DataProperty, SizeProperty, ForegroundProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<Icon>(false);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != GlyphProperty)
            return;
        if (Glyph is null)
            ClearValue(DataProperty); // it had one: don't keep drawing it
        else
            ResolveGlyph();
    }

    protected override void OnAttachedToLogicalTree(Avalonia.LogicalTree.LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        ResolveGlyph();
    }

    private void ResolveGlyph()
    {
        if (Glyph is { Length: > 0 } glyph && this.TryFindResource("Icon" + glyph, ActualThemeVariant, out var value) && value is Geometry g)
            Data = g;
        else if (Glyph is not null)
            Data = null;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (Data is null || Foreground is null) return;
        var scale = Size / Grid;
        var pen = new Pen(Foreground, StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            context.DrawGeometry(null, pen, Data);
    }
}
