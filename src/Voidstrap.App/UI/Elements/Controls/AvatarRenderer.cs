using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Windows.Media.Media3D;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Animation;

namespace Voidstrap.UI.Elements.Controls;

internal readonly record struct AvatarCamera(Vector3 Position, Vector3 Look, float FieldOfView);

internal sealed class AvatarRenderer
{
    private const int Samples = 8;

    private const int MaxFragments = 3;

    private const int ShadowSize = 512;

    private const int ContactSize = 64;

    private const int CutoutChunk = 1024;

    private const int GammaSteps = 4096;

    private const float NearPlane = 0.01f;

    private const float ContactReach = 1.1f;

    private const float OcclusionRadius = 0.55f;

    private const float BackdropRadius = 9f;

    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    private static readonly Vector256<float> OffsetX = Vector256.Create(0.5625f, 0.4375f, 0.8125f, 0.3125f, 0.1875f, 0.0625f, 0.6875f, 0.9375f);

    private static readonly Vector256<float> OffsetY = Vector256.Create(0.3125f, 0.6875f, 0.5625f, 0.1875f, 0.8125f, 0.4375f, 0.9375f, 0.0625f);

    private static readonly Vector256<float> AlphaSteps = Vector256.Create(0.5f, 8.5f, 4.5f, 12.5f, 2.5f, 10.5f, 14.5f, 6.5f) * (255f / 16f);

    private static readonly Vector2[] OcclusionTaps = Enumerable.Range(0, 12).Select(i =>
    {
        float angle = i * 2.39996f;
        float reach = MathF.Sqrt((i + 0.5f) / 12f);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * reach;
    }).ToArray();

    private static readonly float[] Linear = Enumerable.Range(0, 257).Select(i => ToLinear(Math.Min(i, 255) / 255f)).ToArray();

    private static readonly byte[] Gamma = Enumerable.Range(0, GammaSteps + 1).Select(i => (byte)MathF.Round(ToGamma(i / (float)GammaSteps) * 255f)).ToArray();

    private static readonly Vector3 SkyLight = new(0.56f, 0.58f, 0.64f);

    private static readonly Vector3 GroundLight = new(0.33f, 0.31f, 0.32f);

    private static readonly Vector3 KeyLight = new(0.80f, 0.76f, 0.70f);

    private static readonly Vector3 RimLight = new(0.30f, 0.33f, 0.42f);

    private readonly AvatarScene _scene;

    private readonly AvatarParticles? _particles;

    private readonly Piece[] _pieces;

    private readonly Vector3[] _world;

    private readonly Vector3[] _normals;

    private readonly Vector3[] _screen;

    private readonly Vector3[] _lit;

    private readonly Vector2[] _coords;

    private readonly int[] _indices;

    private readonly int[] _owners;

    private readonly Triangle[] _triangles;

    private AvatarTexture?[]? _cutouts;

    private readonly float[] _shadow = new float[ShadowSize * ShadowSize];

    private readonly float[] _contact = new float[ContactSize * ContactSize];

    private readonly float[] _blur = new float[ContactSize * ContactSize];

    private float[] _depth = [];

    private int[] _ids = [];

    private float[] _nearest = [];

    public AvatarRenderer(AvatarScene scene)
    {
        _scene = scene;
        _particles = scene.Effects.Count > 0 ? new AvatarParticles(scene.Effects) : null;
        _pieces = new Piece[scene.Pieces.Count];
        int vertices = 0;
        int indices = 0;
        for (int i = 0; i < _pieces.Length; i++)
        {
            AvatarMesh mesh = scene.Pieces[i].Mesh;
            _pieces[i] = new Piece(scene.Pieces[i], vertices);
            vertices += mesh.Positions.Length;
            indices += mesh.Indices.Length / 3 * 3;
        }
        _world = new Vector3[vertices];
        _normals = new Vector3[vertices];
        _screen = new Vector3[vertices];
        _lit = new Vector3[vertices];
        _coords = new Vector2[vertices];
        _indices = new int[indices];
        _owners = new int[indices / 3];
        _triangles = new Triangle[indices / 3];
        int next = 0;
        for (int i = 0; i < _pieces.Length; i++)
        {
            AvatarMesh mesh = _pieces[i].Source.Mesh;
            mesh.Coords.CopyTo(_coords, _pieces[i].Start);
            for (int k = 0; k + 2 < mesh.Indices.Length; k += 3)
            {
                _owners[next / 3] = i;
                _indices[next++] = mesh.Indices[k] + _pieces[i].Start;
                _indices[next++] = mesh.Indices[k + 1] + _pieces[i].Start;
                _indices[next++] = mesh.Indices[k + 2] + _pieces[i].Start;
            }
        }
    }

