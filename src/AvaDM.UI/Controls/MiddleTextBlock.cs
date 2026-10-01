using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AvaDM.UI.Controls;

/// <summary>
/// Single-line text that truncates in the middle (docs/DESIGN.md section 4): when the text doesn't fit it
/// keeps the last <see cref="TailLength"/> characters visible after an ellipsis, so extensions and
/// part numbers never disappear ("Ubuntu-24.04.1-desktop-am…4.iso"). Avalonia's TextTrimming only
/// trims at the end, hence this control.
/// </summary>
public class MiddleTextBlock : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        TextBlock.TextProperty.AddOwner<MiddleTextBlock>();

    public static readonly StyledProperty<int> TailLengthProperty =
        AvaloniaProperty.Register<MiddleTextBlock, int>(nameof(TailLength), 14);

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<MiddleTextBlock>();

    public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<MiddleTextBlock>();
    public static readonly StyledProperty<FontFamily> FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner<MiddleTextBlock>();
    public static readonly StyledProperty<FontWeight> FontWeightProperty = TextElement.FontWeightProperty.AddOwner<MiddleTextBlock>();
    public static readonly StyledProperty<FontStyle> FontStyleProperty = TextElement.FontStyleProperty.AddOwner<MiddleTextBlock>();

    static MiddleTextBlock()
    {
        AffectsMeasure<MiddleTextBlock>(TextProperty, TailLengthProperty, FontSizeProperty, FontFamilyProperty, FontWeightProperty);
        AffectsRender<MiddleTextBlock>(TextProperty, TailLengthProperty, ForegroundProperty, FontSizeProperty, FontFamilyProperty, FontWeightProperty);
    }

    public string? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public int TailLength { get => GetValue(TailLengthProperty); set => SetValue(TailLengthProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontFamily FontFamily { get => GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStyle FontStyle { get => GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }

    private FormattedText Format(string text) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight), FontSize, Foreground);

    protected override Size MeasureOverride(Size availableSize)
    {
        // Wants the full text width, but never more than offered, so the column's width decides.
        var full = Format(Text ?? string.Empty);
        var width = double.IsInfinity(availableSize.Width) ? full.WidthIncludingTrailingWhitespace : Math.Min(full.WidthIncludingTrailingWhitespace, availableSize.Width);
        return new Size(width, full.Height);
    }

    /// <summary>The text that fits in <paramref name="width"/>: unchanged, or head + "…" + tail.</summary>
    internal string Fit(double width)
    {
        var text = Text ?? string.Empty;
        if (text.Length == 0 || Format(text).WidthIncludingTrailingWhitespace <= width) return text;

        var tail = Math.Min(TailLength, Math.Max(1, text.Length - 1));
        var tailText = text[^tail..];
        var lo = 0;
        var hi = text.Length - tail;
        // Largest head length that still fits (binary search; text width is monotonic in head length).
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            var candidate = text[..mid].TrimEnd() + "…" + tailText;
            if (Format(candidate).WidthIncludingTrailingWhitespace <= width) lo = mid; else hi = mid - 1;
        }
        return text[..lo].TrimEnd() + "…" + tailText;
    }

    public override void Render(DrawingContext context)
    {
        if (Foreground is null) return;
        var shown = Fit(Bounds.Width);
        if (shown.Length == 0) return;
        context.DrawText(Format(shown), new Point(0, 0));
    }
}
