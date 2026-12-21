using System.Buffers.Binary;
using System.Text;

namespace Voidstrap.Utility;

internal static class EmbeddedArtwork
{
    private const int MaxTagBytes = 32 * 1024 * 1024;
    private const int MaxMovieBytes = 64 * 1024 * 1024;
    private const byte FrontCover = 3;

    internal static byte[]? Read(string path)
    {
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> magic = stackalloc byte[8];
            if (stream.ReadAtLeast(magic, 8, false) < 8)
                return null;
            stream.Position = 0;
            if (magic[0] == 'I' && magic[1] == 'D' && magic[2] == '3')
                return ReadId3(stream);
            if (magic[0] == 'f' && magic[1] == 'L' && magic[2] == 'a' && magic[3] == 'C')
                return ReadFlac(stream);
            if (magic[4] == 'f' && magic[5] == 't' && magic[6] == 'y' && magic[7] == 'p')
                return ReadMp4(stream);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or EndOfStreamException)
        {
            return null;
        }
    }

    private static byte[]? ReadId3(FileStream stream)
    {
        byte[] header = ReadExactly(stream, 10);
        int version = header[3];
        byte flags = header[5];
        int size = SyncSafe(header.AsSpan(6, 4));
        if (version is < 2 or > 4 || size <= 0 || size > MaxTagBytes)
            return null;
        byte[] tag = ReadExactly(stream, size);
        if ((flags & 0x80) != 0 && version < 4)
            tag = RemoveUnsync(tag);

        int offset = 0;
        if ((flags & 0x40) != 0 && version >= 3)
            offset = version == 4 ? SyncSafe(tag.AsSpan(0, 4)) : BinaryPrimitives.ReadInt32BigEndian(tag) + 4;

        int idLength = version == 2 ? 3 : 4;
        int headerLength = version == 2 ? 6 : 10;
        byte[]? first = null;
        while (offset + headerLength <= tag.Length && tag[offset] != 0)
        {
            string id = Encoding.ASCII.GetString(tag, offset, idLength);
            int frameSize = version switch
            {
                2 => (tag[offset + 3] << 16) | (tag[offset + 4] << 8) | tag[offset + 5],
                3 => BinaryPrimitives.ReadInt32BigEndian(tag.AsSpan(offset + 4, 4)),
                _ => SyncSafe(tag.AsSpan(offset + 4, 4)),
            };
            byte formatFlags = version == 2 ? (byte)0 : tag[offset + 9];
            int start = offset + headerLength;
            if (frameSize <= 0 || start + frameSize > tag.Length)
                break;
            offset = start + frameSize;
            if (id != "APIC" && id != "PIC")
                continue;
            if (version == 4 && (formatFlags & 0x0C) != 0)
                continue;
            if (version == 3 && (formatFlags & 0xC0) != 0)
                continue;

            ReadOnlySpan<byte> frame = tag.AsSpan(start, frameSize);
            if (version == 4 && (formatFlags & 0x01) != 0)
                frame = frame.Length > 4 ? frame[4..] : [];
            byte[] body = version == 4 && (formatFlags & 0x02) != 0 ? RemoveUnsync(frame.ToArray()) : frame.ToArray();
            if (ParsePicture(body, id == "PIC") is not (byte type, byte[] image))
                continue;
            if (type == FrontCover)
                return image;
            first ??= image;
        }
        return first;
    }

    private static (byte Type, byte[] Image)? ParsePicture(byte[] body, bool legacy)
    {
        if (body.Length < 4)
            return null;
        byte encoding = body[0];
        int index = 1;
        if (legacy)
            index += 3;
        else
        {
            while (index < body.Length && body[index] != 0)
                index++;
            index++;
        }
        if (index >= body.Length)
            return null;
        byte type = body[index++];
        bool wide = encoding is 1 or 2;
        while (index < body.Length)
        {
            if (!wide && body[index] == 0)
            {
                index++;
                break;
            }
            if (wide && index + 1 < body.Length && body[index] == 0 && body[index + 1] == 0)
            {
                index += 2;
                break;
            }
            index += wide ? 2 : 1;
        }
        return index < body.Length ? (type, body[index..]) : null;
    }

    private static byte[]? ReadFlac(FileStream stream)
    {
        stream.Position = 4;
        byte[]? first = null;
        while (true)
        {
            byte[] header = ReadExactly(stream, 4);
            bool last = (header[0] & 0x80) != 0;
            int type = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            if (type == 6 && length is > 32 and <= MaxTagBytes)
            {
                byte[] block = ReadExactly(stream, length);
                if (ParseFlacPicture(block) is (uint pictureType, byte[] image))
                {
                    if (pictureType == FrontCover)
                        return image;
                    first ??= image;
                }
            }
            else
                stream.Seek(length, SeekOrigin.Current);
            if (last || stream.Position >= stream.Length)
                return first;
        }
    }

    private static (uint Type, byte[] Image)? ParseFlacPicture(byte[] block)
    {
        uint type = BinaryPrimitives.ReadUInt32BigEndian(block);
        int index = 4;
        for (int field = 0; field < 2; field++)
        {
            if (index + 4 > block.Length)
                return null;
            int length = BinaryPrimitives.ReadInt32BigEndian(block.AsSpan(index, 4));
            index += 4 + length;
        }
        index += 16;
        if (index + 4 > block.Length)
            return null;
        int size = BinaryPrimitives.ReadInt32BigEndian(block.AsSpan(index, 4));
        index += 4;
        return size > 0 && index + size <= block.Length ? (type, block.AsSpan(index, size).ToArray()) : null;
    }

    private static byte[]? ReadMp4(FileStream stream)
    {
        while (stream.Position + 8 <= stream.Length)
        {
            long atomStart = stream.Position;
            byte[] header = ReadExactly(stream, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerSize = 8;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(ReadExactly(stream, 8));
                headerSize = 16;
            }
            else if (size == 0)
                size = stream.Length - atomStart;
            if (size < headerSize)
                return null;
            if (Encoding.ASCII.GetString(header, 4, 4) == "moov")
            {
                long bodySize = size - headerSize;
                if (bodySize > MaxMovieBytes)
                    return null;
                byte[] movie = ReadExactly(stream, (int)bodySize);
                return FindCover(movie, ["udta", "meta", "ilst", "covr", "data"]);
            }
            stream.Position = atomStart + size;
        }
        return null;
    }

    private static byte[]? FindCover(ReadOnlySpan<byte> data, string[] path)
    {
        int offset = 0;
        while (offset + 8 <= data.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (size < 8 || offset + size > data.Length)
                return null;
            string name = Encoding.ASCII.GetString(data.Slice(offset + 4, 4));
            if (name == path[0])
            {
                ReadOnlySpan<byte> body = data.Slice(offset + 8, size - 8);
                if (path.Length == 1)
                    return body.Length > 8 ? body[8..].ToArray() : null;
                if (name == "meta")
                    body = body.Length > 4 ? body[4..] : [];
                return FindCover(body, path[1..]);
            }
            offset += size;
        }
        return null;
    }

    private static byte[] ReadExactly(Stream stream, int count)
    {
        byte[] buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static int SyncSafe(ReadOnlySpan<byte> value) =>
        ((value[0] & 0x7F) << 21) | ((value[1] & 0x7F) << 14) | ((value[2] & 0x7F) << 7) | (value[3] & 0x7F);

    private static byte[] RemoveUnsync(byte[] data)
    {
        List<byte> result = new(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            result.Add(data[i]);
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0x00)
                i++;
        }
        return [.. result];
    }
}
