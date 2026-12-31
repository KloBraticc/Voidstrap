using System.Buffers.Binary;

namespace Voidstrap.Integrations;

internal static class ShaderPack
{
    private const int HeaderBytes = 20;

    private const int NameBytes = 64;

    private const int ShaderBytes = 68;

    public static bool IsShaderPack(ReadOnlySpan<byte> data) => data.Length > HeaderBytes && data.StartsWith("RBXS"u8);

    public static IReadOnlyList<string> ReadNames(ReadOnlySpan<byte> data)
    {
        int groups = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        int start = HeaderBytes + groups * NameBytes;
        if (start + (long)count * ShaderBytes > data.Length)
            return [];
        List<string> names = new(count);
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> name = data.Slice(start + index * ShaderBytes, NameBytes);
            int end = name.IndexOf((byte)0);
            name = end < 0 ? name : name[..end];
            if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)' ', (byte)'~'))
                return [];
            names.Add(Encoding.ASCII.GetString(name));
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }
}
