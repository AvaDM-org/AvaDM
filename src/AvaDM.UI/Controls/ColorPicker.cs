using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace AvaDM.UI.Controls;

/// <summary>Shared part of the two colour picker controls: dragging, arrow keys, the focus ring and the handle.</summary>
public abstract class ColorPickerBase : Control
{
    public static readonly StyledProperty<double> HueProperty =
        AvaloniaProperty.Register<ColorPickerBase, double>(nameof(Hue), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<IBrush?> FocusBrushProperty =
        AvaloniaProperty.Register<ColorPickerBase, IBrush?>(nameof(FocusBrush));
    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        AvaloniaProperty.Register<ColorPickerBase, IBrush?>(nameof(BorderBrush));

    private bool _keyboardFocus;

    static ColorPickerBase()
    {
        FocusableProperty.OverrideDefaultValue<ColorPickerBase>(true);
        AffectsRender<ColorPickerBase>(HueProperty, FocusBrushProperty, BorderBrushProperty);
        FocusAdornerProperty.OverrideDefaultValue<ColorPickerBase>(null);
    }

    /// <summary>0 to 360.</summary>
    public double Hue { get => GetValue(HueProperty); set => SetValue(HueProperty, value); }
    public IBrush? FocusBrush { get => GetValue(FocusBrushProperty); set => SetValue(FocusBrushProperty, value); }
    public IBrush? BorderBrush { get => GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }

    /// <summary>The pointer is at this point, as fractions of the control's size (0 to 1).</summary>
    protected abstract void MoveTo(double x, double y);
    /// <summary>An arrow key: -1 / 0 / 1 per axis, times ten with Shift.</summary>
    protected abstract void Nudge(int x, int y);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Pointer.Capture(this);
        Focus();
        Move(e);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (ReferenceEquals(e.Pointer.Captured, this)) Move(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
    }

    private void Move(PointerEventArgs e)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var p = e.GetPosition(this);
        MoveTo(Math.Clamp(p.X / Bounds.Width, 0, 1), Math.Clamp(p.Y / Bounds.Height, 0, 1));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        var (x, y) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if ((x, y) == (0, 0)) return;
        Nudge(x * step, y * step);
        e.Handled = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsFocusedProperty || IsFocused) return;
        _keyboardFocus = false;
        InvalidateVisual();
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardFocus = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        InvalidateVisual();
    }

    protected void DrawFrame(DrawingContext context, double radius)
    {
        context.DrawRectangle(null, new Pen(BorderBrush, 1), new Rect(Bounds.Size).Deflate(0.5), radius, radius);
        if (_keyboardFocus && FocusBrush is { } focus)
            context.DrawRectangle(null, new Pen(focus, 2), new Rect(Bounds.Size).Inflate(3), radius + 3, radius + 3);
    }

    /// <summary>White ring with a dark outline, so it shows on any colour.</summary>
    protected static void DrawHandle(DrawingContext context, Point center, Color fill)
    {
        context.DrawEllipse(new SolidColorBrush(fill), new Pen(new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)), 4), center, 7, 7);
        context.DrawEllipse(null, new Pen(Brushes.White, 2), center, 7, 7);
    }
}

/// <summary>The square of a colour picker: saturation left to right, brightness bottom to top, for one hue.</summary>
public class ColorPlane : ColorPickerBase
{
    public static readonly StyledProperty<double> SaturationProperty =
        AvaloniaProperty.Register<ColorPlane, double>(nameof(Saturation), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ColorPlane, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    static ColorPlane() => AffectsRender<ColorPlane>(SaturationProperty, ValueProperty);

    public double Saturation { get => GetValue(SaturationProperty); set => SetValue(SaturationProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    protected override void MoveTo(double x, double y)
    {
        Saturation = x;
        Value = 1 - y;
    }

    protected override void Nudge(int x, int y)
    {
        Saturation = Math.Clamp(Saturation + x * 0.01, 0, 1);
        Value = Math.Clamp(Value - y * 0.01, 0, 1);
    }

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        const double radius = 10;
        var hue = new HsvColor(1, Hue, 1, 1).ToRgb();
        context.DrawRectangle(Gradient(horizontal: true, Colors.White, hue), null, rect, radius, radius);
        context.DrawRectangle(Gradient(horizontal: false, Color.FromArgb(0, 0, 0, 0), Colors.Black), null, rect, radius, radius);
        DrawFrame(context, radius);
        DrawHandle(context, new Point(Math.Clamp(Saturation * rect.Width, 8, Math.Max(8, rect.Width - 8)),
            Math.Clamp((1 - Value) * rect.Height, 8, Math.Max(8, rect.Height - 8))), new HsvColor(1, Hue, Saturation, Value).ToRgb());
    }

    private static LinearGradientBrush Gradient(bool horizontal, Color from, Color to) => new()
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = horizontal ? new RelativePoint(1, 0, RelativeUnit.Relative) : new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(from, 0), new GradientStop(to, 1)],
    };
}

/// <summary>The hue bar of a colour picker.</summary>
public class HueBar : ColorPickerBase
{
    private static readonly LinearGradientBrush s_rainbow = new()
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = [.. Enumerable.Range(0, 7).Select(i => new GradientStop(new HsvColor(1, i == 6 ? 0 : i * 60, 1, 1).ToRgb(), i / 6.0))],
    };

    // Stops just short of 360, which is the same red as 0 and would throw the handle back to the left end.
    protected override void MoveTo(double x, double y) => Hue = Math.Min(359.9, x * 360);
    protected override void Nudge(int x, int y) => Hue = Math.Clamp(Hue + x - y, 0, 359.9);

    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var radius = rect.Height / 2;
        context.DrawRectangle(s_rainbow, null, rect, radius, radius);
        DrawFrame(context, radius);
        DrawHandle(context, new Point(Math.Clamp(Hue / 360 * rect.Width, radius, Math.Max(radius, rect.Width - radius)), radius),
            new HsvColor(1, Hue, 1, 1).ToRgb());
    }
}
