using System.Windows;
using System.Windows.Data;

namespace Voidstrap.UI.Converters;

public sealed class OptionNamesConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        return string.Join(" · ", values.Chunk(2).Where(option => option[1] is Visibility.Visible).Select(option => option[0]));
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
