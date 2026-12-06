using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Vigie.App.Localization;
using Vigie.Core.Model;

namespace Vigie.App.Converters;

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is Visibility.Visible ^ Invert;
}

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    /// <summary>False: null is collapsed. True: null is visible (placeholder for "no data").</summary>
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var present = value is not null && (value is not string s || s.Length > 0);
        return present ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class CountToVisibilityConverter : IValueConverter
{
    /// <summary>False: visible when the collection or number is non-empty. True: visible when empty.</summary>
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var any = value switch
        {
            int i => i > 0,
            ICollection c => c.Count > 0,
            IEnumerable e => e.GetEnumerator().MoveNext(),
            _ => false,
        };
        return any ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

internal static class StatusBrushes
{
    public static Brush Get(string key) => (Brush)Application.Current.Resources[key];
}

public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        Severity.Critical or Severity.High => StatusBrushes.Get("BadBrush"),
        Severity.Medium or Severity.Low => StatusBrushes.Get("WarnBrush"),
        RecommendationClass.Safe => StatusBrushes.Get("GoodBrush"),
        RecommendationClass.Moderate => StatusBrushes.Get("InfoBrush"),
        RecommendationClass.Advanced => StatusBrushes.Get("WarnBrush"),
        RecommendationClass.NotRecommended => StatusBrushes.Get("BadBrush"),
        RiskLevel.High => StatusBrushes.Get("BadBrush"),
        RiskLevel.Medium => StatusBrushes.Get("WarnBrush"),
        RiskLevel.Low or RiskLevel.None => StatusBrushes.Get("GoodBrush"),
        _ => StatusBrushes.Get("MutedBrush"),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class CoverageToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        Coverage.Detected => StatusBrushes.Get("GoodBrush"),
        Coverage.Partial => StatusBrushes.Get("InfoBrush"),
        Coverage.NotAvailable => StatusBrushes.Get("WarnBrush"),
        Coverage.NotSupported => StatusBrushes.Get("MutedBrush"),
        Coverage.ReadError => StatusBrushes.Get("BadBrush"),
        _ => StatusBrushes.Get("MutedBrush"),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class ScoreToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        int s when s >= 90 => StatusBrushes.Get("GoodBrush"),
        int s when s >= 75 => StatusBrushes.Get("InfoBrush"),
        int s when s >= 50 => StatusBrushes.Get("WarnBrush"),
        int => StatusBrushes.Get("BadBrush"),
        _ => StatusBrushes.Get("MutedBrush"),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Any enum value to its translated label (Strings.resx key "EnumType_Value").</summary>
public sealed class EnumLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is Enum e ? Loc.Enum(e) : value ?? string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
