using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Voidstrap.UI;

internal sealed class LinuxOverlayShape
{
    private const double SolidAlpha = 0.35;

    private const double StrongGradientShare = 0.8;

    private const int GradientSteps = 64;

    private const double PixelTolerance = 0.01;

    private readonly List<Rect> _boxes = [];

    private readonly List<(int X, int Y, int Width, int Height)> _rows = [];

    public static List<(int X, int Y, int Width, int Height)> Measure(FrameworkElement root, double scale, Rect visible)
    {
        LinuxOverlayShape shape = new();
        shape.Collect(root, new Matrix(scale, 0, 0, scale, 0, 0), 1, visible);
        return shape._rows;
    }

    private void Collect(Visual visual, Matrix place, double opacity, Rect visible)
    {
        if (visual is UIElement element)
        {
            opacity *= element.Opacity;
            if (!element.IsVisible || opacity < SolidAlpha)
                return;
            if (element.ClipToBounds || element is ScrollContentPresenter)
                visible.Intersect(Rect.Transform(new Rect(element.RenderSize), place));
            if (element.Clip is { } clip)
                visible.Intersect(Rect.Transform(clip.Bounds, place));
            if (visible.IsEmpty)
                return;
            AddElement(element, place, opacity, visible);
        }
        int children = VisualTreeHelper.GetChildrenCount(visual);
        for (int index = 0; index < children; index++)
        {
            if (VisualTreeHelper.GetChild(visual, index) is not Visual child)
                continue;
            Matrix placed = VisualTreeHelper.GetTransform(child)?.Value ?? Matrix.Identity;
            Vector offset = VisualTreeHelper.GetOffset(child);
            placed.Translate(offset.X, offset.Y);
            placed.Append(place);
            Collect(child, placed, opacity, visible);
        }
    }

    private void AddElement(UIElement element, Matrix place, double opacity, Rect visible)
    {
        Size size = element.RenderSize;
        switch (element)
        {
            case Border border:
                Brush? edge = border.BorderThickness == default ? null : border.BorderBrush;
                AddBox(size, border.Background, edge, border.CornerRadius, place, opacity, visible);
                break;
            case Panel panel:
                AddBox(size, panel.Background, null, default, place, opacity, visible);
                break;
            case Rectangle rectangle:
                AddBox(size, rectangle.Fill, rectangle.Stroke, new CornerRadius(rectangle.RadiusX), place, opacity, visible);
                break;
            case Ellipse ellipse:
                AddBox(size, ellipse.Fill, ellipse.Stroke, new CornerRadius(Math.Min(size.Width, size.Height) / 2), place, opacity, visible);
                break;
            case Shape shape:
                AddBox(size, shape.Fill, shape.Stroke, default, place, opacity, visible);
                break;
            case Image { Source: not null } image:
                double corner = image.Clip switch
                {
                    EllipseGeometry circle => Math.Min(circle.RadiusX, circle.RadiusY),
                    RectangleGeometry rounded => rounded.RadiusX,
                    _ => 0,
                };
                AddPart(new Rect(size), new CornerRadius(corner), place, visible);
                break;
            case TextBlock text when !string.IsNullOrEmpty(text.Text):
                AddBox(size, text.Background, text.Foreground, default, place, opacity, visible);
                break;
            case not (Control or Decorator or ContentPresenter or TextBlock or Image):
                AddPart(VisualTreeHelper.GetContentBounds(element), default, place, visible);
                break;
        }
    }

    private void AddBox(Size size, Brush? fill, Brush? edge, CornerRadius corners, Matrix place, double opacity, Rect visible)
    {
        Rect part = new(size);
        if (Alpha(edge) * opacity < SolidAlpha)
        {
            if (Alpha(fill) * opacity < SolidAlpha)
                return;
            if (fill is LinearGradientBrush gradient)
                part = StrongPart(gradient, size);
        }
        AddPart(part, part.Size == size ? corners : default, place, visible);
    }

