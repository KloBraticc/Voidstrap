using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;

namespace Voidstrap.Integrations;

internal static class AvatarClothing
{
    public const string Torso = "Torso";

    public const string LeftArm = "LeftArm";

    public const string RightArm = "RightArm";

    public const string LeftLeg = "LeftLeg";

    public const string RightLeg = "RightLeg";

    private const int Detail = 2;

    private const double TemplateWidth = 585.0;

    private const double TemplateHeight = 559.0;

    private const double FrontLeft = 231.0;

    private const double FrontTop = 74.0;

    private const double FrontSize = 128.0;

    private static readonly Dictionary<string, (string Mesh, int Width, int Height)> Limbs = new(StringComparer.Ordinal)
    {
        [Torso] = ("R15CompositTorsoBase.mesh", 388, 268),
        [LeftArm] = ("R15CompositLeftArmBase.mesh", 264, 284),
        [LeftLeg] = ("R15CompositLeftArmBase.mesh", 264, 284),
        [RightArm] = ("R15CompositRightArmBase.mesh", 264, 284),
        [RightLeg] = ("R15CompositRightArmBase.mesh", 264, 284),
    };

    private static readonly ConcurrentDictionary<string, TexturedMesh?> Meshes = new(StringComparer.OrdinalIgnoreCase);

    public static readonly Dictionary<string, string> PartLimbs = new(StringComparer.Ordinal)
    {
        ["UpperTorso"] = Torso,
        ["LowerTorso"] = Torso,
        ["LeftUpperArm"] = LeftArm,
        ["LeftLowerArm"] = LeftArm,
        ["LeftHand"] = LeftArm,
        ["RightUpperArm"] = RightArm,
        ["RightLowerArm"] = RightArm,
        ["RightHand"] = RightArm,
        ["LeftUpperLeg"] = LeftLeg,
        ["LeftLowerLeg"] = LeftLeg,
        ["LeftFoot"] = LeftLeg,
        ["RightUpperLeg"] = RightLeg,
        ["RightLowerLeg"] = RightLeg,
        ["RightFoot"] = RightLeg,
    };

    public sealed record Picture(byte[] Pixels, int Width, int Height);

    public static Picture? Decode(byte[]? bytes) => AvatarTexture.Decode(bytes) is (byte[] pixels, int width, int height) ? new Picture(pixels, width, height) : null;

    public static AvatarTexture? Paint(string limb, Color skin, Picture? own, Picture? pants, Picture? shirt, Picture? graphic, string content)
    {
        if (!Limbs.TryGetValue(limb, out (string Mesh, int Width, int Height) layout))
            return null;
        bool torso = limb == Torso;
        bool arm = limb is LeftArm or RightArm;
        Picture? lower = torso || !arm ? pants : null;
        Picture? upper = torso || arm ? shirt : null;
        Picture? front = torso ? graphic : null;
        if (own == null && lower == null && upper == null && front == null)
            return null;
        TexturedMesh? mesh = LoadMesh(content, layout.Mesh);
        if (mesh == null && (lower != null || upper != null || front != null))
            return null;
        int width = layout.Width * Detail;
        int height = layout.Height * Detail;
        byte[] canvas = new byte[width * height * 4];
        for (int i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = skin.B;
            canvas[i + 1] = skin.G;
            canvas[i + 2] = skin.R;
            canvas[i + 3] = 255;
        }
        if (own != null)
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                Blend(canvas, (y * width + x) * 4, own, (x + 0.5) / width, (y + 0.5) / height);
        if (mesh != null)
        {
            if (lower != null)
                Draw(canvas, width, height, Detail, mesh, lower, false, null);
            if (upper != null)
                Draw(canvas, width, height, Detail, mesh, upper, false, null);
            if (front != null)
                Draw(canvas, width, height, Detail, mesh, front, true, null);
        }
        return AvatarTexture.Create(canvas, width, height);
    }

    public static AvatarTexture? PaintClassic(IReadOnlyDictionary<string, Color> colors, Picture? pants, Picture? shirt, Picture? graphic, string content)
    {
        const int width = 1024;
        const int height = 512;
        byte[] canvas = new byte[width * height * 4];
        Color fallback = colors.GetValueOrDefault(Torso, Color.FromRgb(0xA3, 0xA2, 0xA5));
        for (int i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = fallback.B;
            canvas[i + 1] = fallback.G;
            canvas[i + 2] = fallback.R;
            canvas[i + 3] = 255;
        }
        foreach ((string limb, string file) in ClassicBases)
            if (colors.TryGetValue(limb, out Color color) && LoadMesh(content, file) is TexturedMesh mesh)
                Draw(canvas, width, height, 1, mesh, null, false, color);
        if (pants != null && LoadMesh(content, "CompositPantsTemplate.mesh") is TexturedMesh pantsMesh)
            Draw(canvas, width, height, 1, pantsMesh, pants, false, null);
        if (shirt != null && LoadMesh(content, "CompositShirtTemplate.mesh") is TexturedMesh shirtMesh)
            Draw(canvas, width, height, 1, shirtMesh, shirt, false, null);
        if (graphic != null && LoadMesh(content, "CompositTShirt.mesh") is TexturedMesh graphicMesh)
            Draw(canvas, width, height, 1, graphicMesh, graphic, false, null);
        return AvatarTexture.Create(canvas, width, height);
    }

