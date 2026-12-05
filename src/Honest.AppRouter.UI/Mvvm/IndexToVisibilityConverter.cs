using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Honest.AppRouter.UI.Mvvm;

/// <summary>Видимость по совпадению SelectedIndex с параметром (страницы в одном Grid).</summary>
public sealed class IndexToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is int index && parameter is string text && int.TryParse(text, out var target))
        {
            return index == target ? Visibility.Visible : Visibility.Collapsed;
        }

        return Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