    private void AddPart(Rect part, CornerRadius corners, Matrix place, Rect visible)
    {
        if (part.IsEmpty || part.Width <= 0 || part.Height <= 0)
            return;
        Rect placed = Rect.Transform(part, place);
        int left = (int)Math.Floor(placed.Left + PixelTolerance);
        int top = (int)Math.Floor(placed.Top + PixelTolerance);
        int right = (int)Math.Ceiling(placed.Right - PixelTolerance);
        int bottom = (int)Math.Ceiling(placed.Bottom - PixelTolerance);
        if (right <= left || bottom <= top)
            return;
        Rect box = new(left, top, right - left, bottom - top);
        if (_boxes.Exists(other => other.Contains(box)))
            return;
        _boxes.Add(box);

        double scale = placed.Width / part.Width;
        double limit = Math.Min(box.Width, box.Height) / 2;
        double topLeft = Math.Min(corners.TopLeft * scale, limit);
        double topRight = Math.Min(corners.TopRight * scale, limit);
        double bottomLeft = Math.Min(corners.BottomLeft * scale, limit);
        double bottomRight = Math.Min(corners.BottomRight * scale, limit);
        int upper = (int)Math.Ceiling(Math.Max(topLeft, topRight));
        int lower = (int)Math.Ceiling(Math.Max(bottomLeft, bottomRight));
        for (int row = 0; row < upper; row++)
            AddRow(left + Inset(topLeft, row), top + row, right - Inset(topRight, row), top + row + 1, visible);
        AddRow(left, top + upper, right, bottom - lower, visible);
        for (int row = 0; row < lower; row++)
            AddRow(left + Inset(bottomLeft, row), bottom - row - 1, right - Inset(bottomRight, row), bottom - row, visible);
    }

    private void AddRow(int left, int top, int right, int bottom, Rect visible)
    {
        left = Math.Max(left, (int)Math.Floor(visible.Left));
        top = Math.Max(top, (int)Math.Floor(visible.Top));
        right = Math.Min(right, (int)Math.Ceiling(visible.Right));
        bottom = Math.Min(bottom, (int)Math.Ceiling(visible.Bottom));
        if (right > left && bottom > top)
            _rows.Add((left, top, right - left, bottom - top));
    }

    private static int Inset(double radius, int row)
    {
        double away = radius - row - 0.5;
        return away <= 0 ? 0 : (int)Math.Round(radius - Math.Sqrt(Math.Max(0, radius * radius - away * away)));
    }

    private static double Alpha(Brush? brush) =>
        brush switch
        {
            null or ImageBrush { ImageSource: null } => 0,
            SolidColorBrush solid => solid.Color.A / 255d * solid.Opacity,
            GradientBrush gradient => gradient.GradientStops.Count == 0 ? 0 : gradient.GradientStops.Max(static stop => stop.Color.A) / 255d * gradient.Opacity,
            _ => brush.Opacity,
        };

    private static double AlphaAt(GradientBrush brush, double offset)
    {
        GradientStop? before = null;
        GradientStop? after = null;
        foreach (GradientStop stop in brush.GradientStops)
        {
            if (stop.Offset <= offset && (before == null || stop.Offset >= before.Offset))
                before = stop;
            if (stop.Offset >= offset && (after == null || stop.Offset <= after.Offset))
                after = stop;
        }
        before ??= after;
        after ??= before;
        if (before == null || after == null)
            return 0;
        double span = after.Offset - before.Offset;
        double share = span <= 0 ? 0 : (offset - before.Offset) / span;
        return (before.Color.A + (after.Color.A - before.Color.A) * share) / 255 * brush.Opacity;
    }

    private static Rect StrongPart(LinearGradientBrush brush, Size size)
    {
        double strong = Alpha(brush) * StrongGradientShare;
        double first = -1;
        double last = -1;
        for (int step = 0; step <= GradientSteps; step++)
        {
            double offset = (double)step / GradientSteps;
            if (AlphaAt(brush, offset) < strong)
                continue;
            if (first < 0)
                first = offset;
            last = offset;
        }
        if (first < 0)
            return Rect.Empty;
        Vector way = brush.EndPoint - brush.StartPoint;
        Point from = brush.StartPoint + way * first;
        Point to = brush.StartPoint + way * last;
        Rect part = Math.Abs(way.Y) >= Math.Abs(way.X)
            ? new Rect(new Point(0, from.Y * size.Height), new Point(size.Width, to.Y * size.Height))
            : new Rect(new Point(from.X * size.Width, 0), new Point(to.X * size.Width, size.Height));
        part.Intersect(new Rect(size));
        return part;
    }
}
