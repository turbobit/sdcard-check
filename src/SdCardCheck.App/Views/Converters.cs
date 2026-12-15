using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace SdCardCheck.App.Views;

/// <summary>개수가 0일 때만 보이게 한다(빈 목록 안내문용).</summary>
public sealed class ZeroToVisibleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int n && n == 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
