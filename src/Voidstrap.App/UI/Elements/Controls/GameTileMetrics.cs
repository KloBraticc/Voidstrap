using System.Windows;
using System.Windows.Media;
using Voidstrap.UI.ViewModels;

namespace Voidstrap.UI.Elements.Controls;

public sealed class GameTileMetrics : NotifyPropertyChangedViewModel
{
    private const double Radius = 10;

    private double _size;

    public double Size
    {
        get => _size;
        set
        {
            if (!SetProperty(ref _size, value))
                return;
            RectangleGeometry clip = new(new Rect(0, 0, value, value), Radius, Radius);
            clip.Freeze();
            Clip = clip;
            OnPropertyChanged(nameof(Clip));
        }
    }

    public Geometry? Clip { get; private set; }
}
