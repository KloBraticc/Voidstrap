using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.Animation;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.Integrations;

internal static class AvatarTucking
{
    private const float Spacing = 0.26f;

    private const int MaxPasses = 6;

    private const int MaxTriangles = 12000;

    private const float Reach = 0.24f;

    private const float Outside = 0.3f;

    private const float BodyMargin = 0.09f;

    private const float LayerMargin = 0.025f;

    private const float CellSize = 0.5f;

    private const float MinimumFacing = 0.25f;

    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    private readonly record struct Face(Vector3 Corner, Vector3 First, Vector3 Second, Vector3 Normal, Vector3 Middle, float Radius);

    public static void Apply(List<AvatarPiece> pieces, int bodyPieces, IReadOnlyDictionary<string, RobloxCFrame> world, string headPart)
    {
        int[] layers = Enumerable.Range(0, pieces.Count).Where(i => pieces[i].Skin != null).ToArray();
        if (layers.Length == 0)
            return;
        Dictionary<string, Matrix4x4> frames = world.ToDictionary(p => p.Key, p => AvatarRenderer.ToMatrix(p.Value.ToMatrix3D()), StringComparer.Ordinal);
        List<Face> covers = new();
        Dictionary<(string, int, int, int), List<int>> cells = new();
        foreach (int index in layers.Reverse())
        {
            AvatarPiece piece = pieces[index];
            Vector3[] positions = Place(piece, piece.Mesh.Positions, frames, false);
            Vector3[] normals = Place(piece, piece.Mesh.Normals, frames, true);
            string[] owners = Array.ConvertAll(piece.Skin!.First, bone => piece.Skin.Bones[bone]);
            if (covers.Count > 0)
            {
                Vector3[] moves = Measure(positions, normals, owners, piece.Mesh.Indices, covers, cells, LayerMargin);
                pieces[index] = piece = Move(piece, moves, frames);
                for (int i = 0; i < positions.Length; i++)
                    positions[i] += moves[i];
            }
            AddFaces(positions, normals, owners, piece.Mesh.Indices, covers, cells);
        }
        HashSet<string> covered = cells.Keys.Select(cell => cell.Item1).ToHashSet(StringComparer.Ordinal);
        for (int i = 0; i < bodyPieces; i++)
        {
            AvatarPiece piece = pieces[i];
            if (piece.Skin != null || piece.Part == headPart || !frames.TryGetValue(piece.Part, out Matrix4x4 frame) || !covered.Contains(piece.Part))
                continue;
            AvatarMesh mesh = Divide(piece.Mesh);
            Vector3[] positions = Array.ConvertAll(mesh.Positions, p => Vector3.Transform(p, frame));
            Vector3[] normals = Array.ConvertAll(mesh.Normals, n => Vector3.TransformNormal(n, frame));
            string[] owners = new string[positions.Length];
            Array.Fill(owners, piece.Part);
            Vector3[] moves = Measure(positions, normals, owners, mesh.Indices, covers, cells, BodyMargin);
            if (Array.TrueForAll(moves, move => move == Vector3.Zero) || !Matrix4x4.Invert(frame, out Matrix4x4 inverse))
                continue;
            for (int k = 0; k < moves.Length; k++)
                mesh.Positions[k] += Vector3.TransformNormal(moves[k], inverse);
            pieces[i] = piece with { Mesh = mesh };
        }
    }

    private static Vector3[] Place(AvatarPiece piece, Vector3[] source, Dictionary<string, Matrix4x4> frames, bool direction)
    {
        AvatarSkin skin = piece.Skin!;
        Matrix4x4[] bones = Array.ConvertAll(skin.Bones, bone => frames[bone]);
        Vector3[] placed = new Vector3[source.Length];
        for (int i = 0; i < placed.Length; i++)
            placed[i] = direction ? Vector3.TransformNormal(source[i], bones[skin.First[i]]) : Vector3.Transform(source[i], bones[skin.First[i]]);
        return placed;
    }

