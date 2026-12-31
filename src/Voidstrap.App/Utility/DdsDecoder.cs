using Voidstrap.Integrations;

namespace Voidstrap.Utility;

internal static class DdsDecoder
{
    private const int HeaderBytes = 128;

    private const int Dx10HeaderBytes = 20;

    private const int MaxSide = 8192;

    private const int MaxDepth = 2048;

    private const long MaxSheetPixels = 32L * 1024 * 1024;

    private const int VolumeFlag = 0x200000;

    private const int VolumeDimension = 4;

    private enum Format
    {
        Uncompressed,
        Components,
        Dxt1,
        Dxt3,
        Dxt5,
        Bc4,
        Bc5,
        Bc6Unsigned,
        Bc6Signed,
        Bc7,
    }

    private readonly record struct Layout(Format Format, int Bits = 0, uint Red = 0, uint Green = 0, uint Blue = 0, uint Alpha = 0, int Channels = 0, bool IsFloat = false);

    public static bool TryDecode(byte[] dds, int wantedSize, out int width, out int height, out byte[] bgra)
    {
        width = 0;
        height = 0;
        bgra = [];
        if (dds.Length < HeaderBytes || !dds.AsSpan().StartsWith("DDS "u8))
            return false;
        height = BitConverter.ToInt32(dds, 12);
        width = BitConverter.ToInt32(dds, 16);
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide)
            return false;
        bool isDx10 = ReadFourCc(dds) == "DX10";
        int dataOffset = isDx10 ? HeaderBytes + Dx10HeaderBytes : HeaderBytes;
        if (dds.Length < dataOffset || (isDx10 ? ReadDxgi(BitConverter.ToInt32(dds, HeaderBytes)) : ReadLegacy(dds)) is not { } layout)
            return false;
        bool isVolume = isDx10 ? BitConverter.ToInt32(dds, HeaderBytes + 4) == VolumeDimension : (BitConverter.ToInt32(dds, 112) & VolumeFlag) != 0;
        int depth = isVolume ? Math.Clamp(BitConverter.ToInt32(dds, 24), 1, MaxDepth) : 1;
        int rowBytes = RowBytes(width, height * depth, layout.Bits, dds.Length - dataOffset);
        if (depth > 1)
            return DecodeSheet(dds, dataOffset, layout, rowBytes, depth, ref width, ref height, out bgra);
        if (layout.Format is not (Format.Uncompressed or Format.Components))
            SkipLargerLevels(dds, layout.Format, wantedSize, ref dataOffset, ref width, ref height);
        return DecodeSlice(dds, dataOffset, width, height, layout, rowBytes, out bgra);
    }

    private static Layout? ReadDxgi(int format) =>
        format switch
        {
            2 => new Layout(Format.Components, 32, Channels: 4, IsFloat: true),
            10 => new Layout(Format.Components, 16, Channels: 4, IsFloat: true),
            11 => new Layout(Format.Components, 16, Channels: 4),
            16 => new Layout(Format.Components, 32, Channels: 2, IsFloat: true),
            24 => new Layout(Format.Uncompressed, 32, 0x3FF, 0xFFC00, 0x3FF00000, 0xC0000000),
            27 or 28 or 29 => new Layout(Format.Uncompressed, 32, 0xFF, 0xFF00, 0xFF0000, 0xFF000000),
            34 => new Layout(Format.Components, 16, Channels: 2, IsFloat: true),
            35 => new Layout(Format.Components, 16, Channels: 2),
            41 => new Layout(Format.Components, 32, Channels: 1, IsFloat: true),
            49 => new Layout(Format.Uncompressed, 16, 0xFF, 0xFF00),
            54 => new Layout(Format.Components, 16, Channels: 1, IsFloat: true),
            56 => new Layout(Format.Components, 16, Channels: 1),
            61 or 65 => new Layout(Format.Uncompressed, 8, 0xFF, 0xFF, 0xFF),
            70 or 71 or 72 => new Layout(Format.Dxt1),
            73 or 74 or 75 => new Layout(Format.Dxt3),
            76 or 77 or 78 => new Layout(Format.Dxt5),
            79 or 80 or 81 => new Layout(Format.Bc4),
            82 or 83 or 84 => new Layout(Format.Bc5),
            85 => new Layout(Format.Uncompressed, 16, 0xF800, 0x7E0, 0x1F),
            86 => new Layout(Format.Uncompressed, 16, 0x7C00, 0x3E0, 0x1F, 0x8000),
            87 or 90 or 91 => new Layout(Format.Uncompressed, 32, 0xFF0000, 0xFF00, 0xFF, 0xFF000000),
            88 or 92 or 93 => new Layout(Format.Uncompressed, 32, 0xFF0000, 0xFF00, 0xFF),
            94 or 95 => new Layout(Format.Bc6Unsigned),
            96 => new Layout(Format.Bc6Signed),
            97 or 98 or 99 => new Layout(Format.Bc7),
            115 => new Layout(Format.Uncompressed, 16, 0xF00, 0xF0, 0xF, 0xF000),
            _ => null,
        };

    private static Layout? ReadLegacy(byte[] dds)
    {
        int flags = BitConverter.ToInt32(dds, 80);
        int bits = BitConverter.ToInt32(dds, 88);
        uint red = BitConverter.ToUInt32(dds, 92);
        uint alpha = (flags & 0x1) != 0 ? BitConverter.ToUInt32(dds, 104) : 0;
        if ((flags & 0x4) != 0)
            return ReadFourCc(dds) switch
            {
                "DXT1" => new Layout(Format.Dxt1),
                "DXT2" or "DXT3" => new Layout(Format.Dxt3),
                "DXT4" or "DXT5" => new Layout(Format.Dxt5),
                "ATI1" or "BC4U" or "BC4S" => new Layout(Format.Bc4),
                "ATI2" or "BC5U" or "BC5S" => new Layout(Format.Bc5),
                "$\0\0\0" => ReadDxgi(11),
                "o\0\0\0" => ReadDxgi(54),
                "p\0\0\0" => ReadDxgi(34),
                "q\0\0\0" => ReadDxgi(10),
                "r\0\0\0" => ReadDxgi(41),
                "s\0\0\0" => ReadDxgi(16),
                "t\0\0\0" => ReadDxgi(2),
                _ => null,
            };
        if (bits is not (8 or 16 or 24 or 32))
            return null;
        if ((flags & 0x40) != 0)
            return new Layout(Format.Uncompressed, bits, red, BitConverter.ToUInt32(dds, 96), BitConverter.ToUInt32(dds, 100), alpha);
        if ((flags & 0x20000) != 0)
            return new Layout(Format.Uncompressed, bits, red, red, red, alpha);
        uint only = BitConverter.ToUInt32(dds, 104);
        return (flags & 0x2) != 0 ? new Layout(Format.Uncompressed, bits, only, only, only) : null;
    }

    private static bool DecodeSheet(byte[] dds, int dataOffset, Layout layout, int rowBytes, int depth, ref int width, ref int height, out byte[] bgra)
    {
        bgra = [];
        int columns = (int)Math.Ceiling(Math.Sqrt(depth));
        int rows = (depth + columns - 1) / columns;
        if ((long)width * columns * height * rows > MaxSheetPixels)
            return DecodeSlice(dds, dataOffset, width, height, layout, rowBytes, out bgra);
        long sliceBytes = SliceBytes(width, height, layout, rowBytes);
        int pictureRow = width * 4;
        byte[] sheet = new byte[pictureRow * columns * height * rows];
        for (int index = 0; index < depth; index++)
        {
            if (!DecodeSlice(dds, (int)Math.Min(dds.Length, dataOffset + sliceBytes * index), width, height, layout, rowBytes, out byte[] slice))
                return false;
            int start = index / columns * height * pictureRow * columns + index % columns * pictureRow;
            for (int row = 0; row < height; row++)
                slice.AsSpan(row * pictureRow, pictureRow).CopyTo(sheet.AsSpan(start + row * pictureRow * columns));
        }
        width *= columns;
        height *= rows;
        bgra = sheet;
        return true;
    }

    private static bool DecodeSlice(byte[] dds, int dataOffset, int width, int height, Layout layout, int rowBytes, out byte[] bgra)
    {
        bgra = [];
        if (dataOffset + SliceBytes(width, height, layout, rowBytes) > dds.Length)
            return false;
        switch (layout.Format)
        {
            case Format.Uncompressed:
                bgra = DecodeUncompressed(dds, dataOffset, width, height, rowBytes, layout);
                return true;
            case Format.Components:
                bgra = DecodeComponents(dds, dataOffset, width, height, layout);
                return true;
            case Format.Bc4:
                bgra = KtxDecoder.DecodeBc4(dds, dataOffset, width, height);
                return true;
            case Format.Bc5:
                bgra = KtxDecoder.DecodeBc5(dds, dataOffset, width, height);
                return true;
            case Format.Bc6Unsigned:
                return NativeImaging.TryDecodeBlocks(dds.AsSpan(dataOffset), BlockFormat.Bc6Unsigned, width, height, out bgra);
            case Format.Bc6Signed:
                return NativeImaging.TryDecodeBlocks(dds.AsSpan(dataOffset), BlockFormat.Bc6Signed, width, height, out bgra);
            case Format.Bc7:
                return NativeImaging.TryDecodeBlocks(dds.AsSpan(dataOffset), BlockFormat.Bc7, width, height, out bgra);
            default:
                bgra = DecodeBlocks(dds, dataOffset, width, height, layout.Format);
                return true;
        }
    }

    private static long SliceBytes(int width, int height, Layout layout, int rowBytes) =>
        layout.Format switch
        {
            Format.Uncompressed => (long)rowBytes * height,
            Format.Components => (long)width * height * layout.Channels * (layout.Bits / 8),
            _ => BlockDataBytes(width, height, layout.Format),
        };

    private static int RowBytes(int width, int rows, int bits, long available)
    {
        int tight = width * bits / 8;
        int aligned = (tight + 3) & ~3;
        return (long)aligned * rows > available ? tight : aligned;
    }

    private static void SkipLargerLevels(byte[] dds, Format format, int wantedSize, ref int dataOffset, ref int width, ref int height)
    {
        for (int levels = BitConverter.ToInt32(dds, 28); levels > 1 && width / 2 >= wantedSize && height / 2 >= wantedSize; levels--)
        {
            long next = dataOffset + BlockDataBytes(width, height, format);
            if (next + BlockDataBytes(width / 2, height / 2, format) > dds.Length)
                return;
            dataOffset = (int)next;
            width /= 2;
            height /= 2;
        }
    }

    private static long BlockDataBytes(int width, int height, Format format) =>
        (long)((width + 3) / 4) * ((height + 3) / 4) * (format is Format.Dxt1 or Format.Bc4 ? 8 : 16);

    private static string ReadFourCc(byte[] dds) => (BitConverter.ToInt32(dds, 80) & 0x4) != 0 ? Encoding.Latin1.GetString(dds, 84, 4) : "";

    private static byte[] DecodeComponents(byte[] dds, int dataOffset, int width, int height, Layout layout)
    {
        byte[] bgra = new byte[checked(width * height * 4)];
        int size = layout.Bits / 8;
        Span<byte> pixel = stackalloc byte[4];
        for (int target = 0, source = dataOffset; target < bgra.Length; target += 4)
        {
            pixel.Clear();
            pixel[3] = byte.MaxValue;
            for (int channel = 0; channel < layout.Channels; channel++, source += size)
            {
                double value = !layout.IsFloat ? BitConverter.ToUInt16(dds, source) / (double)ushort.MaxValue
                    : size == 2 ? (double)BitConverter.ToHalf(dds, source)
                    : BitConverter.ToSingle(dds, source);
                pixel[channel] = (byte)Math.Round(Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1) * byte.MaxValue);
            }
            if (layout.Channels == 1)
                pixel[1] = pixel[2] = pixel[0];
            bgra[target] = pixel[2];
            bgra[target + 1] = pixel[1];
            bgra[target + 2] = pixel[0];
            bgra[target + 3] = pixel[3];
        }
        return bgra;
    }

    private static byte[] DecodeUncompressed(byte[] dds, int dataOffset, int width, int height, int rowBytes, Layout layout)
    {
        (int rShift, int rBits) = MaskParts(layout.Red);
        (int gShift, int gBits) = MaskParts(layout.Green);
        (int bShift, int bBits) = MaskParts(layout.Blue);
        (int aShift, int aBits) = MaskParts(layout.Alpha);
        byte[] bgra = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            int rowStart = dataOffset + y * rowBytes;
            int outRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                uint pixel = layout.Bits switch
                {
                    8 => dds[rowStart + x],
                    16 => BitConverter.ToUInt16(dds, rowStart + x * 2),
                    24 => (uint)(dds[rowStart + x * 3] | (dds[rowStart + x * 3 + 1] << 8) | (dds[rowStart + x * 3 + 2] << 16)),
                    _ => BitConverter.ToUInt32(dds, rowStart + x * 4),
                };
                int target = outRow + x * 4;
                bgra[target] = (byte)Scale(Extract(pixel, bShift, bBits), bBits);
                bgra[target + 1] = (byte)Scale(Extract(pixel, gShift, gBits), gBits);
                bgra[target + 2] = (byte)Scale(Extract(pixel, rShift, rBits), rBits);
                bgra[target + 3] = aBits > 0 ? (byte)Scale(Extract(pixel, aShift, aBits), aBits) : (byte)255;
            }
        }
        return bgra;
    }

    private static int Extract(uint pixel, int shift, int bits) => bits <= 0 ? 0 : (int)((pixel >> shift) & (uint)((1 << bits) - 1));

    private static int Scale(int value, int bits)
    {
        if (bits <= 0)
            return 0;
        return bits >= 8 ? value >> (bits - 8) : value * 255 / ((1 << bits) - 1);
    }

    private static (int Shift, int Bits) MaskParts(uint mask)
    {
        if (mask == 0)
            return (0, 0);
        int shift = 0;
        while ((mask & 1u) == 0)
        {
            mask >>= 1;
            shift++;
        }
        int bits = 0;
        while ((mask & 1u) != 0)
        {
            mask >>= 1;
            bits++;
        }
        return (shift, bits);
    }

    private static byte[] DecodeBlocks(byte[] dds, int dataOffset, int width, int height, Format format)
    {
        int blocksX = (width + 3) / 4;
        int blocksY = (height + 3) / 4;
        int blockBytes = format == Format.Dxt1 ? 8 : 16;
        byte[] bgra = new byte[checked(width * height * 4)];
        byte[] pixelColors = new byte[64];
        byte[] pixelAlpha = new byte[16];
        for (int by = 0; by < blocksY; by++)
        {
            for (int bx = 0; bx < blocksX; bx++)
            {
                int blockStart = dataOffset + (by * blocksX + bx) * blockBytes;
                // The colors are the last 8 bytes of a block, DXT3 and DXT5 have the alpha in front of them
                DecodeColorBlock(dds, blockStart + blockBytes - 8, format != Format.Dxt1, pixelColors);
                if (format == Format.Dxt3)
                    DecodeDxt3Alpha(dds, blockStart, pixelAlpha);
                else if (format == Format.Dxt5)
                    DecodeDxt5Alpha(dds, blockStart, pixelAlpha);
                for (int py = 0; py < 4; py++)
                {
                    int pixelY = by * 4 + py;
                    if (pixelY >= height)
                        break;
                    for (int px = 0; px < 4; px++)
                    {
                        int pixelX = bx * 4 + px;
                        if (pixelX >= width)
                            break;
                        int pixelIndex = py * 4 + px;
                        int target = (pixelY * width + pixelX) * 4;
                        bgra[target] = pixelColors[pixelIndex * 4];
                        bgra[target + 1] = pixelColors[pixelIndex * 4 + 1];
                        bgra[target + 2] = pixelColors[pixelIndex * 4 + 2];
                        bgra[target + 3] = format == Format.Dxt1 ? pixelColors[pixelIndex * 4 + 3] : pixelAlpha[pixelIndex];
                    }
                }
            }
        }
        return bgra;
    }

    private static void DecodeColorBlock(byte[] dds, int blockStart, bool forceOpaquePalette, byte[] pixelsOut)
    {
        ushort c0 = BitConverter.ToUInt16(dds, blockStart);
        ushort c1 = BitConverter.ToUInt16(dds, blockStart + 2);
        Span<byte> colors = stackalloc byte[16];
        Expand565(c0, colors, 0);
        Expand565(c1, colors, 4);
        bool transparentMode = !forceOpaquePalette && c0 <= c1;
        for (int channel = 0; channel < 4; channel++)
        {
            byte a = colors[channel];
            byte b = colors[4 + channel];
            if (transparentMode)
            {
                colors[8 + channel] = (byte)((a + b) / 2);
                colors[12 + channel] = 0;
            }
            else
            {
                colors[8 + channel] = (byte)((a * 2 + b + 1) / 3);
                colors[12 + channel] = (byte)((a + b * 2 + 1) / 3);
            }
        }
        if (transparentMode)
        {
            colors[8 + 3] = 255;
            colors[15] = 0;
        }
        uint indices = BitConverter.ToUInt32(dds, blockStart + 4);
        for (int pixelIndex = 0; pixelIndex < 16; pixelIndex++)
        {
            uint code = (indices >> (pixelIndex * 2)) & 0x3u;
            int source = (int)code * 4;
            int target = pixelIndex * 4;
            pixelsOut[target] = colors[source];
            pixelsOut[target + 1] = colors[source + 1];
            pixelsOut[target + 2] = colors[source + 2];
            pixelsOut[target + 3] = colors[source + 3];
        }
    }

    private static void Expand565(ushort value, Span<byte> target, int offset)
    {
        int r = (value >> 11) & 0x1F;
        int g = (value >> 5) & 0x3F;
        int b = value & 0x1F;
        target[offset] = (byte)((b * 527 + 23) >> 6);
        target[offset + 1] = (byte)((g * 259 + 33) >> 6);
        target[offset + 2] = (byte)((r * 527 + 23) >> 6);
        target[offset + 3] = 255;
    }

    private static void DecodeDxt3Alpha(byte[] dds, int blockStart, byte[] alphaPalette)
    {
        for (int pixelIndex = 0; pixelIndex < 16; pixelIndex++)
        {
            int nibble = dds[blockStart + pixelIndex / 2];
            alphaPalette[pixelIndex] = (byte)((pixelIndex & 1) == 0 ? (nibble & 0xF) * 17 : (nibble >> 4) * 17);
        }
    }

    private static void DecodeDxt5Alpha(byte[] dds, int blockStart, byte[] pixelsOut)
    {
        byte a0 = dds[blockStart];
        byte a1 = dds[blockStart + 1];
        Span<byte> alphaPalette = stackalloc byte[8];
        alphaPalette[0] = a0;
        alphaPalette[1] = a1;
        if (a0 > a1)
        {
            for (int i = 2; i < 8; i++)
                alphaPalette[i] = (byte)(((8 - i) * a0 + (i - 1) * a1) / 7);
        }
        else
        {
            for (int i = 2; i < 6; i++)
                alphaPalette[i] = (byte)(((6 - i) * a0 + (i - 1) * a1) / 5);
            alphaPalette[6] = 0;
            alphaPalette[7] = 255;
        }
        ulong codes = BitConverter.ToUInt64(dds, blockStart + 2);
        for (int pixelIndex = 0; pixelIndex < 16; pixelIndex++)
        {
            int code = (int)((codes >> (pixelIndex * 3)) & 0x7u);
            pixelsOut[pixelIndex] = alphaPalette[code];
        }
    }
}
