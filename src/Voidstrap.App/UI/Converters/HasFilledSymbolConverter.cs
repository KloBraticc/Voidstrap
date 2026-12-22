using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Converters;

public sealed class HasFilledSymbolConverter : IValueConverter
{
    private static readonly Lazy<GlyphTypeface?> FilledFont = new(LoadFilledFont);

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not SymbolRegular symbol || symbol == SymbolRegular.Empty)
        {
            return false;
        }
        if (!Enum.TryParse(symbol.ToString(), out SymbolFilled filled))
        {
            return false;
        }
        return FilledFont.Value?.CharacterToGlyphMap.ContainsKey((int)filled) == true;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return Binding.DoNothing;
    }

    private static GlyphTypeface? LoadFilledFont()
    {
        try
        {
            if (Application.Current?.TryFindResource("FluentSystemIconsFilled") is not System.Windows.Media.FontFamily family)
            {
                return null;
            }
            foreach (Typeface typeface in family.GetTypefaces())
            {
                if (typeface.TryGetGlyphTypeface(out GlyphTypeface glyphs))
                {
                    return glyphs;
                }
            }
        }
        catch { }
        return null;
    }
}
