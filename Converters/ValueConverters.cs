using System;
using System.Globalization;
using System.Windows.Data;

namespace MediaStudio.Converters;

[ValueConversion(typeof(bool), typeof(bool))]
public class InverseBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool booleanValue)
        {
            return !booleanValue;
        }
        return false;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool booleanValue)
        {
            return !booleanValue;
        }
        return false;
    }
}

[ValueConversion(typeof(bool), typeof(System.Windows.Visibility))]
public class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool booleanValue)
        {
            return booleanValue ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        }
        return System.Windows.Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is System.Windows.Visibility visibility)
        {
            return visibility != System.Windows.Visibility.Visible;
        }
        return false;
    }
}

public class ActiveTabAppearanceConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => string.Equals(value as string, parameter as string, StringComparison.Ordinal)
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => Binding.DoNothing;
}

/// <summary>True when the current page belongs to the navigation item named by the second value ("Files" covers the library and download history).</summary>
public class TabMatchesConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var current = values.Length > 0 ? values[0] as string : null;
        var item = values.Length > 1 ? values[1] as string : null;
        if (current == null || item == null) return false;
        return item == "Files" ? current is "Workspace" or "History" : string.Equals(current, item, StringComparison.Ordinal);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Seconds in the view model, "m:ss.fff" (h:mm:ss.fff from one hour) in a time box. Typing "90", "1:30" or "1:02:03.5" all work; anything else leaves the value unchanged.</summary>
public class SecondsToTimeTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double seconds ? MediaStudio.Services.TrimTimelineMath.FormatPrecise(seconds) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => MediaStudio.Services.TrimTimelineMath.TryParseTime(value as string, out var seconds) ? seconds : Binding.DoNothing;
}
