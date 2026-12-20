using System.Windows.Media;
using Wpf.Ui.Common;

namespace Voidstrap.Models;

public sealed record StatsRing(int Index, SymbolRegular Symbol, string Label, string Value, double Percent, string Caption, Color Color)
{
    public Brush Brush { get; } = CreateBrush(Color);

    private static Brush CreateBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
