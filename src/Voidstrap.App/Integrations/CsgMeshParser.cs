using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Voidstrap.Integrations;

internal static class CsgMeshParser
{
    private const int FirstVersion = 2;

    private const int LastVersion = 4;

    private const int HeaderSize = 42;

    private const int VertexSize = 84;

    private const int MaxCount = 500000;

    private static readonly byte[] Magic = "CSGMDL"u8.ToArray();

    private static readonly byte[] Key = [86, 46, 110, 88, 49, 32, 48, 4, 52, 105, 12, 119, 12, 1, 94, 0, 26, 96, 55, 105, 29, 82, 43, 7, 79, 36, 89, 101, 83, 4, 122];

    public static Dictionary<Color, TexturedMesh> Parse(byte[] stored)
    {
        if (stored.Length < HeaderSize + 12)
            return [];
        byte[] data = new byte[stored.Length];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)(stored[i] ^ Key[i % Key.Length]);
        if (!data.AsSpan(0, Magic.Length).SequenceEqual(Magic) || BitConverter.ToInt32(data, Magic.Length) is < FirstVersion or > LastVersion)
            return [];
        long vertexCount = BitConverter.ToUInt32(data, HeaderSize);
        long vertexStart = HeaderSize + 8;
        long indexStart = vertexStart + vertexCount * VertexSize;
        if (BitConverter.ToUInt32(data, HeaderSize + 4) != VertexSize || vertexCount is 0 or > MaxCount || indexStart + 4 > data.Length)
            return [];
        long indexCount = BitConverter.ToUInt32(data, (int)indexStart);
        if (indexCount < 3 || indexStart + 4 + indexCount * 4 > data.Length)
            return [];
        Dictionary<Color, TexturedMesh> meshes = [];
        for (int i = 0; i + 2 < indexCount; i += 3)
        {
            uint[] corners = new uint[3];
            for (int corner = 0; corner < 3; corner++)
                corners[corner] = BitConverter.ToUInt32(data, (int)indexStart + 4 + (i + corner) * 4);
            if (corners.Any(corner => corner >= vertexCount))
                continue;
            int first = (int)(vertexStart + corners[0] * VertexSize);
            Color color = Color.FromRgb(data[first + 24], data[first + 25], data[first + 26]);
            if (!meshes.TryGetValue(color, out TexturedMesh? mesh))
                meshes[color] = mesh = new TexturedMesh();
            foreach (uint corner in corners)
            {
                int offset = (int)(vertexStart + corner * VertexSize);
                mesh.Indices.Add(mesh.Positions.Count);
                mesh.Positions.Add(new Point3D(Number(data, offset), Number(data, offset + 4), Number(data, offset + 8)));
                mesh.Normals.Add(new Vector3D(Number(data, offset + 12), Number(data, offset + 16), Number(data, offset + 20)));
                mesh.Coords.Add(new Point(Number(data, offset + 32), Number(data, offset + 36)));
            }
        }
        return meshes;
    }

    private static double Number(byte[] data, int offset)
    {
        float value = BitConverter.ToSingle(data, offset);
        return float.IsFinite(value) ? value : 0;
    }
}
