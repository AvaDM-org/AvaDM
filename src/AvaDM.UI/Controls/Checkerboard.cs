using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace AvaDM.UI.Controls;

/// <summary>Drawn under a translucent colour swatch so its opacity shows. The greys are fixed: they stand for "nothing here".</summary>
public class Checkerboard : Control
{
    private const double Cell = 5;
    private static readonly IBrush s_light = new SolidColorBrush(Color.Parse("#D0D0D0")).ToImmutable();
    private static readonly IBrush s_dark = new SolidColorBrush(Color.Parse("#8A8A8A")).ToImmutable();

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<Checkerboard, double>(nameof(CornerRadius));

    public double CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    public override void Render(DrawingContext context)
    {
        // Inset by half a pixel so no light rim shows around the swatch drawn on top.
        var rect = new Rect(Bounds.Size).Deflate(0.5);
        using (context.PushClip(new RoundedRect(rect, CornerRadius)))
        {
            context.FillRectangle(s_light, rect);
            for (var y = 0; y * Cell < rect.Height; y++)
                for (var x = y % 2; x * Cell < rect.Width; x += 2)
                    context.FillRectangle(s_dark, new Rect(x * Cell, y * Cell, Cell, Cell).Translate(rect.Position));
        }
    }
}