    private static AvatarPiece Move(AvatarPiece piece, Vector3[] moves, Dictionary<string, Matrix4x4> frames)
    {
        AvatarSkin skin = piece.Skin!;
        Matrix4x4[] inverse = Array.ConvertAll(skin.Bones, bone => Matrix4x4.Invert(frames[bone], out Matrix4x4 result) ? result : Matrix4x4.Identity);
        Vector3[] first = new Vector3[moves.Length];
        Vector3[] second = new Vector3[moves.Length];
        for (int i = 0; i < moves.Length; i++)
        {
            first[i] = piece.Mesh.Positions[i] + Vector3.TransformNormal(moves[i], inverse[skin.First[i]]);
            second[i] = skin.SecondPositions[i] + Vector3.TransformNormal(moves[i], inverse[skin.Second[i]]);
        }
        return piece with { Mesh = piece.Mesh with { Positions = first }, Skin = skin with { SecondPositions = second } };
    }

    private static (int X, int Y, int Z) Cell(Vector3 point) => ((int)MathF.Floor(point.X / CellSize), (int)MathF.Floor(point.Y / CellSize), (int)MathF.Floor(point.Z / CellSize));

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void AddFaces(Vector3[] positions, Vector3[] normals, string[] owners, int[] indices, List<Face> covers, Dictionary<(string, int, int, int), List<int>> cells)
    {
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            (int a, int b, int c) = (indices[t], indices[t + 1], indices[t + 2]);
            Vector3 first = positions[b] - positions[a];
            Vector3 second = positions[c] - positions[a];
            Vector3 normal = Vector3.Cross(first, second);
            float length = normal.Length();
            if (length < 1e-9f)
                continue;
            normal /= Vector3.Dot(normal, normals[a] + normals[b] + normals[c]) < 0f ? -length : length;
            Vector3 middle = positions[a] + (first + second) / 3f;
            float radius = MathF.Sqrt(Math.Max(Vector3.DistanceSquared(middle, positions[a]), Math.Max(Vector3.DistanceSquared(middle, positions[b]), Vector3.DistanceSquared(middle, positions[c]))));
            (int x, int y, int z) low = Cell(middle - new Vector3(radius + Outside));
            (int x, int y, int z) high = Cell(middle + new Vector3(radius + Outside));
            foreach (string part in owners[a] == owners[b] && owners[b] == owners[c] ? [owners[a]] : new[] { owners[a], owners[b], owners[c] }.Distinct())
                for (int x = low.x; x <= high.x; x++)
                for (int y = low.y; y <= high.y; y++)
                for (int z = low.z; z <= high.z; z++)
                {
                    if (!cells.TryGetValue((part, x, y, z), out List<int>? cell))
                        cells[(part, x, y, z)] = cell = new List<int>();
                    cell.Add(covers.Count);
                }
            covers.Add(new Face(positions[a], first, second, normal, middle, radius));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Vector3[] Measure(Vector3[] positions, Vector3[] normals, string[] owners, int[] indices, List<Face> covers, Dictionary<(string, int, int, int), List<int>> cells, float margin)
    {
        Dictionary<Vector3, int> groups = new();
        int[] group = new int[positions.Length];
        List<Vector3> directions = new();
        List<int> samples = new();
        for (int i = 0; i < positions.Length; i++)
        {
            Vector3 key = Vector3.Round(positions[i] * 2048f);
            if (!groups.TryGetValue(key, out group[i]))
            {
                groups[key] = group[i] = directions.Count;
                directions.Add(Vector3.Zero);
                samples.Add(i);
            }
            directions[group[i]] += normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : Vector3.Zero;
        }
        float[] depths = new float[directions.Count];
        Parallel.For(0, depths.Length, new ParallelOptions { MaxDegreeOfParallelism = Workers }, g =>
        {
            depths[g] = float.NaN;
            Vector3 direction = directions[g];
            if (direction.LengthSquared() < 1e-6f)
                return;
            directions[g] = direction = Vector3.Normalize(direction);
            (int x, int y, int z) = Cell(positions[samples[g]]);
            if (cells.TryGetValue((owners[samples[g]], x, y, z), out List<int>? cell))
                depths[g] = Cast(positions[samples[g]], direction, covers, cell);
        });
        float[] settled = (float[])depths.Clone();
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            (int a, int b, int c) = (group[indices[t]], group[indices[t + 1]], group[indices[t + 2]]);
            float lowest = float.MinNumber(depths[a], float.MinNumber(depths[b], depths[c]));
            settled[a] = Math.Min(settled[a], lowest);
            settled[b] = Math.Min(settled[b], lowest);
            settled[c] = Math.Min(settled[c], lowest);
        }
        Vector3[] moves = new Vector3[positions.Length];
        for (int i = 0; i < moves.Length; i++)
            if (settled[group[i]] < margin)
                moves[i] = directions[group[i]] * Math.Max(settled[group[i]] - margin, -Reach);
        return moves;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static float Cast(Vector3 origin, Vector3 direction, List<Face> covers, List<int> cell)
    {
        float highest = float.NaN;
        ReadOnlySpan<Face> faces = CollectionsMarshal.AsSpan(covers);
        foreach (int index in cell)
        {
            ref readonly Face face = ref faces[index];
            float facing = Vector3.Dot(face.Normal, direction);
            if (facing < MinimumFacing)
                continue;
            float along = Vector3.Dot(face.Middle - origin, direction);
            if (Vector3.DistanceSquared(origin + direction * along, face.Middle) > face.Radius * face.Radius)
                continue;
            float distance = Vector3.Dot(face.Corner - origin, face.Normal) / facing;
            if (distance < -Reach || distance > Outside || distance <= highest)
                continue;
            Vector3 point = origin + direction * distance - face.Corner;
            float aa = Vector3.Dot(face.First, face.First);
            float ab = Vector3.Dot(face.First, face.Second);
            float bb = Vector3.Dot(face.Second, face.Second);
            float pa = Vector3.Dot(point, face.First);
            float pb = Vector3.Dot(point, face.Second);
            float scale = aa * bb - ab * ab;
            float u = (bb * pa - ab * pb) / scale;
            float v = (aa * pb - ab * pa) / scale;
            if (u >= -0.01f && v >= -0.01f && u + v <= 1.01f)
                highest = distance;
        }
        return highest;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static AvatarMesh Divide(AvatarMesh mesh)
    {
        List<Vector3> positions = new(mesh.Positions);
        List<Vector3> normals = new(mesh.Normals);
        List<Vector2> coords = new(mesh.Coords);
        List<int> indices = new(mesh.Indices);
        for (int pass = 0; pass < MaxPasses && indices.Count / 3 < MaxTriangles; pass++)
        {
            Dictionary<(int, int), int> middles = new();
            int Split(int a, int b)
            {
                if (Vector3.DistanceSquared(positions[a], positions[b]) <= Spacing * Spacing)
                    return -1;
                (int, int) key = a < b ? (a, b) : (b, a);
                if (!middles.TryGetValue(key, out int middle))
                {
                    middles[key] = middle = positions.Count;
                    positions.Add((positions[a] + positions[b]) / 2f);
                    normals.Add((normals[a] + normals[b]) / 2f);
                    coords.Add((coords[a] + coords[b]) / 2f);
                }
                return middle;
            }
            List<int> next = new(indices.Count * 2);
            for (int t = 0; t + 2 < indices.Count; t += 3)
            {
                (int a, int b, int c) = (indices[t], indices[t + 1], indices[t + 2]);
                (int ab, int bc, int ca) = (Split(a, b), Split(b, c), Split(c, a));
                int splits = (ab >= 0 ? 1 : 0) + (bc >= 0 ? 1 : 0) + (ca >= 0 ? 1 : 0);
                if (splits == 3)
                {
                    next.AddRange([a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca]);
                    continue;
                }
                if (splits == 0)
                {
                    next.AddRange([a, b, c]);
                    continue;
                }
                while (splits == 1 ? ab < 0 : ca >= 0)
                    (a, b, c, ab, bc, ca) = (b, c, a, bc, ca, ab);
                next.AddRange(splits == 1 ? [a, ab, c, ab, b, c] : [ab, b, bc, a, ab, bc, a, bc, c]);
            }
            bool done = next.Count == indices.Count;
            indices = next;
            if (done)
                break;
        }
        return new AvatarMesh(positions.ToArray(), normals.ToArray(), coords.ToArray(), indices.ToArray());
    }
}
