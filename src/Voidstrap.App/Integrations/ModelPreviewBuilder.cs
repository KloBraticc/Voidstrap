using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Voidstrap.Integrations.Animation;

namespace Voidstrap.Integrations;

internal sealed partial class ModelPreviewBuilder
{
    private const int MaxParts = 4000;

    private const int MaxAssets = 256;

    private const int MaxOutlineIndices = 60000;

    private const int TextureWidth = 1024;

    private const double Invisible = 0.98;

    private const double GhostOpacity = 0.45;

    private const string LocalScheme = "rbxasset://";

    private static readonly Vector3D One = new(1, 1, 1);

    private static readonly HashSet<string> UnionClasses = new(StringComparer.Ordinal) { "UnionOperation", "NegateOperation", "IntersectOperation", "PartOperation" };

    private static readonly HashSet<string> PartClasses =
    [
        .. UnionClasses,
        "Part",
        "MeshPart",
        "WedgePart",
        "CornerWedgePart",
        "TrussPart",
        "SpawnLocation",
        "Seat",
        "VehicleSeat",
        "SkateboardPlatform",
        "FlagStand",
    ];

    private static readonly string[] MeshKeys = ["MeshId", "MeshID", "MeshContent"];

    private static readonly string[] SurfaceKeys = ["ColorMap", "ColorMapContent"];

    private static readonly string[] DecalKeys = ["Texture", "TextureContent"];

    private static readonly string[] TextureKeys = ["TextureId", "TextureID", "TextureContent"];

    private static readonly string[] UnionKeys = ["AssetId"];

    private static readonly string[] UnionDataKeys = ["MeshData2", "MeshData"];

    private readonly string? _root;

    private readonly CancellationToken _token;

    private readonly Dictionary<string, byte[]?> _assets = new(StringComparer.Ordinal);

    private readonly Dictionary<string, BitmapSource?> _textures = new(StringComparer.Ordinal);

    private readonly List<Model3D> _solid = [];

    private readonly List<Model3D> _seeThrough = [];

    private readonly List<Point3D> _outlinePoints = [];

    private readonly List<int> _outlineIndices = [];

    private Rect3D _bounds = Rect3D.Empty;

    private double _frontAngle = Math.PI;

    private int _triangles;

    private bool _hasMissingShapes;

    private ModelPreviewBuilder(string? root, CancellationToken token)
    {
        _root = root;
        _token = token;
    }

    private sealed record Paint(Color Color, double Opacity, BitmapSource? Texture = null, bool HasBase = true, bool IsTiled = true, Color? Tint = null, bool IsShape = true);

    private readonly record struct Placement(RobloxCFrame Frame, Vector3D Scale, Vector3D Offset, double TileU = 1, double TileV = 1);

    public static ModelPreview FromMesh(TexturedMesh mesh)
    {
        ModelPreviewBuilder builder = new(null, CancellationToken.None);
        builder.Add(mesh, new Placement(RobloxCFrame.Identity, One, default), new Paint(BrickColors.Default, 1));
        return builder.Finish();
    }

    public static async Task<ModelPreview?> BuildAsync(IReadOnlyList<RbxmInstance> roots, string? clientRoot, CancellationToken token)
    {
        List<RbxmInstance> parts = roots
            .SelectMany(static root => root.Descendants().Prepend(root))
            .Where(static part => PartClasses.Contains(part.ClassName) && part.CFrames.ContainsKey("CFrame") && SizeOf(part) != default)
            .Take(MaxParts)
            .ToList();
        if (parts.Count == 0)
            return null;
        List<RbxmInstance> visible = parts.Where(static part => Number(part, "Transparency") < Invisible).ToList();
        ModelPreviewBuilder builder = new(clientRoot, token);
        if (parts.FirstOrDefault(static part => part.Name == "Head") is { } head && head.CFrames["CFrame"] is { } frame && Math.Abs(frame.R12) < 0.9)
            builder._frontAngle = Math.Atan2(-frame.R02, -frame.R22);
        await builder.LoadAssetsAsync(parts);
        foreach (RbxmInstance part in visible.Count > 0 ? visible : parts)
        {
            token.ThrowIfCancellationRequested();
            builder.AddPart(part, visible.Count > 0 ? 1 - Math.Clamp(Number(part, "Transparency"), 0, 1) : GhostOpacity);
        }
        return builder._triangles > 0 ? builder.Finish() : null;
    }

