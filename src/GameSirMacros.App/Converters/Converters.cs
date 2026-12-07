using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace GameSirMacros.App.Converters;

public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null && value.ToString() == parameter.ToString();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true && parameter is not null ? Enum.Parse(targetType, parameter.ToString()!) : Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool v = value switch { bool b => b, null => false, string s => s.Length > 0, int i => i != 0, _ => true };
        return v ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is null) return Visibility.Collapsed;
        // "A|B" = visible for A or B; "!A" = visible for anything but A.
        var p = parameter.ToString()!;
        bool negate = p.StartsWith('!');
        var any = (negate ? p[1..] : p).Split('|');
        return (Array.IndexOf(any, value.ToString()) >= 0) ^ negate ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

public sealed class IntToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => (value?.ToString() == parameter?.ToString()) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Maps <see cref="ViewModels.Health"/> to the theme's status colours.</summary>
public sealed class HealthToBrushConverter : IValueConverter
{
    static readonly System.Windows.Media.Brush Ok = Freeze("#2BD576"), Warn = Freeze("#F5B83D"), Bad = Freeze("#E5323B"), Neutral = Freeze("#5A5A5A");
    static System.Windows.Media.Brush Freeze(string hex)
    {
        var b = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ViewModels.Health.Ok => Ok,
        ViewModels.Health.Warn => Warn,
        ViewModels.Health.Bad => Bad,
        _ => Neutral,
    };
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>bool → one of two texts given as "WhenTrue|WhenFalse".</summary>
public sealed class BoolToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var parts = (parameter as string ?? "|").Split('|');
        return value is true ? parts[0] : parts.Length > 1 ? parts[1] : "";
    }
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>(percent, totalWidth) → width.</summary>
public sealed class PercentWidthConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        double p = values.Length > 0 && values[0] is double d ? d : 0, w = values.Length > 1 && values[1] is double tw ? tw : 0;
        return Math.Max(0, w * Math.Clamp(p, 0, 100) / 100.0);
    }
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Radio button group bound to an int: checked when the value equals the parameter.</summary>
public sealed class IntToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value?.ToString() == parameter?.ToString();
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true && int.TryParse(parameter?.ToString(), out var i) ? i : Binding.DoNothing;
}

/// <summary>Collapsed for null or empty text.</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
