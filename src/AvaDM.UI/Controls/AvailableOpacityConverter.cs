using System.Globalization;
using Avalonia.Data.Converters;

namespace AvaDM.UI.Controls;

/// <summary>An unavailable link (expired, gone) is drawn at reduced opacity in the Import downloads list.</summary>
public sealed class AvailableOpacityConverter : IValueConverter
{
    public static readonly AvailableOpacityConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 1.0 : 0.6;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
