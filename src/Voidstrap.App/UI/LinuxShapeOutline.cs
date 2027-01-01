using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Voidstrap.UI;

// The Linux renderer paints every line, corner and cap of an outline as its own soft edged piece, so icon
// lines come out thick with bright spots where the pieces meet. Windows fills the whole outline once.
// This turns the outline of a small shape into one filled shape, which gives the same result.
internal static class LinuxShapeOutline
{
    private const string LogIdent = "LinuxShapeOutline";

    private const double LargestIcon = 128.0;

    private const int MaxPieces = 6000;

    private const double Flatness = 0.01;

    private const double SmallestStep = 1e-6;

    public static void Install()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        FieldInfo? hook = typeof(Shape).GetField("VoidstrapShapeRenderer", BindingFlags.Public | BindingFlags.Static);
        if (hook is null)
        {
            App.Logger.WriteLine(LogIdent, "The renderer has no shape hook, icon outlines keep the default look");
            return;
        }

        hook.SetValue(null, new Func<DrawingContext, Brush?, Pen?, Geometry, bool>(Render));
        App.Logger.WriteLine(LogIdent, "Icon outlines are filled as one shape");
        if (typeof(Geometry).GetField("VoidstrapPathCache", BindingFlags.Public | BindingFlags.Static) is { } cache)
            cache.SetValue(null, Activator.CreateInstance(cache.FieldType));
    }

    private static bool Render(DrawingContext context, Brush? fill, Pen? pen, Geometry geometry)
    {
        if (pen?.Brush is not { } stroke || pen.Thickness <= 0.0 || pen.DashStyle is { Dashes.Count: > 0 })
            return false;

        try
        {
            Rect bounds = geometry.Bounds;
            if (bounds.IsEmpty || Math.Max(bounds.Width, bounds.Height) + pen.Thickness > LargestIcon)
                return false;
            if (Create(geometry, pen) is not { } outline)
                return false;

            if (fill is not null)
                context.DrawGeometry(fill, null, geometry);
            context.DrawGeometry(stroke, null, outline);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            App.Logger.WriteWarning(LogIdent, "An outline kept the default look: " + ex.Message);
            return false;
        }
    }

    internal static Geometry? Create(Geometry geometry, Pen pen)
    {
        PathGeometry path = geometry as PathGeometry ?? PathGeometry.CreateFromGeometry(geometry);
        Matrix transform = path.Transform?.Value ?? Matrix.Identity;
        double radius = pen.Thickness / 2.0;
        StreamGeometry outline = new() { FillRule = FillRule.Nonzero };
        int pieces = 0;
        using (StreamGeometryContext context = outline.Open())
        {
            foreach (PathFigure figure in path.Figures)
            {
                foreach (Contour contour in Flatten(figure, transform, radius))
                {
                    pieces += contour.Points.Count * 2;
                    if (pieces > MaxPieces)
                        return null;
                    Widen(context, contour, pen, radius);
                }
            }
        }
        if (pieces == 0)
            return null;
        outline.Freeze();
        return outline;
    }

    private sealed class Contour
    {
        public readonly List<Point> Points = [];

        public readonly List<bool> Smooth = [];

        public bool Closed;

        public void Add(Point point, bool smooth)
        {
            if (Points.Count > 0 && (point - Points[^1]).LengthSquared < SmallestStep * SmallestStep)
            {
                Smooth[^1] &= smooth;
                return;
            }
            Points.Add(point);
            Smooth.Add(smooth);
        }
    }

    private static List<Contour> Flatten(PathFigure figure, Matrix transform, double radius)
    {
        List<Contour> contours = [];
        Contour contour = new();
        Point current = figure.StartPoint;
        contour.Add(transform.Transform(current), false);
        bool whole = true;
        foreach (PathSegment segment in figure.Segments)
        {
            Point start = current;
            Contour target = contour;
            if (!segment.IsStroked)
            {
                whole = false;
                if (contour.Points.Count > 1)
                    contours.Add(contour);
                target = new Contour();
            }
            switch (segment)
            {
                case LineSegment line:
                    current = line.Point;
                    target.Add(transform.Transform(current), false);
                    break;
                case PolyLineSegment lines:
                    foreach (Point point in lines.Points)
                    {
                        current = point;
                        target.Add(transform.Transform(current), false);
                    }
                    break;
                case QuadraticBezierSegment quadratic:
                    AddQuadratic(target, transform, ref current, quadratic.Point1, quadratic.Point2, radius);
                    break;
                case PolyQuadraticBezierSegment quadratics:
                    for (int index = 0; index + 1 < quadratics.Points.Count; index += 2)
                        AddQuadratic(target, transform, ref current, quadratics.Points[index], quadratics.Points[index + 1], radius);
                    break;
                case BezierSegment cubic:
                    AddCubic(target, transform, ref current, cubic.Point1, cubic.Point2, cubic.Point3, radius);
                    break;
                case PolyBezierSegment cubics:
                    for (int index = 0; index + 2 < cubics.Points.Count; index += 3)
                        AddCubic(target, transform, ref current, cubics.Points[index], cubics.Points[index + 1], cubics.Points[index + 2], radius);
                    break;
                case ArcSegment arc:
                    AddArc(target, transform, ref current, arc, radius);
                    break;
                default:
                    throw new NotSupportedException(segment.GetType().Name);
            }
            if (!segment.IsStroked)
            {
                contour = new Contour();
                contour.Add(transform.Transform(current), false);
            }
            else if (segment.IsSmoothJoin && start != current)
            {
                contour.Smooth[^1] = true;
            }
        }

        if (figure.IsClosed && whole && contour.Points.Count > 1)
        {
            if ((contour.Points[^1] - contour.Points[0]).Length < 1e-4)
            {
                contour.Points.RemoveAt(contour.Points.Count - 1);
                contour.Smooth.RemoveAt(contour.Smooth.Count - 1);
            }
            contour.Closed = contour.Points.Count > 1;
        }
        else if (figure.IsClosed)
        {
            contour.Add(transform.Transform(figure.StartPoint), false);
        }
        if (contour.Points.Count > 1 || whole && contour.Points.Count == 1)
            contours.Add(contour);
        return contours;
    }

    private static void AddQuadratic(Contour contour, Matrix transform, ref Point current, Point control, Point end, double radius)
    {
        Point first = current + (control - current) * (2.0 / 3.0);
        Point second = end + (control - end) * (2.0 / 3.0);
        AddCubic(contour, transform, ref current, first, second, end, radius);
    }

    private static void AddCubic(Contour contour, Matrix transform, ref Point current, Point control1, Point control2, Point end, double radius)
    {
        Point p0 = transform.Transform(current);
        Point p1 = transform.Transform(control1);
        Point p2 = transform.Transform(control2);
        Point p3 = transform.Transform(end);
        double bend = Math.Max((p0 - p1 + (p2 - p1)).Length, (p1 - p2 + (p3 - p2)).Length);
        double turn = TurnBetween(p1 - p0, p2 - p1) + TurnBetween(p2 - p1, p3 - p2);
        int steps = Math.Clamp((int)Math.Ceiling(Math.Max(Math.Sqrt(0.75 * bend / Flatness), turn / StepAngle(radius))), 1, 64);
        for (int index = 1; index <= steps; index++)
        {
            double t = (double)index / steps;
            double u = 1.0 - t;
            double a = u * u * u;
            double b = 3.0 * u * u * t;
            double c = 3.0 * u * t * t;
            double d = t * t * t;
            Point point = new(a * p0.X + b * p1.X + c * p2.X + d * p3.X, a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y);
            contour.Add(index == steps ? p3 : point, index < steps);
        }
        current = end;
    }

    private static void AddArc(Contour contour, Matrix transform, ref Point current, ArcSegment arc, double radius)
    {
        Point start = current;
        Point end = arc.Point;
        current = end;
        double rx = Math.Abs(arc.Size.Width);
        double ry = Math.Abs(arc.Size.Height);
        if (rx < SmallestStep || ry < SmallestStep || (end - start).Length < SmallestStep)
        {
            contour.Add(transform.Transform(end), false);
            return;
        }

        double angle = arc.RotationAngle * Math.PI / 180.0;
        double cos = Math.Cos(angle);
        double sin = Math.Sin(angle);
        double dx = (start.X - end.X) / 2.0;
        double dy = (start.Y - end.Y) / 2.0;
        double x = cos * dx + sin * dy;
        double y = -sin * dx + cos * dy;
        double excess = x * x / (rx * rx) + y * y / (ry * ry);
        if (excess > 1.0)
        {
            rx *= Math.Sqrt(excess);
            ry *= Math.Sqrt(excess);
        }
        double below = rx * rx * y * y + ry * ry * x * x;
        double factor = Math.Sqrt(Math.Max(0.0, (rx * rx * ry * ry - below) / below));
        if (arc.IsLargeArc == (arc.SweepDirection == SweepDirection.Clockwise))
            factor = -factor;
        double cx = factor * rx * y / ry;
        double cy = -factor * ry * x / rx;
        double centerX = cos * cx - sin * cy + (start.X + end.X) / 2.0;
        double centerY = sin * cx + cos * cy + (start.Y + end.Y) / 2.0;
        double from = Math.Atan2((y - cy) / ry, (x - cx) / rx);
        double sweep = Math.Atan2((-y - cy) / ry, (-x - cx) / rx) - from;
        if (arc.SweepDirection == SweepDirection.Clockwise && sweep < 0.0)
            sweep += 2.0 * Math.PI;
        else if (arc.SweepDirection == SweepDirection.Counterclockwise && sweep > 0.0)
            sweep -= 2.0 * Math.PI;

        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(sweep) / StepAngle(Math.Max(rx, ry) + radius)), 1, 128);
        for (int index = 1; index <= steps; index++)
        {
            double at = from + sweep * index / steps;
            double px = rx * Math.Cos(at);
            double py = ry * Math.Sin(at);
            Point point = index == steps ? end : new Point(centerX + cos * px - sin * py, centerY + sin * px + cos * py);
            contour.Add(transform.Transform(point), index < steps);
        }
    }

    private static void Widen(StreamGeometryContext context, Contour contour, Pen pen, double radius)
    {
        List<Point> points = contour.Points;
        int count = points.Count;
        if (count == 1)
        {
            if (pen.StartLineCap == PenLineCap.Round && pen.EndLineCap == PenLineCap.Round)
                AddFan(context, points[0], new Vector(radius, 0.0), 2.0 * Math.PI, radius);
            return;
        }

        int segments = contour.Closed ? count : count - 1;
        for (int index = 0; index < segments; index++)
        {
            Point from = points[index];
            Point to = points[(index + 1) % count];
            Vector side = SideOf(from, to, radius);
            AddPolygon(context, from + side, to + side, to - side, from - side);
        }
        for (int index = contour.Closed ? 0 : 1; index < (contour.Closed ? count : count - 1); index++)
        {
            Vector before = points[index] - points[(index + count - 1) % count];
            Vector after = points[(index + 1) % count] - points[index];
            AddJoin(context, points[index], before, after, contour.Smooth[index] ? PenLineJoin.Round : pen.LineJoin, pen.MiterLimit, radius);
        }
        if (contour.Closed)
            return;
        AddCap(context, points[0], points[0] - points[1], pen.StartLineCap, radius);
        AddCap(context, points[^1], points[^1] - points[^2], pen.EndLineCap, radius);
    }

    private static void AddJoin(StreamGeometryContext context, Point center, Vector before, Vector after, PenLineJoin join, double miterLimit, double radius)
    {
        before.Normalize();
        after.Normalize();
        double cross = Vector.CrossProduct(before, after);
        double dot = before * after;
        if (Math.Abs(cross) < 1e-9 && dot > 0.0)
            return;

        double outward = cross > 0.0 ? 1.0 : -1.0;
        Vector first = new Vector(before.Y, -before.X) * (radius * outward);
        Vector second = new Vector(after.Y, -after.X) * (radius * outward);
        if (join == PenLineJoin.Round)
        {
            AddFan(context, center, first, Math.Atan2(cross, dot), radius);
            return;
        }
        double halfCosine = Math.Sqrt(Math.Max(0.0, (1.0 + dot) / 2.0));
        if (join == PenLineJoin.Miter && halfCosine > 1e-6 && 1.0 / halfCosine <= Math.Max(1.0, miterLimit))
        {
            Vector tip = first + second;
            tip.Normalize();
            AddPolygon(context, center, center + first, center + tip * (radius / halfCosine), center + second);
            return;
        }
        AddPolygon(context, center, center + first, center + second);
    }

    private static void AddCap(StreamGeometryContext context, Point center, Vector outward, PenLineCap cap, double radius)
    {
        if (cap == PenLineCap.Flat)
            return;
        outward.Normalize();
        outward *= radius;
        Vector side = new(outward.Y, -outward.X);
        if (cap == PenLineCap.Round)
            AddFan(context, center, side, Math.PI, radius);
        else if (cap == PenLineCap.Square)
            AddPolygon(context, center + side, center + side + outward, center - side + outward, center - side);
        else
            AddPolygon(context, center + side, center + outward, center - side);
    }

    private static void AddFan(StreamGeometryContext context, Point center, Vector from, double sweep, double radius)
    {
        int steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / StepAngle(radius)));
        Point[] points = new Point[steps + 2];
        points[0] = center;
        for (int index = 0; index <= steps; index++)
        {
            double angle = sweep * index / steps;
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            points[index + 1] = center + new Vector(from.X * cos - from.Y * sin, from.X * sin + from.Y * cos);
        }
        AddPolygon(context, points);
    }

    // Every piece winds the same way, so overlapping pieces join instead of cutting holes in each other.
    private static void AddPolygon(StreamGeometryContext context, params Point[] points)
    {
        double area = 0.0;
        for (int index = 0; index < points.Length; index++)
        {
            Point next = points[(index + 1) % points.Length];
            area += points[index].X * next.Y - next.X * points[index].Y;
        }
        if (Math.Abs(area) < 1e-12)
            return;
        if (area < 0.0)
            Array.Reverse(points);
        context.BeginFigure(points[0], true, true);
        for (int index = 1; index < points.Length; index++)
            context.LineTo(points[index], true, false);
    }

    private static Vector SideOf(Point from, Point to, double radius)
    {
        Vector direction = to - from;
        direction.Normalize();
        return new Vector(direction.Y, -direction.X) * radius;
    }

    private static double TurnBetween(Vector first, Vector second)
    {
        return first.LengthSquared < SmallestStep || second.LengthSquared < SmallestStep ? 0.0 : Math.Abs(Math.Atan2(Vector.CrossProduct(first, second), first * second));
    }

    private static double StepAngle(double radius)
    {
        return radius <= Flatness ? Math.PI / 2.0 : 2.0 * Math.Acos(1.0 - Flatness / radius);
    }
}
