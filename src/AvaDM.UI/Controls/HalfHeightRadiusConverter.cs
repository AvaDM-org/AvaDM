using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace AvaDM.UI.Controls;

/// <summary>Turns a height into a fully-rounded <see cref="CornerRadius"/> (progress bars: radius half the height).</summary>
public sealed class HalfHeightRadiusConverter : IValueConverter
{
    public static readonly HalfHeightRadiusConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double h ? new CornerRadius(h / 2) : new CornerRadius(0);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