    public void Render(int[] frame, int width, int height, AvatarCamera camera, double time, double elapsed, AvatarTexture? backdrop)
    {
        _cutouts ??= FindCutouts();
        View view = View.Create(camera, width, height, _scene);
        Dictionary<string, RobloxCFrame> pose = _scene.Rig == null ? new() : AvatarPose.Evaluate(_scene.Rig, time);
        Matrix4x4 Locate(string part, Matrix3D offset) => ToMatrix(pose.TryGetValue(part, out RobloxCFrame bone) ? offset * bone.ToMatrix3D() : offset);
        Run(_pieces.Length, i => Transform(_pieces[i], view, pose, Locate));
        int chunk = Math.Max(256, _triangles.Length / (Workers * 4) + 1);
        Run((_triangles.Length + chunk - 1) / chunk, i => SetUp(i * chunk, Math.Min(_triangles.Length, (i + 1) * chunk), view));
        int shadowRows = ShadowSize / (Workers * 2) + 1;
        Run((ShadowSize + shadowRows - 1) / shadowRows + 1, i =>
        {
            if (i == 0)
                DrawContact(view);
            else
                DrawShadow((i - 1) * shadowRows, Math.Min(ShadowSize, i * shadowRows), view);
        });
        int pixels = width * height;
        if (_nearest.Length != pixels)
        {
            _nearest = new float[pixels];
            _depth = new float[pixels * Samples];
            _ids = new int[pixels * Samples];
        }
        int rows = Math.Max(8, height / (Workers * 4) + 1);
        int bands = (height + rows - 1) / rows;
        Run(bands, i => Rasterize(i * rows, Math.Min(height, (i + 1) * rows), width));
        Run(bands, i => Shade(frame, i * rows, Math.Min(height, (i + 1) * rows), view, backdrop));
        if (_particles != null)
            DrawSprites(frame, _particles.Update((float)elapsed, Locate), view);
    }

    private AvatarTexture?[] FindCutouts()
    {
        AvatarTexture?[] cutouts = new AvatarTexture?[_owners.Length];
        Run(_owners.Length / CutoutChunk + 1, chunk =>
        {
            for (int t = chunk * CutoutChunk; t < Math.Min(_owners.Length, (chunk + 1) * CutoutChunk); t++)
                if (_pieces[_owners[t]].Source.Texture is { Transparent: true } texture && !texture.IsOpaque(_coords[_indices[t * 3]], _coords[_indices[t * 3 + 1]], _coords[_indices[t * 3 + 2]]))
                    cutouts[t] = texture;
        });
        return cutouts;
    }

