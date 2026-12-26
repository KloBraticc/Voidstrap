using System.Globalization;
using System.Windows.Data;
using Voidstrap.Resources;

namespace Voidstrap.UI.Converters;

internal sealed class EqualizerPresetNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            "Flat" => Strings.Ui_FastFlags_Texture_Flat,
            "Bass Boost" => Strings.Ui_Sound_Equalizer_BassBoost,
            "Treble Boost" => Strings.Ui_Sound_Equalizer_Treble,
            "Vocal" => Strings.Ui_Music_Vocal,
            "Electronic" => Strings.Ui_Music_Electronic,
            "Classical" => Strings.Ui_Music_Classical,
            "Loudness" => Strings.Ui_Music_Loudness,
            "Custom" => Strings.Common_Custom,
            _ => value?.ToString() ?? string.Empty,
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
