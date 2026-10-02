using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AvaDM.UI.Controls;

/// <summary>The ring of the when-finished countdown: a <see cref="TrackBrush"/> circle with a <see cref="Stroke"/> arc
/// over it that drains clockwise from the top as <see cref="Fraction"/> goes from 1 to 0 (4 px, round cap).
/// Content (the seconds left) is put on top by the parent.</summary>
public class CountdownRing : Control
{
    private const double Thickness = 4;

    public static readonly StyledProperty<double> FractionProperty =
        AvaloniaProperty.Register<CountdownRing, double>(nameof(Fraction), 1);

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<CountdownRing, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<CountdownRing, IBrush?>(nameof(TrackBrush));

    static CountdownRing()
    {
        AffectsRender<CountdownRing>(FractionProperty, StrokeProperty, TrackBrushProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<CountdownRing>(false);
    }

    public double Fraction { get => GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
    public IBrush? Stroke { get => GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public IBrush? TrackBrush { get => GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= Thickness)
            return;

        var radius = (size - Thickness) / 2;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        if (TrackBrush is { } track)
            context.DrawEllipse(null, new Pen(track, Thickness), center, radius, radius);

        var fraction = Math.Clamp(Fraction, 0, 1);
        if (Stroke is not { } stroke || fraction <= 0)
            return;

        var pen = new Pen(stroke, Thickness, lineCap: PenLineCap.Round);
        if (fraction >= 0.999)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var start = new Point(center.X, center.Y - radius);
        var angle = fraction * 2 * Math.PI;
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(start, false);
            g.ArcTo(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise);
            g.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }
}