    private ModelPreview Finish()
    {
        Model3DGroup group = new() { Children = [.. _solid, .. _seeThrough] };
        group.Freeze();
        MeshGeometry3D outline = new() { Positions = new Point3DCollection(_outlinePoints), TriangleIndices = new Int32Collection(_outlineIndices) };
        outline.Freeze();
        return new ModelPreview(group, outline, _bounds, _frontAngle, _triangles, _hasMissingShapes);
    }

    private async Task LoadAssetsAsync(List<RbxmInstance> parts)
    {
        HashSet<string> wanted = new(StringComparer.Ordinal);
        foreach (RbxmInstance node in parts.SelectMany(static part => part.Children.Prepend(part)))
        {
            Want(FirstValue(node, MeshKeys));
            Want(FirstValue(node, TextureKeys));
            Want(FirstValue(node, DecalKeys));
            Want(TextureUri(node));
            if (UnionClasses.Contains(node.ClassName) && UnionData(node) == null)
                Want(FirstValue(node, UnionKeys));
        }
        (string Uri, byte[]? Data)[] loaded = await Task.WhenAll(wanted.Take(MaxAssets).Select(async uri => (uri, await LoadAsync(uri))));
        foreach ((string uri, byte[]? data) in loaded)
            _assets[uri] = data;

        void Want(string? uri)
        {
            if (!string.IsNullOrWhiteSpace(uri))
                wanted.Add(uri);
        }
    }

