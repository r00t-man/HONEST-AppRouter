using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Honest.AppRouter.UI.Mvvm;

/// <summary>bool → Visibility (обратный).</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Collapsed;
}

/// <summary>bool → GridLength (для сворачивания боковой панели).</summary>
public sealed class BoolToWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var collapsed = value is true;
        return new GridLength(collapsed ? 68 : 248);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Значение → «да/нет» для таблиц настроек.</summary>
public sealed class BoolToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var parts = (parameter as string ?? "Да|Нет").Split('|');
        return value is true ? parts[0] : parts.Length > 1 ? parts[1] : string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
