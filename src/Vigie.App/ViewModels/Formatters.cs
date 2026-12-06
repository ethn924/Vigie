using System.Globalization;
using System.Windows.Data;
using Vigie.Collectors;

namespace Vigie.App.ViewModels;

/// <summary>Converters usable as {x:Static vm:Formatters.Bytes}.</summary>
public static class Formatters
{
    public static IValueConverter Bytes { get; } = new BytesConverter();

    private sealed class BytesConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
        {
            long l when l > 0 => Units.Bytes(l),
            ulong u when u > 0 => Units.Bytes((long)u),
            int i when i > 0 => Units.Bytes(i),
            _ => "—",
        };

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
