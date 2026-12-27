using System.Numerics;
using System.Windows.Media;

namespace Voidstrap.UI.Elements.Controls;

// Draws the visible part of the world map into one picture. Moving or zooming draws it again, which is quick at any zoom
// because only pixels on the screen are filled. As shapes, the graphics card would fill all of the land at its full size.
internal sealed class WorldMapPainter
{
    public static readonly Vector2 MapSize = new(3600f, 1800f);

    private const float BorderStrength = 0.7f;

    // How many thin rows a pixel row is cut into, more rows give smoother edges
    private const int RowsPerPixel = 5;

    private static readonly Outline[] Land = Read("WorldLand.txt");

    private static readonly Outline[] Borders = Read("WorldBorders.txt");

    private float[] _land = [];

    private float[] _borders = [];

    private int _stride;

    public int Width { get; private set; }

    public int Height { get; private set; }

    // Premultiplied BGRA, see through where the sea is
    public int[] Pixels { get; private set; } = [];

    public static Vector2 Project(double latitude, double longitude) => new((float)(longitude + 180.0) * 10f, (float)(90.0 - latitude) * 10f);

    public void DrawWorld(int width, int height, Vector2 center, float scale, float borderThickness, Color land)
    {
        if (width != Width || height != Height)
        {
            (Width, Height, _stride) = (width, height, width + 2);
            Pixels = new int[width * height];
            _land = new float[_stride * height];
            _borders = new float[_stride * height];
        }
        Array.Clear(_land);
        Array.Clear(_borders);

        Vector2 middle = new(width / 2f, height / 2f);
        Vector2 ToScreen(Vector2 place) => (place - center) * scale + middle;
        Vector2 low = center - middle / scale;
        Vector2 high = center + middle / scale;
        foreach (Outline shape in Land)
            if (shape.Touches(low, high))
                for (int i = 0; i < shape.Points.Length; i++)
                    AddEdge(_land, ToScreen(shape.Points[i]), ToScreen(shape.Points[(i + 1) % shape.Points.Length]));
        foreach (Outline line in Borders)
            if (line.Touches(low, high))
                for (int i = 1; i < line.Points.Length; i++)
                    AddLine(_borders, ToScreen(line.Points[i - 1]), ToScreen(line.Points[i]), borderThickness);

        int[] shades = Enumerable.Range(0, 256).Select(cover => Blend(0, land, cover / 255f)).ToArray();
        Parallel.For(0, height, y =>
        {
            float onLand = 0f;
            float onBorder = 0f;
            for (int x = 0; x < width; x++)
            {
                onLand += _land[y * _stride + x];
                onBorder += _borders[y * _stride + x];
                float cover = Math.Min(Math.Abs(onLand), 1f) * (1f - Math.Min(Math.Abs(onBorder), 1f) * BorderStrength);
                Pixels[y * width + x] = shades[(int)(cover * 255f + 0.5f)];
            }
        });
    }

    // A dot, or a ring when it is hollow up to the inner radius
    public void DrawDot(Vector2 center, float radius, Color color, float opacity = 1f, float innerRadius = -1f)
    {
        for (int y = Math.Max(0, (int)(center.Y - radius - 1f)); y < Math.Min(Height, center.Y + radius + 1f); y++)
        for (int x = Math.Max(0, (int)(center.X - radius - 1f)); x < Math.Min(Width, center.X + radius + 1f); x++)
        {
            float distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), center);
            float cover = Math.Clamp(Math.Min(radius - distance, distance - innerRadius) + 0.5f, 0f, 1f);
            Pixels[y * Width + x] = Blend(Pixels[y * Width + x], color, cover * opacity);
        }
    }

    // Marks where a shape begins or ends on each thin row. Added up from left to right, the marks tell how much of every
    // pixel the shape covers.
    private void AddEdge(float[] marks, Vector2 from, Vector2 to)
    {
        float mark = 1f / RowsPerPixel;
        if (from.Y > to.Y)
        {
            (from, to) = (to, from);
            mark = -mark;
        }
        int first = Math.Max(0, (int)MathF.Ceiling(from.Y * RowsPerPixel - 0.5f));
        int end = Math.Min(Height * RowsPerPixel, (int)MathF.Ceiling(to.Y * RowsPerPixel - 0.5f));
        float slope = (to.X - from.X) / (to.Y - from.Y);
        for (int row = first; row < end; row++)
        {
            float x = Math.Clamp(from.X + ((row + 0.5f) / RowsPerPixel - from.Y) * slope, 0f, Width);
            int column = (int)x;
            int slot = row / RowsPerPixel * _stride + column;
            marks[slot] += mark * (1f - (x - column));
            marks[slot + 1] += mark * (x - column);
        }
    }

    private void AddLine(float[] marks, Vector2 from, Vector2 to, float thickness)
    {
        Vector2 along = to - from;
        if (along == Vector2.Zero)
            return;
        Vector2 side = new Vector2(-along.Y, along.X) * (thickness / 2f / along.Length());
        AddEdge(marks, from + side, to + side);
        AddEdge(marks, to + side, to - side);
        AddEdge(marks, to - side, from - side);
        AddEdge(marks, from - side, from + side);
    }

    private static int Blend(int under, Color color, float cover)
    {
        float alpha = color.A / 255f * cover;
        int Channel(int shift, float value) => (int)(((under >> shift) & 255) * (1f - alpha) + value * alpha + 0.5f) << shift;
        return Channel(24, 255f) | Channel(16, color.R) | Channel(8, color.G) | Channel(0, color.B);
    }

    private static Outline[] Read(string name) =>
        Resource.GetString(name).Split('M', StringSplitOptions.RemoveEmptyEntries).Select(static text => new Outline(text)).ToArray();

    private sealed class Outline
    {
        public Vector2[] Points { get; }

        private readonly Vector2 _low;

        private readonly Vector2 _high;

        public Outline(string text)
        {
            Points = text.TrimEnd('Z').Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ReadPoint).ToArray();
            _low = Points.Aggregate(Vector2.Min);
            _high = Points.Aggregate(Vector2.Max);
        }

        public bool Touches(Vector2 low, Vector2 high) => _low.X < high.X && _low.Y < high.Y && _high.X > low.X && _high.Y > low.Y;

        private static Vector2 ReadPoint(string text)
        {
            string[] parts = text.Split(',');
            return new Vector2(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
        }
    }
}
