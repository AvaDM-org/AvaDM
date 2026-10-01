using System.Globalization;
using Avalonia.Data.Converters;

namespace AvaDM.UI.Controls;

/// <summary>Maps the Add download probe state ("Ok", "Warn", "Error", "Checking") to the text colour class of its line.</summary>
public sealed class ProbeClassConverter : IValueConverter
{
    public static readonly ProbeClassConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        "Error" => "bad",
        "Warn" => "warn",
        "Checking" => "fg3",
        _ => "fg2",
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