    private async Task<byte[]?> LoadAsync(string uri)
    {
        const string LOG_IDENT = "ModelPreviewBuilder::LoadAsync";
        try
        {
            if (!uri.StartsWith(LocalScheme, StringComparison.OrdinalIgnoreCase))
                return await ResolveAsync(uri, "", static (id, token) => RobloxAvatar.DownloadAssetAsync(id, null, token), _token);
            foreach (string folder in _root == null ? [] : new[] { "content", "ExtraContent" })
                if (await ResolveAsync(uri, Path.Combine(_root!, folder), static (_, _) => Task.FromResult<byte[]?>(null), _token) is { } data)
                    return data;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or ArgumentException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "A file of the model could not be loaded: " + ex.Message);
        }
        return null;
    }

    private void AddPart(RbxmInstance part, double opacity)
    {
        Vector3D size = SizeOf(part);
        RobloxCFrame frame = part.CFrames["CFrame"];
        Paint paint = new(ColorOf(part), opacity);
        Placement whole = new(frame, size, default);
        RbxmInstance? special = part.Children.FirstOrDefault(static child => child.ClassName is "SpecialMesh" or "BlockMesh" or "CylinderMesh" or "FileMesh");
        if (part.ClassName == "MeshPart")
        {
            if (MeshOf(part) is { } mesh)
                AddMesh(part, mesh, new Placement(frame, ScaleOf(part, mesh, size), default), paint with { Texture = TextureOf(TextureUri(part)), HasBase = !IsCutout(part) });
            else
                AddMissing(whole, paint);
        }
        else if (UnionClasses.Contains(part.ClassName))
            AddUnion(part, whole, paint);
        else if (special != null)
            AddSpecialMesh(part, special, frame, size, paint);
        else
            AddBlock(part, ShapeOf(part, ref whole), whole, paint);
    }

    private void AddMesh(RbxmInstance part, TexturedMesh mesh, Placement placement, Paint paint)
    {
        Add(mesh, placement, paint);
        foreach ((RbxmInstance decal, BitmapSource picture) in DecalsOf(part))
            Add(mesh, placement, new Paint(Colors.White, DecalOpacity(decal, paint), picture, false, false, IsShape: false));
    }

    private void AddBlock(RbxmInstance part, TexturedMesh shape, Placement placement, Paint paint)
    {
        Add(shape, placement, paint);
        foreach ((RbxmInstance decal, BitmapSource picture) in DecalsOf(part))
        {
            int side = (int)Number(decal, "Face", 5);
            if (side < 0 || side >= ModelShapes.Sides.Length)
                continue;
            bool isTiled = decal.ClassName == "Texture";
            (double wide, double high) = side switch
            {
                0 or 3 => (placement.Scale.Z, placement.Scale.Y),
                1 or 4 => (placement.Scale.X, placement.Scale.Z),
                _ => (placement.Scale.X, placement.Scale.Y),
            };
            Placement placed = isTiled
                ? placement with { TileU = wide / Math.Max(0.05, Number(decal, "StudsPerTileU", 2)), TileV = high / Math.Max(0.05, Number(decal, "StudsPerTileV", 2)) }
                : placement;
            Add(ModelShapes.Sides[side], placed, new Paint(Colors.White, DecalOpacity(decal, paint), picture, false, isTiled, IsShape: false));
        }
    }

    private void AddUnion(RbxmInstance part, Placement whole, Paint paint)
    {
        byte[]? data = UnionData(part);
        if (data == null && FirstValue(part, UnionKeys) is { } uri && _assets.GetValueOrDefault(uri) is { } stored)
            data = RbxmModelParser.ReadTree(stored).SelectMany(static root => root.Descendants().Prepend(root)).Select(UnionData).FirstOrDefault(static found => found != null);
        Dictionary<Color, TexturedMesh> pieces = data == null ? [] : CsgMeshParser.Parse(data);
        if (pieces.Count == 0)
        {
            AddMissing(whole, paint);
            return;
        }
        Placement placement = whole with { Scale = MeshScale(part) };
        bool usesPartColor = Number(part, "UsePartColor") > 0;
        foreach ((Color color, TexturedMesh mesh) in pieces)
            Add(mesh, placement, usesPartColor ? paint : paint with { Color = color });
    }

    private void AddSpecialMesh(RbxmInstance part, RbxmInstance special, RobloxCFrame frame, Vector3D size, Paint paint)
    {
        const int headType = 0;
        const int wedgeType = 2;
        const int sphereType = 3;
        const int cylinderType = 4;
        const int fileType = 5;
        const int cornerWedgeType = 11;
        Vector3D scale = special.Vectors.GetValueOrDefault("Scale", One);
        Vector3D offset = special.Vectors.GetValueOrDefault("Offset");
        Vector3D scaled = new(size.X * scale.X, size.Y * scale.Y, size.Z * scale.Z);
        int type = special.ClassName switch
        {
            "SpecialMesh" => (int)Number(special, "MeshType"),
            "FileMesh" => fileType,
            _ => -1,
        };
        BitmapSource? picture = TextureOf(FirstValue(special, TextureKeys));
        if (type == fileType)
        {
            Vector3D tint = special.Vectors.GetValueOrDefault("VertexColor", One);
            if (MeshOf(special) is { } mesh)
                AddMesh(part, mesh, new Placement(frame, scale, offset), paint with { Texture = picture, Tint = ToColor(tint) });
            else
                AddMissing(new Placement(frame, size, offset), paint);
            return;
        }
        if (type == headType && LocalMesh("avatar/heads/head.mesh") is { } head)
        {
            double height = Math.Max(0.01, BoundsOf(head).SizeY);
            double fit = scaled.Y / height;
            AddMesh(part, head, new Placement(frame, new Vector3D(fit, fit, fit), offset), paint with { Texture = picture });
            return;
        }
        TexturedMesh shape = type switch
        {
            wedgeType => ModelShapes.Wedge,
            sphereType or headType => ModelShapes.Sphere,
            cylinderType => ModelShapes.CylinderAlongX,
            cornerWedgeType => ModelShapes.CornerWedge,
            _ => special.ClassName == "CylinderMesh" ? ModelShapes.CylinderAlongY : ModelShapes.Box,
        };
        AddBlock(part, shape, new Placement(frame, scaled, offset), paint with { Texture = picture });
    }

    private static TexturedMesh ShapeOf(RbxmInstance part, ref Placement placement)
    {
        const int ball = 0;
        const int cylinder = 2;
        const int wedge = 3;
        const int cornerWedge = 4;
        switch (part.ClassName)
        {
            case "WedgePart":
                return ModelShapes.Wedge;
            case "CornerWedgePart":
                return ModelShapes.CornerWedge;
        }
        Vector3D size = placement.Scale;
        switch ((int)Number(part, "shape", 1))
        {
            case ball:
                double width = Math.Min(size.X, Math.Min(size.Y, size.Z));
                placement = placement with { Scale = new Vector3D(width, width, width) };
                return ModelShapes.Sphere;
            case cylinder:
                double round = Math.Min(size.Y, size.Z);
                placement = placement with { Scale = new Vector3D(size.X, round, round) };
                return ModelShapes.CylinderAlongX;
            case wedge:
                return ModelShapes.Wedge;
            case cornerWedge:
                return ModelShapes.CornerWedge;
            default:
                return ModelShapes.Box;
        }
    }

    private void AddMissing(Placement placement, Paint paint)
    {
        _hasMissingShapes = true;
        Add(ModelShapes.Box, placement, paint);
    }

    private void Add(TexturedMesh mesh, Placement placement, Paint paint)
    {
        Matrix3D frame = placement.Frame.ToMatrix3D();
        Vector3D scale = placement.Scale;
        if (Math.Abs(scale.X * scale.Y * scale.Z) < 1e-12)
            return;
        Point3DCollection positions = new(mesh.Positions.Count);
        Vector3DCollection normals = new(mesh.Positions.Count);
        PointCollection coords = new(mesh.Positions.Count);
        for (int i = 0; i < mesh.Positions.Count; i++)
        {
            Point3D point = mesh.Positions[i];
            Point3D placed = frame.Transform(new Point3D(point.X * scale.X + placement.Offset.X, point.Y * scale.Y + placement.Offset.Y, point.Z * scale.Z + placement.Offset.Z));
            positions.Add(placed);
            _bounds.Union(placed);
            Vector3D normal = i < mesh.Normals.Count ? mesh.Normals[i] : new Vector3D(0, 1, 0);
            normal = frame.Transform(new Vector3D(normal.X / scale.X, normal.Y / scale.Y, normal.Z / scale.Z));
            if (normal.LengthSquared > 0)
                normal.Normalize();
            normals.Add(normal);
            Point coord = i < mesh.Coords.Count ? mesh.Coords[i] : default;
            coords.Add(new Point(coord.X * placement.TileU, coord.Y * placement.TileV));
        }
        Int32Collection indices = new(mesh.Indices.Count);
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            (int a, int b, int c) = (mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2]);
            Vector3D facing = Vector3D.CrossProduct(positions[b] - positions[a], positions[c] - positions[a]);
            bool isReversed = Vector3D.DotProduct(facing, normals[a] + normals[b] + normals[c]) < 0;
            indices.Add(a);
            indices.Add(isReversed ? c : b);
            indices.Add(isReversed ? b : c);
        }
        if (indices.Count == 0)
            return;
        bool hasBase = paint.HasBase || paint.Texture == null;
        if (paint.IsShape)
        {
            _triangles += indices.Count / 3;
            AddOutline(positions, indices);
        }
        MeshGeometry3D geometry = new() { Positions = positions, Normals = normals, TextureCoordinates = coords, TriangleIndices = indices };
        geometry.Freeze();
        if (hasBase)
            AddLayer(paint.Opacity < 1 ? _seeThrough : _solid, geometry, new SolidColorBrush(paint.Color) { Opacity = paint.Opacity }, Colors.White);
        if (paint.Texture == null)
            return;
        ImageBrush picture = new(paint.Texture)
        {
            Opacity = paint.Opacity,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1),
            TileMode = paint.IsTiled ? TileMode.Tile : TileMode.None,
            Stretch = Stretch.Fill,
        };
        AddLayer(_seeThrough, geometry, picture, paint.Tint ?? Colors.White);
    }

    private static void AddLayer(List<Model3D> layers, MeshGeometry3D geometry, Brush brush, Color tint)
    {
        DiffuseMaterial material = new(brush) { Color = tint };
        GeometryModel3D layer = new() { Geometry = geometry, Material = material, BackMaterial = material };
        layer.Freeze();
        layers.Add(layer);
    }

    private void AddOutline(Point3DCollection positions, Int32Collection indices)
    {
        if (_outlineIndices.Count + indices.Count > MaxOutlineIndices && _outlineIndices.Count > 0)
            return;
        int start = _outlinePoints.Count;
        _outlinePoints.AddRange(positions);
        foreach (int index in indices)
            _outlineIndices.Add(start + index);
    }

    private TexturedMesh? MeshOf(RbxmInstance node)
    {
        const string LOG_IDENT = "ModelPreviewBuilder::MeshOf";
        if (FirstValue(node, MeshKeys) is not { } uri || _assets.GetValueOrDefault(uri) is not { } data)
            return null;
        try
        {
            return MeshParser.ParseTextured(data);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The mesh " + uri + " could not be read: " + ex.Message);
            return null;
        }
    }

    private TexturedMesh? LocalMesh(string relative)
    {
        string path = Path.Combine(_root ?? "", "content", relative);
        return _root != null && File.Exists(path) ? MeshParser.ParseTextured(File.ReadAllBytes(path)) : null;
    }

    private BitmapSource? TextureOf(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri) || _assets.GetValueOrDefault(uri) is not { } data)
            return null;
        if (!_textures.TryGetValue(uri, out BitmapSource? picture))
            _textures[uri] = picture = AssetImage.Decode(data, TextureWidth);
        return picture;
    }

    private IEnumerable<(RbxmInstance Decal, BitmapSource Picture)> DecalsOf(RbxmInstance part)
    {
        foreach (RbxmInstance child in part.Children)
            if (child.ClassName is "Decal" or "Texture" && Number(child, "Transparency") < Invisible && TextureOf(FirstValue(child, DecalKeys)) is { } picture)
                yield return (child, picture);
    }

    private static double DecalOpacity(RbxmInstance decal, Paint paint) => paint.Opacity * (1 - Math.Clamp(Number(decal, "Transparency"), 0, 1));

    private static byte[]? UnionData(RbxmInstance node) => UnionDataKeys.Select(key => node.Bytes.GetValueOrDefault(key)).FirstOrDefault(static data => data != null);

    private static bool IsCutout(RbxmInstance part) =>
        part.Children.FirstOrDefault(static child => child.ClassName == "SurfaceAppearance") is { } surface && (int)Number(surface, "AlphaMode") == 1;

    private static Vector3D ScaleOf(RbxmInstance part, TexturedMesh mesh, Vector3D size)
    {
        if (part.Vectors.ContainsKey("InitialSize"))
            return MeshScale(part);
        Rect3D bounds = BoundsOf(mesh);
        return new Vector3D(size.X / Math.Max(1e-4, bounds.SizeX), size.Y / Math.Max(1e-4, bounds.SizeY), size.Z / Math.Max(1e-4, bounds.SizeZ));
    }

    private static Rect3D BoundsOf(TexturedMesh mesh)
    {
        Rect3D bounds = Rect3D.Empty;
        foreach (Point3D point in mesh.Positions)
            bounds.Union(point);
        return bounds;
    }

    private static Vector3D SizeOf(RbxmInstance part) =>
        part.Vectors.TryGetValue("size", out Vector3D size) || part.Vectors.TryGetValue("Size", out size) ? size : default;

    private static double Number(RbxmInstance node, string name, double fallback = 0) =>
        node.Numbers.TryGetValue(name, out double value) && double.IsFinite(value) ? value : fallback;

    private static Color ColorOf(RbxmInstance part) =>
        part.Vectors.TryGetValue("Color3uint8", out Vector3D color) || part.Vectors.TryGetValue("Color", out color)
            ? ToColor(color)
            : BrickColors.Find((int)Number(part, "BrickColor"));

    private static Color ToColor(Vector3D color)
    {
        static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        return Color.FromRgb(Channel(color.X), Channel(color.Y), Channel(color.Z));
    }

    private static string? FirstValue(RbxmInstance instance, string[] keys) =>
        keys.Select(key => instance.Strings.GetValueOrDefault(key)).FirstOrDefault(static value => !string.IsNullOrEmpty(value));

    private static string? TextureUri(RbxmInstance part) =>
        (part.Children.FirstOrDefault(static child => child.ClassName == "SurfaceAppearance") is { } surface ? FirstValue(surface, SurfaceKeys) : null) ?? FirstValue(part, TextureKeys);

    private static Vector3D MeshScale(RbxmInstance part) =>
        part.Vectors.TryGetValue("size", out Vector3D size) && part.Vectors.TryGetValue("InitialSize", out Vector3D initial) && initial.X > 1e-6 && initial.Y > 1e-6 && initial.Z > 1e-6
            ? new Vector3D(size.X / initial.X, size.Y / initial.Y, size.Z / initial.Z)
            : One;

    private static async Task<byte[]?> ResolveAsync(string uri, string content, Func<long, CancellationToken, Task<byte[]?>> fetchAsset, CancellationToken token)
    {
        if (uri.StartsWith(LocalScheme, StringComparison.OrdinalIgnoreCase))
        {
            string path = Path.GetFullPath(Path.Combine(content, uri[LocalScheme.Length..].Replace('\\', '/')));
            return path.StartsWith(Path.GetFullPath(content) + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(path) ? await File.ReadAllBytesAsync(path, token) : null;
        }
        Match match = AssetQueryPattern().Match(uri);
        if (!match.Success)
            match = AssetIdPattern().Match(uri);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 ? await fetchAsset(id, token) : null;
    }

    [GeneratedRegex("[?&]id=(\\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex AssetQueryPattern();

    [GeneratedRegex("(\\d{3,})\\s*$")]
    private static partial Regex AssetIdPattern();
}