    private static void Run(int count, Action<int> work)
    {
        if (Workers == 1 || count < 2)
        {
            for (int i = 0; i < count; i++)
                work(i);
            return;
        }
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Workers }, work);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Transform(Piece piece, View view, Dictionary<string, RobloxCFrame> pose, Func<string, Matrix3D, Matrix4x4> locate)
    {
        AvatarMesh mesh = piece.Source.Mesh;
        int count = mesh.Positions.Length;
        Span<Vector3> world = _world.AsSpan(piece.Start, count);
        Span<Vector3> normals = _normals.AsSpan(piece.Start, count);
        if (piece.Source.Skin is AvatarSkin skin)
        {
            Matrix4x4[] bones = Array.ConvertAll(skin.Bones, bone => locate(bone, Matrix3D.Identity));
            for (int i = 0; i < count; i++)
            {
                float weight = skin.Weights[i];
                ref Matrix4x4 first = ref bones[skin.First[i]];
                Vector3 position = Vector3.Transform(mesh.Positions[i], first);
                Vector3 normal = Vector3.TransformNormal(mesh.Normals[i], first);
                if (weight < 1f)
                {
                    ref Matrix4x4 second = ref bones[skin.Second[i]];
                    position = Vector3.Lerp(Vector3.Transform(skin.SecondPositions[i], second), position, weight);
                    normal = Vector3.Lerp(Vector3.TransformNormal(skin.SecondNormals[i], second), normal, weight);
                }
                world[i] = position;
                normals[i] = normal;
            }
        }
        else
        {
            Matrix4x4 matrix = locate(piece.Source.Part, piece.Source.Offset);
            for (int i = 0; i < count; i++)
            {
                world[i] = Vector3.Transform(mesh.Positions[i], matrix);
                normals[i] = Vector3.TransformNormal(mesh.Normals[i], matrix);
            }
        }
        for (int i = 0; i < count; i++)
        {
            _lit[piece.Start + i] = view.ToLight(world[i]);
            _screen[piece.Start + i] = view.Project(world[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SetUp(int from, int to, View view)
    {
        for (int t = from; t < to; t++)
        {
            ref Triangle triangle = ref _triangles[t];
            triangle.MaxY = -1;
            int ia = _indices[t * 3];
            int ib = _indices[t * 3 + 1];
            int ic = _indices[t * 3 + 2];
            Vector3 a = _screen[ia];
            Vector3 b = _screen[ib];
            Vector3 c = _screen[ic];
            if (a.Z <= 0f || b.Z <= 0f || c.Z <= 0f)
                continue;
            float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (!float.IsFinite(area) || MathF.Abs(area) < 1e-7f)
                continue;
            float low = Math.Min(a.X, Math.Min(b.X, c.X));
            float high = Math.Max(a.X, Math.Max(b.X, c.X));
            float top = Math.Min(a.Y, Math.Min(b.Y, c.Y));
            float bottom = Math.Max(a.Y, Math.Max(b.Y, c.Y));
            if (high < 0f || bottom < 0f || low >= view.Width || top >= view.Height)
                continue;
            float inverse = 1f / area;
            triangle.A0 = (b.Y - c.Y) * inverse;
            triangle.B0 = (c.X - b.X) * inverse;
            triangle.C0 = 1f - a.X * triangle.A0 - a.Y * triangle.B0;
            triangle.A1 = (c.Y - a.Y) * inverse;
            triangle.B1 = (a.X - c.X) * inverse;
            triangle.C1 = 1f - b.X * triangle.A1 - b.Y * triangle.B1;
            triangle.MinX = Math.Max(0, (int)low);
            triangle.MaxX = Math.Min(view.Width - 1, (int)high);
            triangle.MinY = Math.Max(0, (int)top);
            triangle.MaxY = Math.Min(view.Height - 1, (int)bottom);
            Vector3 corner = _world[ia];
            Vector3 face = Vector3.Cross(_world[ib] - corner, _world[ic] - corner);
            if (Vector3.Dot(face, _normals[ia] + _normals[ib] + _normals[ic]) < 0f)
                face = -face;
            triangle.Side = Vector3.Dot(face, view.Origin - corner) < 0f ? -1f : 1f;
            if (_pieces[_owners[t]].Source.Texture is AvatarTexture texture)
            {
                Vector2 u = _coords[ib] - _coords[ia];
                Vector2 v = _coords[ic] - _coords[ia];
                float texels = MathF.Abs(u.X * v.Y - u.Y * v.X) * texture.Width * texture.Height;
                triangle.Lod = texels > 0f ? 0.5f * MathF.Log2(texels / MathF.Abs(area)) - 0.35f : 0f;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DrawShadow(int from, int to, View view)
    {
        AvatarTexture?[] cutouts = _cutouts!;
        Array.Fill(_shadow, float.MinValue, from * ShadowSize, (to - from) * ShadowSize);
        for (int t = 0; t < _owners.Length; t++)
        {
            ref readonly Vector3 a = ref _lit[_indices[t * 3]];
            ref readonly Vector3 b = ref _lit[_indices[t * 3 + 1]];
            ref readonly Vector3 c = ref _lit[_indices[t * 3 + 2]];
            if ((a.Y < from && b.Y < from && c.Y < from) || (a.Y > to && b.Y > to && c.Y > to))
                continue;
            FillDepth(_shadow, ShadowSize, from, to, a, b, c, cutouts[t], t);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void FillDepth(float[] target, int size, int from, int to, Vector3 a, Vector3 b, Vector3 c, AvatarTexture? cutout, int t)
    {
        int minY = Math.Max(from, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f));
        int maxY = Math.Min(to - 1, (int)MathF.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
        if (minY > maxY)
            return;
        int minX = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f));
        int maxX = Math.Min(size - 1, (int)MathF.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
        float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        if (minX > maxX || !float.IsFinite(area) || MathF.Abs(area) < 1e-7f)
            return;
        float inverse = 1f / area;
        float stepU = (b.Y - c.Y) * inverse;
        float stepV = (c.Y - a.Y) * inverse;
        for (int y = minY; y <= maxY; y++)
        {
            float py = y + 0.5f;
            float u = ((c.X - b.X) * (py - b.Y) - (c.Y - b.Y) * (minX + 0.5f - b.X)) * inverse;
            float v = ((a.X - c.X) * (py - c.Y) - (a.Y - c.Y) * (minX + 0.5f - c.X)) * inverse;
            int row = y * size;
            for (int x = minX; x <= maxX; x++, u += stepU, v += stepV)
            {
                float w = 1f - u - v;
                if (u < 0f || v < 0f || w < 0f)
                    continue;
                float depth = u * a.Z + v * b.Z + w * c.Z;
                if (depth <= target[row + x])
                    continue;
                if (cutout != null)
                {
                    Vector2 coord = _coords[_indices[t * 3]] * u + _coords[_indices[t * 3 + 1]] * v + _coords[_indices[t * 3 + 2]] * w;
                    if (!cutout.Covers(coord.X, coord.Y))
                        continue;
                }
                target[row + x] = depth;
            }
        }
    }

    private void DrawContact(View view)
    {
        Array.Fill(_contact, float.MinValue);
        for (int t = 0; t < _owners.Length; t++)
        {
            Vector3 a = view.ToContact(_world[_indices[t * 3]]);
            Vector3 b = view.ToContact(_world[_indices[t * 3 + 1]]);
            Vector3 c = view.ToContact(_world[_indices[t * 3 + 2]]);
            if (Math.Max(a.Z, Math.Max(b.Z, c.Z)) > -ContactReach)
                FillDepth(_contact, ContactSize, 0, ContactSize, a, b, c, null, t);
        }
        for (int i = 0; i < _contact.Length; i++)
        {
            float gap = Math.Clamp(1f + _contact[i] / ContactReach, 0f, 1f);
            _contact[i] = gap * gap;
        }
        for (int pass = 0; pass < 3; pass++)
        {
            Blur(_contact, _blur, 1, ContactSize);
            Blur(_blur, _contact, ContactSize, 1);
        }
    }

    private static void Blur(float[] source, float[] target, int step, int line)
    {
        for (int l = 0; l < ContactSize; l++)
        for (int i = 0; i < ContactSize; i++)
        {
            float sum = 0f;
            for (int k = Math.Max(0, i - 1); k <= Math.Min(ContactSize - 1, i + 1); k++)
                sum += source[l * line + k * step];
            target[l * line + i * step] = sum / 3f;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Rasterize(int from, int to, int width)
    {
        Array.Clear(_depth, from * width * Samples, (to - from) * width * Samples);
        Array.Clear(_ids, from * width * Samples, (to - from) * width * Samples);
        AvatarTexture?[] cutouts = _cutouts!;
        ref float depths = ref MemoryMarshal.GetArrayDataReference(_depth);
        ref int ids = ref MemoryMarshal.GetArrayDataReference(_ids);
        for (int t = 0; t < _triangles.Length; t++)
        {
            ref readonly Triangle triangle = ref _triangles[t];
            if (triangle.MaxY < from || triangle.MinY >= to)
                continue;
            float az = _screen[_indices[t * 3]].Z;
            float bz = _screen[_indices[t * 3 + 1]].Z;
            float cz = _screen[_indices[t * 3 + 2]].Z;
            Vector256<float> offset0 = OffsetX * triangle.A0 + OffsetY * triangle.B0 + Vector256.Create(triangle.C0);
            Vector256<float> offset1 = OffsetX * triangle.A1 + OffsetY * triangle.B1 + Vector256.Create(triangle.C1);
            Vector256<int> id = Vector256.Create(t + 1);
            AvatarTexture? cutout = cutouts[t];
            int minY = Math.Max(triangle.MinY, from);
            int maxY = Math.Min(triangle.MaxY, to - 1);
            for (int y = minY; y <= maxY; y++)
            {
                Vector256<float> row0 = offset0 + Vector256.Create(triangle.B0 * y);
                Vector256<float> row1 = offset1 + Vector256.Create(triangle.B1 * y);
                for (int x = triangle.MinX; x <= triangle.MaxX; x++)
                {
                    Vector256<float> w0 = row0 + Vector256.Create(triangle.A0 * x);
                    Vector256<float> w1 = row1 + Vector256.Create(triangle.A1 * x);
                    Vector256<float> w2 = Vector256<float>.One - w0 - w1;
                    Vector256<float> inside = Vector256.GreaterThanOrEqual(Vector256.Min(w0, Vector256.Min(w1, w2)), Vector256<float>.Zero);
                    if (inside == Vector256<float>.Zero)
                        continue;
                    nuint slot = (nuint)((y * width + x) * Samples);
                    Vector256<float> depth = w0 * az + w1 * bz + w2 * cz;
                    Vector256<float> known = Vector256.LoadUnsafe(ref depths, slot);
                    inside &= Vector256.GreaterThan(depth, known);
                    if (inside.AsInt32() == Vector256<int>.Zero)
                        continue;
                    if (cutout != null)
                    {
                        Corner corner = Interpolate(t, triangle, x + 0.5f, y + 0.5f);
                        Vector2 coord = _coords[_indices[t * 3]] * corner.A + _coords[_indices[t * 3 + 1]] * corner.B + _coords[_indices[t * 3 + 2]] * corner.C;
                        inside &= Vector256.GreaterThan(Vector256.Create(cutout.Sample(coord.X, coord.Y, triangle.Lod).W), AlphaSteps);
                        if (inside.AsInt32() == Vector256<int>.Zero)
                            continue;
                    }
                    Vector256.ConditionalSelect(inside, depth, known).StoreUnsafe(ref depths, slot);
                    Vector256.ConditionalSelect(inside.AsInt32(), id, Vector256.LoadUnsafe(ref ids, slot)).StoreUnsafe(ref ids, slot);
                }
            }
        }
        for (int pixel = from * width; pixel < to * width; pixel++)
        {
            Vector256<float> depth = Vector256.LoadUnsafe(ref depths, (nuint)(pixel * Samples));
            Vector128<float> pair = Vector128.Max(depth.GetLower(), depth.GetUpper());
            pair = Vector128.Max(pair, Vector128.Shuffle(pair, Vector128.Create(2, 3, 0, 1)));
            _nearest[pixel] = Math.Max(pair.ToScalar(), pair.GetElement(1));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Corner Interpolate(int t, in Triangle triangle, float px, float py)
    {
        float a = Math.Max(0f, triangle.A0 * px + triangle.B0 * py + triangle.C0);
        float b = Math.Max(0f, triangle.A1 * px + triangle.B1 * py + triangle.C1);
        float c = Math.Max(0f, 1f - (triangle.A0 + triangle.A1) * px - (triangle.B0 + triangle.B1) * py - triangle.C0 - triangle.C1);
        a *= _screen[_indices[t * 3]].Z;
        b *= _screen[_indices[t * 3 + 1]].Z;
        c *= _screen[_indices[t * 3 + 2]].Z;
        float inverse = 1f / Math.Max(a + b + c, 1e-20f);
        return new Corner(a * inverse, b * inverse, c * inverse);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Shade(int[] frame, int from, int to, View view, AvatarTexture? backdrop)
    {
        Span<int> seen = stackalloc int[Samples];
        for (int y = from; y < to; y++)
        for (int x = 0; x < view.Width; x++)
        {
            int pixel = y * view.Width + x;
            Vector4 color = default;
            int open = Samples;
            if (_nearest[pixel] > 0f)
            {
                ReadOnlySpan<int> ids = _ids.AsSpan(pixel * Samples, Samples);
                int kinds = 0;
                float occlusion = -1f;
                for (int s = 0; s < Samples && kinds < MaxFragments; s++)
                {
                    int id = ids[s];
                    if (id == 0 || seen[..kinds].Contains(id))
                        continue;
                    seen[kinds++] = id;
                    float px = 0f;
                    float py = 0f;
                    int hits = 0;
                    for (int k = s; k < Samples; k++)
                        if (ids[k] == id)
                        {
                            px += OffsetX.GetElement(k);
                            py += OffsetY.GetElement(k);
                            hits++;
                        }
                    color += new Vector4(ShadeSurface(id - 1, x + px / hits, y + py / hits, view, ref occlusion), 255f) * hits;
                    open -= hits;
                }
                int covered = Samples - ids.Count(0);
                color *= covered / (float)(Samples - open);
                open = Samples - covered;
            }
            if (open > 0)
                color += ShadeSurroundings(x + 0.5f, y + 0.5f, view, backdrop) * open;
            color = Vector4.Min(color / Samples + new Vector4(0.5f), new Vector4(255f));
            frame[pixel] = (int)color.W << 24 | (int)color.X << 16 | (int)color.Y << 8 | (int)color.Z;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Vector3 ShadeSurface(int t, float px, float py, View view, ref float occlusion)
    {
        ref readonly Triangle triangle = ref _triangles[t];
        AvatarPiece piece = _pieces[_owners[t]].Source;
        Corner corner = Interpolate(t, triangle, px, py);
        int ia = _indices[t * 3];
        int ib = _indices[t * 3 + 1];
        int ic = _indices[t * 3 + 2];
        Vector3 world = _world[ia] * corner.A + _world[ib] * corner.B + _world[ic] * corner.C;
        Vector3 normal = _normals[ia] * corner.A + _normals[ib] * corner.B + _normals[ic] * corner.C;
        float length = normal.LengthSquared();
        normal = length > 1e-12f ? normal * (triangle.Side / MathF.Sqrt(length)) : view.Back;
        Vector3 albedo = piece.Tint;
        if (piece.Texture != null)
        {
            Vector2 coord = _coords[ia] * corner.A + _coords[ib] * corner.B + _coords[ic] * corner.C;
            Vector4 texel = piece.Texture.Sample(coord.X, coord.Y, triangle.Lod);
            albedo *= new Vector3(Decode(texel.Z), Decode(texel.Y), Decode(texel.X));
        }
        Vector3 toEye = Vector3.Normalize(view.Origin - world);
        if (occlusion < 0f)
            occlusion = Occlude(world, normal, px, py, view);
        float facing = Vector3.Dot(normal, view.Light);
        float key = Math.Clamp((facing + 0.2f) / 1.2f, 0f, 1f);
        if (key > 0f)
            key *= Lit(view.ToLight(world + normal * (view.ShadowTexel * 2.5f)), view.ShadowTexel * 1.5f, 2, 1);
        float up = normal.Y * 0.5f + 0.5f;
        float grazing = 1f - Math.Clamp(Vector3.Dot(normal, toEye), 0f, 1f);
        grazing *= grazing * grazing;
        float rim = grazing * Math.Clamp(Vector3.Dot(normal, view.Rim) * 0.7f + 0.5f, 0f, 1f) * occlusion;
        float shine = Math.Clamp(Vector3.Dot(normal, Vector3.Normalize(toEye + view.Light)), 0f, 1f);
        shine *= shine;
        shine *= shine;
        shine *= shine;
        shine *= shine * shine;
        Vector3 light = Vector3.Lerp(GroundLight, SkyLight, up) * occlusion + KeyLight * (key * (0.55f + 0.45f * occlusion));
        Vector3 result = albedo * light + RimLight * rim * (albedo * 0.7f + new Vector3(0.16f)) + KeyLight * (shine * key * 0.055f);
        return new Vector3(Encode(result.X), Encode(result.Y), Encode(result.Z));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private float Occlude(Vector3 world, Vector3 normal, float px, float py, View view)
    {
        Vector3 relative = world - view.Origin;
        float distance = Vector3.Dot(relative, view.Forward);
        Vector3 position = new(Vector3.Dot(relative, view.Right), Vector3.Dot(relative, view.Up), distance);
        Vector3 facing = new(Vector3.Dot(normal, view.Right), Vector3.Dot(normal, view.Up), Vector3.Dot(normal, view.Forward));
        float reach = OcclusionRadius * view.ScaleX / distance;
        float sum = 0f;
        foreach (Vector2 tap in OcclusionTaps)
        {
            float sx = px + tap.X * reach;
            float sy = py + tap.Y * reach;
            if (sx < 0f || sy < 0f || sx >= view.Width || sy >= view.Height)
                continue;
            float inverse = _nearest[(int)sy * view.Width + (int)sx];
            if (inverse <= 0f)
                continue;
            float z = 1f / inverse;
            Vector3 other = new(((int)sx + 0.5f - view.Width * 0.5f) / view.ScaleX * z, (view.Height * 0.5f - (int)sy - 0.5f) / view.ScaleY * z, z);
            other -= position;
            float square = other.LengthSquared();
            float weight = 1f - square / (OcclusionRadius * OcclusionRadius * 2f);
            if (weight <= 0f)
                continue;
            sum += Math.Max(0f, Vector3.Dot(other, facing) / MathF.Sqrt(square + 1e-4f) - 0.12f) * weight;
        }
        return Math.Clamp(1f - sum * (1.9f / OcclusionTaps.Length), 0.15f, 1f);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private float Lit(Vector3 position, float bias, int radius, int stride)
    {
        float fx = (position.X - 0.5f) / stride;
        float fy = (position.Y - 0.5f) / stride;
        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        float tx = fx - x0;
        float ty = fy - y0;
        float depth = position.Z + bias;
        float sum = 0f;
        for (int j = -radius + 1; j <= radius; j++)
        {
            int y = (y0 + j) * stride;
            float wy = j == -radius + 1 ? 1f - ty : j == radius ? ty : 1f;
            for (int i = -radius + 1; i <= radius; i++)
            {
                int x = (x0 + i) * stride;
                float wx = i == -radius + 1 ? 1f - tx : i == radius ? tx : 1f;
                if ((uint)x >= ShadowSize || (uint)y >= ShadowSize || _shadow[y * ShadowSize + x] <= depth)
                    sum += wx * wy;
            }
        }
        float side = radius * 2 - 1;
        return sum / (side * side);
    }

    private Vector4 ShadeSurroundings(float px, float py, View view, AvatarTexture? backdrop)
    {
        Vector3 ray = view.Forward + view.Right * ((px - view.Width * 0.5f) / view.ScaleX) + view.Up * ((view.Height * 0.5f - py) / view.ScaleY);
        Vector4 color = backdrop == null ? default : SampleBackdrop(ray, view, backdrop);
        float drop = view.Ground - view.Origin.Y;
        if (drop >= 0f || ray.Y > -1e-4f)
            return color;
        Vector3 point = view.Origin + ray * (drop / ray.Y);
        float away = new Vector2(point.X - view.Center.X, point.Z - view.Center.Z).Length() / view.GroundRadius;
        if (away >= 1f)
            return color;
        float fade = 1f - away * away;
        float cast = 1f - Lit(view.ToLight(point), view.ShadowTexel * 2f, 3, 2);
        Vector3 spot = view.ToContact(point);
        float dark = 1f - (1f - cast * 0.34f * fade * fade) * (1f - Contact(spot.X, spot.Y) * 0.62f * fade);
        return new Vector4(color.X * (1f - dark), color.Y * (1f - dark), color.Z * (1f - dark), color.W * (1f - dark) + 255f * dark);
    }

    private float Contact(float x, float y)
    {
        x -= 0.5f;
        y -= 0.5f;
        int x0 = (int)MathF.Floor(x);
        int y0 = (int)MathF.Floor(y);
        if (x0 < 0 || y0 < 0 || x0 >= ContactSize - 1 || y0 >= ContactSize - 1)
            return 0f;
        float tx = x - x0;
        float ty = y - y0;
        int slot = y0 * ContactSize + x0;
        float top = _contact[slot] + (_contact[slot + 1] - _contact[slot]) * tx;
        float bottom = _contact[slot + ContactSize] + (_contact[slot + ContactSize + 1] - _contact[slot + ContactSize]) * tx;
        return top + (bottom - top) * ty;
    }

    private static Vector4 SampleBackdrop(Vector3 ray, View view, AvatarTexture backdrop)
    {
        float radius = view.Radius * BackdropRadius;
        float ox = view.Origin.X - view.Center.X;
        float oz = view.Origin.Z - view.Center.Z;
        float a = ray.X * ray.X + ray.Z * ray.Z;
        float b = ox * ray.X + oz * ray.Z;
        float c = ox * ox + oz * oz - radius * radius;
        float root = b * b - a * c;
        if (a < 1e-9f || root < 0f)
            return default;
        float distance = (MathF.Sqrt(root) - b) / a;
        float halfHeight = MathF.PI * radius / 4f;
        float u = MathF.Atan2(ox + ray.X * distance, oz + ray.Z * distance) / (MathF.PI * 2f) * 4f;
        float v = 0.5f - (view.Origin.Y + ray.Y * distance - view.Center.Y) / (halfHeight * 2f);
        float pixelsPerTile = MathF.PI * radius / 2f * view.ScaleX / Math.Max(distance, 0.01f);
        Vector4 texel = backdrop.Sample(Mirror(u), Mirror(v), MathF.Log2(Math.Max(backdrop.Width / pixelsPerTile, 1f)));
        return new Vector4(texel.Z, texel.Y, texel.X, 255f);
    }

    private static float Mirror(float value)
    {
        value -= MathF.Floor(value * 0.5f) * 2f;
        return Math.Clamp(value > 1f ? 2f - value : value, 0f, 0.99999f);
    }

    private void DrawSprites(int[] frame, IReadOnlyList<AvatarSprite> sprites, View view)
    {
        foreach (AvatarSprite sprite in sprites)
        {
            Vector3 center = view.Project(sprite.Position);
            float half = sprite.Half * view.ScaleX * center.Z;
            if (center.Z <= 0f || half < 0.25f)
                continue;
            int minX = Math.Max(0, (int)(center.X - half));
            int maxX = Math.Min(view.Width - 1, (int)(center.X + half));
            int minY = Math.Max(0, (int)(center.Y - half));
            int maxY = Math.Min(view.Height - 1, (int)(center.Y + half));
            for (int y = minY; y <= maxY; y++)
            for (int x = minX; x <= maxX; x++)
            {
                int pixel = y * view.Width + x;
                if (_nearest[pixel] >= center.Z)
                    continue;
                float glow = Glow((x + 0.5f - center.X) / half, (y + 0.5f - center.Y) / half, sprite.Star) * 255f;
                if (glow < 1f)
                    continue;
                int existing = frame[pixel];
                int red = Math.Min(255, ((existing >> 16) & 255) + (int)(sprite.Color.X * glow));
                int green = Math.Min(255, ((existing >> 8) & 255) + (int)(sprite.Color.Y * glow));
                int blue = Math.Min(255, (existing & 255) + (int)(sprite.Color.Z * glow));
                int alpha = Math.Max((existing >> 24) & 255, Math.Max(red, Math.Max(green, blue)));
                frame[pixel] = alpha << 24 | red << 16 | green << 8 | blue;
            }
        }
    }

    private static float Glow(float dx, float dy, bool star)
    {
        float glow = Math.Max(0f, 1f - MathF.Sqrt(dx * dx + dy * dy));
        float value = glow * glow;
        if (!star)
            return value;
        dx = MathF.Abs(dx);
        dy = MathF.Abs(dy);
        float ray = Math.Max(0f, 1f - dx * 9f) * Math.Max(0f, 1f - dy) + Math.Max(0f, 1f - dy * 9f) * Math.Max(0f, 1f - dx);
        return Math.Min(1f, value * value + ray);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Decode(float value)
    {
        int index = (int)value;
        return Linear[index] + (Linear[index + 1] - Linear[index]) * (value - index);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Encode(float value)
    {
        if (value > 0.75f)
            value = 0.75f + 0.25f * (1f - MathF.Exp((0.75f - value) * 4f));
        return Gamma[(int)(Math.Max(value, 0f) * GammaSteps)];
    }

    public static Vector3 ToLinear(System.Windows.Media.Color color) => new(ToLinear(color.R / 255f), ToLinear(color.G / 255f), ToLinear(color.B / 255f));

    private static float ToLinear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);

    private static float ToGamma(float value) => value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;

    internal static Matrix4x4 ToMatrix(Matrix3D m) =>
        new((float)m.M11, (float)m.M12, (float)m.M13, 0f, (float)m.M21, (float)m.M22, (float)m.M23, 0f, (float)m.M31, (float)m.M32, (float)m.M33, 0f, (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, 1f);

    private readonly record struct Piece(AvatarPiece Source, int Start);

    private readonly record struct Corner(float A, float B, float C);

    private struct Triangle
    {
        public float A0;
        public float B0;
        public float C0;
        public float A1;
        public float B1;
        public float C1;
        public float Lod;
        public float Side;
        public int MinX;
        public int MaxX;
        public int MinY;
        public int MaxY;
    }

    private sealed class View
    {
        public required Vector3 Origin { get; init; }

        public required Vector3 Forward { get; init; }

        public required Vector3 Right { get; init; }

        public required Vector3 Up { get; init; }

        public required Vector3 Light { get; init; }

        public required Vector3 LightRight { get; init; }

        public required Vector3 LightUp { get; init; }

        public required Vector3 Rim { get; init; }

        public required Vector3 Center { get; init; }

        public required float Radius { get; init; }

        public required float Ground { get; init; }

        public required float ScaleX { get; init; }

        public required float ScaleY { get; init; }

        public required int Width { get; init; }

        public required int Height { get; init; }

        public Vector3 Back => -Forward;

        public float GroundRadius => Radius * 1.6f;

        public float ShadowTexel => Radius * 2.2f / ShadowSize;

        public static View Create(AvatarCamera camera, int width, int height, AvatarScene scene)
        {
            Vector3 forward = Vector3.Normalize(camera.Look);
            Vector3 right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            Vector3 level = Vector3.Normalize(new Vector3(forward.X, 0f, forward.Z));
            Vector3 light = Vector3.Normalize(right * -0.55f + Vector3.UnitY * 0.95f - level * 0.85f);
            Vector3 lightRight = Vector3.Normalize(Vector3.Cross(light, Vector3.UnitY));
            float scale = 0.5f / MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
            Rect3D bounds = scene.Bounds;
            return new View
            {
                Origin = camera.Position,
                Forward = forward,
                Right = right,
                Up = Vector3.Cross(right, forward),
                Light = light,
                LightRight = lightRight,
                LightUp = Vector3.Cross(lightRight, light),
                Rim = Vector3.Normalize(right * 0.7f + Vector3.UnitY * 0.5f + level * 0.8f),
                Center = new Vector3((float)(bounds.X + bounds.SizeX / 2), (float)(bounds.Y + bounds.SizeY / 2), (float)(bounds.Z + bounds.SizeZ / 2)),
                Radius = Math.Max(0.5f * new Vector3((float)bounds.SizeX, (float)bounds.SizeY, (float)bounds.SizeZ).Length(), 0.01f),
                Ground = (float)scene.Ground,
                ScaleX = scale * width,
                ScaleY = scale * width,
                Width = width,
                Height = height,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 Project(Vector3 world)
        {
            world -= Origin;
            float z = Vector3.Dot(world, Forward);
            if (z < NearPlane)
                return default;
            float inverse = 1f / z;
            return new Vector3(Width * 0.5f + Vector3.Dot(world, Right) * ScaleX * inverse, Height * 0.5f - Vector3.Dot(world, Up) * ScaleY * inverse, inverse);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector3 ToLight(Vector3 world)
        {
            world -= Center;
            float scale = 1f / ShadowTexel;
            return new Vector3(Vector3.Dot(world, LightRight) * scale + ShadowSize * 0.5f, Vector3.Dot(world, LightUp) * scale + ShadowSize * 0.5f, Vector3.Dot(world, Light));
        }

        public Vector3 ToContact(Vector3 world)
        {
            float scale = ContactSize / (Radius * 2.2f);
            return new Vector3((world.X - Center.X) * scale + ContactSize * 0.5f, (world.Z - Center.Z) * scale + ContactSize * 0.5f, Math.Min(0f, Ground - world.Y));
        }
    }
}
