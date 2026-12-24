using System.Windows.Media;

namespace Voidstrap.Integrations.Clipper;

internal static class ClipperColors
{
    public static readonly Brush Recording = Create(0xFFFF2B2B);

    public static readonly Brush Buffering = Create(0xFFE05252);

    public static readonly Brush Ready = Create(0xFF4CAF6A);

    public static readonly Brush Waiting = Create(0xFFD4A74A);

    public static readonly Brush Idle = Create(0xFF8A8A90);

    public static Brush Create(uint color)
    {
        SolidColorBrush brush = new(Color.FromArgb((byte)(color >> 24), (byte)(color >> 16), (byte)(color >> 8), (byte)color));
        brush.Freeze();
        return brush;
    }
}
