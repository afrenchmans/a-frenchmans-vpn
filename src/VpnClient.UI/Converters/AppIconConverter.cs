using System.Globalization;
using System.Windows.Data;
using VpnClient.UI.Models;
using VpnClient.UI.Services;

namespace VpnClient.UI.Converters;

public sealed class AppIconConverter : IValueConverter
{
    private readonly AppIconService _icons = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is ApplicationInfo app ? _icons.GetIcon(app) ?? _icons.DefaultIcon : null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
