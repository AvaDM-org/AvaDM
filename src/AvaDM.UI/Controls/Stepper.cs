using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;

namespace AvaDM.UI.Controls;

/// <summary>
/// Minus / value / plus control (docs/DESIGN.md section 8, "Stepper"): 36 high, value min-width 44.
/// <see cref="Value"/> is clamped to [<see cref="Minimum"/>, <see cref="Maximum"/>] and moves by
/// <see cref="Increment"/>; <see cref="Suffix"/> (for example " s") is shown after the number.
/// </summary>
[TemplatePart("PART_Minus", typeof(Button))]
[TemplatePart("PART_Plus", typeof(Button))]
public class Stepper : TemplatedControl
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<Stepper, double>(nameof(Value), 0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay, coerce: CoerceValue);

    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<Stepper, double>(nameof(Minimum), 0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<Stepper, double>(nameof(Maximum), 100);

    public static readonly StyledProperty<double> IncrementProperty =
        AvaloniaProperty.Register<Stepper, double>(nameof(Increment), 1);

    public static readonly StyledProperty<int> DecimalPlacesProperty =
        AvaloniaProperty.Register<Stepper, int>(nameof(DecimalPlaces), 0);

    public static readonly StyledProperty<string> SuffixProperty =
        AvaloniaProperty.Register<Stepper, string>(nameof(Suffix), string.Empty);

    public static readonly DirectProperty<Stepper, string> DisplayTextProperty =
        AvaloniaProperty.RegisterDirect<Stepper, string>(nameof(DisplayText), s => s.DisplayText);

    private string _displayText = "0";
    private Button? _minus;
    private Button? _plus;

    static Stepper()
    {
        FocusableProperty.OverrideDefaultValue<Stepper>(true);
    }

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Increment { get => GetValue(IncrementProperty); set => SetValue(IncrementProperty, value); }
    public int DecimalPlaces { get => GetValue(DecimalPlacesProperty); set => SetValue(DecimalPlacesProperty, value); }
    public string Suffix { get => GetValue(SuffixProperty); set => SetValue(SuffixProperty, value); }
    public string DisplayText { get => _displayText; private set => SetAndRaise(DisplayTextProperty, ref _displayText, value); }

    private static double CoerceValue(AvaloniaObject o, double value)
    {
        var s = (Stepper)o;
        var max = Math.Max(s.Minimum, s.Maximum);
        return Math.Clamp(value, s.Minimum, max);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        if (_minus is not null) _minus.Click -= OnMinus;
        if (_plus is not null) _plus.Click -= OnPlus;
        _minus = e.NameScope.Find<Button>("PART_Minus");
        _plus = e.NameScope.Find<Button>("PART_Plus");
        if (_minus is not null) _minus.Click += OnMinus;
        if (_plus is not null) _plus.Click += OnPlus;
        UpdateState();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MinimumProperty || change.Property == MaximumProperty)
            CoerceValue(ValueProperty);
        if (change.Property == ValueProperty || change.Property == MinimumProperty || change.Property == MaximumProperty
            || change.Property == DecimalPlacesProperty || change.Property == SuffixProperty || change.Property == IsEnabledProperty)
            UpdateState();
    }

    protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Avalonia.Input.Key.Up || e.Key == Avalonia.Input.Key.Right) { Step(1); e.Handled = true; }
        else if (e.Key == Avalonia.Input.Key.Down || e.Key == Avalonia.Input.Key.Left) { Step(-1); e.Handled = true; }
    }

    private void OnMinus(object? sender, RoutedEventArgs e) => Step(-1);
    private void OnPlus(object? sender, RoutedEventArgs e) => Step(1);

    private void Step(int direction)
    {
        var next = Math.Round(Value + direction * Increment, Math.Max(DecimalPlaces, 6));
        Value = next;
    }

    private void UpdateState()
    {
        DisplayText = Value.ToString("F" + DecimalPlaces, CultureInfo.InvariantCulture) + Suffix;
        if (_minus is not null) _minus.IsEnabled = IsEnabled && Value > Minimum;
        if (_plus is not null) _plus.IsEnabled = IsEnabled && Value < Maximum;
    }
}