    private static readonly (string Limb, string File)[] ClassicBases =
    [
        (Torso, "CompositTorsoBase.mesh"),
        (LeftArm, "CompositLeftArmBase.mesh"),
        (RightArm, "CompositRightArmBase.mesh"),
        (LeftLeg, "CompositLeftLegBase.mesh"),
        (RightLeg, "CompositRightLegBase.mesh"),
    ];

    private static TexturedMesh? LoadMesh(string content, string file) =>
        Meshes.GetOrAdd(
            Path.Combine(content, "avatar", "compositing", file),
            path =>
            {
                try
                {
                    return File.Exists(path) ? MeshParser.ParseTextured(File.ReadAllBytes(path)) : null;
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    return null;
                }
            }
        );

    private static void Draw(byte[] canvas, int width, int height, int detail, TexturedMesh mesh, Picture? source, bool frontOnly, Color? fill)
    {
        for (int t = 0; t + 2 < mesh.Indices.Count; t += 3)
        {
            int a = mesh.Indices[t];
            int b = mesh.Indices[t + 1];
            int c = mesh.Indices[t + 2];
            double ax = mesh.Positions[a].X * detail, ay = height - mesh.Positions[a].Y * detail;
            double bx = mesh.Positions[b].X * detail, by = height - mesh.Positions[b].Y * detail;
            double cx = mesh.Positions[c].X * detail, cy = height - mesh.Positions[c].Y * detail;
            double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(area) < 1e-9)
                continue;
            int minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx))));
            int maxX = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
            int minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy))));
            int maxY = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
            Point ua = mesh.Coords[a];
            Point ub = mesh.Coords[b];
            Point uc = mesh.Coords[c];
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                double px = x + 0.5;
                double py = y + 0.5;
                double w0 = ((cx - bx) * (py - by) - (cy - by) * (px - bx)) / area;
                double w1 = ((ax - cx) * (py - cy) - (ay - cy) * (px - cx)) / area;
                double w2 = 1.0 - w0 - w1;
                if (w0 < -1e-6 || w1 < -1e-6 || w2 < -1e-6)
                    continue;
                double u = w0 * ua.X + w1 * ub.X + w2 * uc.X;
                double v = w0 * ua.Y + w1 * ub.Y + w2 * uc.Y;
                if (frontOnly)
                {
                    u = (u * TemplateWidth - FrontLeft) / FrontSize;
                    v = (v * TemplateHeight - FrontTop) / FrontSize;
                    if (u < 0 || u > 1 || v < 0 || v > 1)
                        continue;
                }
                int offset = (y * width + x) * 4;
                if (fill is Color solid)
                {
                    canvas[offset] = solid.B;
                    canvas[offset + 1] = solid.G;
                    canvas[offset + 2] = solid.R;
                }
                else if (source != null)
                {
                    Blend(canvas, offset, source, u, v);
                }
            }
        }
    }

    private static void Blend(byte[] canvas, int offset, Picture source, double u, double v)
    {
        double fx = Math.Clamp(u * source.Width - 0.5, 0, source.Width - 1);
        double fy = Math.Clamp(v * source.Height - 0.5, 0, source.Height - 1);
        int x = (int)fx;
        int y = (int)fy;
        double tx = fx - x;
        double ty = fy - y;
        int right = Math.Min(x + 1, source.Width - 1);
        int below = Math.Min(y + 1, source.Height - 1);
        double alpha = 0;
        double blue = 0;
        double green = 0;
        double red = 0;
        Add(x, y, (1 - tx) * (1 - ty));
        Add(right, y, tx * (1 - ty));
        Add(x, below, (1 - tx) * ty);
        Add(right, below, tx * ty);
        if (alpha < 0.5)
            return;
        double keep = 1 - alpha / 255;
        canvas[offset] = (byte)Math.Min(255, blue / 255 + canvas[offset] * keep + 0.5);
        canvas[offset + 1] = (byte)Math.Min(255, green / 255 + canvas[offset + 1] * keep + 0.5);
        canvas[offset + 2] = (byte)Math.Min(255, red / 255 + canvas[offset + 2] * keep + 0.5);

        void Add(int px, int py, double weight)
        {
            int from = (py * source.Width + px) * 4;
            double part = source.Pixels[from + 3] * weight;
            alpha += part;
            blue += source.Pixels[from] * part;
            green += source.Pixels[from + 1] * part;
            red += source.Pixels[from + 2] * part;
        }
    }
}
