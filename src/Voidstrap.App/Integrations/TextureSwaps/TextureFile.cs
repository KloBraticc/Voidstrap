using System.Buffers.Binary;

namespace Voidstrap.Integrations.TextureSwaps;

internal enum TextureFormat
{
    L8,
    Dxt1,
    Dxt3,
    Dxt5,
    Etc1,
}

// A texture file of Roblox. New pictures go into the very same layout: same format, same size and the same smaller copies.
// Roblox reads the result exactly like its own file, so a swap can't break the way it loads textures.
internal sealed class TextureFile
{
    private const int DdsHeaderBytes = 128;

    private const int KtxHeaderBytes = 64;

    private const uint KtxLittleEndian = 0x04030201;

    private const uint KtxEtc1 = 0x8D64;

    private const int MaxSide = 8192;

    private readonly record struct Level(int Offset, int Length, int Width, int Height);

    private readonly byte[] _file;

    private readonly Level[] _levels;

    private TextureFile(byte[] file, TextureFormat format, Level[] levels)
    {
        _file = file;
        Format = format;
        _levels = levels;
    }

    public TextureFormat Format { get; }

    public int Width => _levels[0].Width;

    public int Height => _levels[0].Height;

    private static ReadOnlySpan<byte> KtxIdentifier => [0xAB, (byte)'K', (byte)'T', (byte)'X', (byte)' ', (byte)'1', (byte)'1', 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    // Null when Roblox uses a layout this doesn't know, such a file is better left alone
    public static TextureFile? Open(byte[] file)
    {
        ReadOnlySpan<byte> bytes = file;
        if (bytes.StartsWith("DDS "u8) && bytes.Length > DdsHeaderBytes)
            return OpenDds(file);
        if (bytes.StartsWith(KtxIdentifier) && bytes.Length > KtxHeaderBytes)
            return OpenKtx(file);
        return null;
    }

    // The whole texture in one shade of gray, or see-through with an alpha of 0. Null if the format can't hold that.
    public byte[]? Fill(byte shade, byte alpha)
    {
        ushort color = (ushort)(Scale(shade, 31) << 11 | Scale(shade, 63) << 5 | Scale(shade, 31));
        (byte low, byte high) = ((byte)color, (byte)(color >> 8));
        byte halfAlpha = (byte)(Scale(alpha, 15) * 0x11);
        byte[]? block = Format switch
        {
            TextureFormat.L8 => [shade],
            TextureFormat.Dxt1 when alpha < 128 => [0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF],
            TextureFormat.Dxt1 => [low, high, low, high, 0, 0, 0, 0],
            TextureFormat.Dxt3 => [.. Enumerable.Repeat(halfAlpha, 8), low, high, low, high, 0, 0, 0, 0],
            TextureFormat.Dxt5 => [alpha, alpha, 0, 0, 0, 0, 0, 0, low, high, low, high, 0, 0, 0, 0],
            _ => null,
        };
        if (block == null)
            return null;
        byte[] result = (byte[])_file.Clone();
        foreach (Level level in _levels)
            for (int offset = 0; offset < level.Length; offset += block.Length)
                block.CopyTo(result, level.Offset + offset);
        return result;
    }

    public bool HoldsNormals => Format is TextureFormat.Dxt5 or TextureFormat.Etc1;

    public NormalMap ReadNormals() => ReadNormals(_levels[0]);

    public byte[] WriteNormals(NormalMap map)
    {
        if (map.Width != Width || map.Height != Height)
            throw new ArgumentException("The water picture has another size than the texture");
        byte[] result = (byte[])_file.Clone();
        foreach (Level level in _levels)
        {
            while (map.Width > level.Width || map.Height > level.Height)
                map = map.Halve();
            WriteNormals(map, level, result);
        }
        return result;
    }

    // Changes every size on its own, so the smaller copies keep the look Roblox gave them
    public byte[] ScaleNormals(float strength)
    {
        if (strength == 1f)
            return _file;
        byte[] result = (byte[])_file.Clone();
        foreach (Level level in _levels)
            WriteNormals(ReadNormals(level).Scale(strength), level, result);
        return result;
    }

    private NormalMap ReadNormals(Level level)
    {
        NormalMap map = new(level.Width, level.Height);
        ReadOnlySpan<byte> blocks = _file.AsSpan(level.Offset, level.Length);
        if (Format == TextureFormat.Dxt5)
            Dxt5Normals.Decode(blocks, map);
        else if (Format == TextureFormat.Etc1)
            Etc1Normals.Decode(blocks, map);
        else
            throw new NotSupportedException("Roblox doesn't keep water as " + Format);
        return map;
    }

    private void WriteNormals(NormalMap map, Level level, byte[] file)
    {
        Span<byte> blocks = file.AsSpan(level.Offset, level.Length);
        if (Format == TextureFormat.Dxt5)
            Dxt5Normals.Encode(map, blocks);
        else if (Format == TextureFormat.Etc1)
            Etc1Normals.Encode(map, blocks);
        else
            throw new NotSupportedException("Roblox doesn't keep water as " + Format);
    }

    private static TextureFile? OpenDds(byte[] file)
    {
        const uint FourCcFlag = 0x4;
        const uint LuminanceFlag = 0x20000;
        ReadOnlySpan<byte> header = file;
        uint pixelFlags = ReadUInt32(header, 80);
        ReadOnlySpan<byte> fourCc = header.Slice(84, 4);
        TextureFormat? format =
            (pixelFlags & FourCcFlag) != 0
                ? fourCc.SequenceEqual("DXT1"u8) ? TextureFormat.Dxt1
                    : fourCc.SequenceEqual("DXT3"u8) ? TextureFormat.Dxt3
                    : fourCc.SequenceEqual("DXT5"u8) ? TextureFormat.Dxt5
                    : null
            : (pixelFlags & LuminanceFlag) != 0 && ReadUInt32(header, 88) == 8 ? TextureFormat.L8
            : null;
        return Open(file, format, ReadUInt32(header, 16), ReadUInt32(header, 12), ReadUInt32(header, 28), DdsHeaderBytes, 0);
    }

    private static TextureFile? OpenKtx(byte[] file)
    {
        ReadOnlySpan<byte> header = file;
        uint keyBytes = ReadUInt32(header, 60);
        if (ReadUInt32(header, 12) != KtxLittleEndian || ReadUInt32(header, 52) > 1 || keyBytes > file.Length)
            return null;
        TextureFormat? format = ReadUInt32(header, 28) == KtxEtc1 ? TextureFormat.Etc1 : null;
        return Open(file, format, ReadUInt32(header, 36), ReadUInt32(header, 40), ReadUInt32(header, 56), KtxHeaderBytes + (int)keyBytes, 4);
    }

    // Every size has to fit into the file before anything is written into it. A KTX file has the length in front of each one.
    private static TextureFile? Open(byte[] file, TextureFormat? format, uint width, uint height, uint count, int offset, int lengthBytes)
    {
        if (format is not { } known || width is 0 or > MaxSide || height is 0 or > MaxSide || count > 14)
            return null;
        Level[] levels = new Level[Math.Max(1, count)];
        for (int index = 0; index < levels.Length; index++)
        {
            (int levelWidth, int levelHeight) = (Math.Max(1, (int)width >> index), Math.Max(1, (int)height >> index));
            int length = LevelBytes(known, levelWidth, levelHeight);
            if (offset + lengthBytes + length > file.Length || lengthBytes > 0 && ReadUInt32(file, offset) != length)
                return null;
            levels[index] = new Level(offset + lengthBytes, length, levelWidth, levelHeight);
            offset += lengthBytes + length;
        }
        return new TextureFile(file, known, levels);
    }

    private static int LevelBytes(TextureFormat format, int width, int height)
    {
        int blocks = ((width + 3) / 4) * ((height + 3) / 4);
        return format switch
        {
            TextureFormat.L8 => width * height,
            TextureFormat.Dxt1 or TextureFormat.Etc1 => blocks * 8,
            _ => blocks * 16,
        };
    }

    private static int Scale(byte value, int top) => (value * top + 127) / 255;

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
}
