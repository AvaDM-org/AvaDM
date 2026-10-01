using Avalonia;
using Avalonia.Controls;

namespace AvaDM.UI.Controls;

/// <summary>
/// Attached <c>StyleClass.Value</c>: sets one style class on a control from a bound string, replacing the
/// previous one. Lets a view model say "accent" / "warn" / "bad" (see Styles/Text.axaml) without ever
/// holding a brush, so the colour still follows a runtime theme change.
/// </summary>
public static class StyleClass
{
    public static readonly AttachedProperty<string?> ValueProperty =
        AvaloniaProperty.RegisterAttached<StyledElement, string?>("Value", typeof(StyleClass));

    static StyleClass()
    {
        ValueProperty.Changed.AddClassHandler<StyledElement>((element, e) =>
        {
            if (e.OldValue is string old && old.Length > 0)
                element.Classes.Remove(old);
            if (e.NewValue is string value && value.Length > 0)
                element.Classes.Add(value);
        });
    }

    public static string? GetValue(StyledElement element) => element.GetValue(ValueProperty);
    public static void SetValue(StyledElement element, string? value) => element.SetValue(ValueProperty, value);
}
