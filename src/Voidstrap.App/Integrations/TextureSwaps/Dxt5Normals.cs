using System.Buffers.Binary;

namespace Voidstrap.Integrations.TextureSwaps;

// The water of the desktop versions: sideways is kept in the alpha channel, up and down in green
internal static class Dxt5Normals
{
    private const int BlockBytes = 16;

    // Red and blue are not used, this is what Roblox has there
    private const int UnusedColor = 5 << 11;

    public static void Decode(ReadOnlySpan<byte> blocks, NormalMap map)
    {
        Span<byte> alphas = stackalloc byte[8];
        Span<byte> greens = stackalloc byte[4];
        int columns = (map.Width + 3) / 4;
        for (int block = 0; block < blocks.Length / BlockBytes; block++)
        {
            ReadOnlySpan<byte> data = blocks.Slice(block * BlockBytes, BlockBytes);
            FillAlphas(data[0], data[1], alphas);
            FillGreens(BinaryPrimitives.ReadUInt16LittleEndian(data[8..]), BinaryPrimitives.ReadUInt16LittleEndian(data[10..]), greens);
            ulong alphaBits = BinaryPrimitives.ReadUInt64LittleEndian(data) >> 16;
            uint greenBits = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            for (int pixel = 0; pixel < 16; pixel++)
            {
                int column = block % columns * 4 + pixel % 4;
                int row = block / columns * 4 + pixel / 4;
                if (column >= map.Width || row >= map.Height)
                    continue;
                map.X[row * map.Width + column] = alphas[(int)(alphaBits >> (3 * pixel)) & 7];
                map.Y[row * map.Width + column] = greens[(int)(greenBits >> (2 * pixel)) & 3];
            }
        }
    }

    public static void Encode(NormalMap map, Span<byte> blocks)
    {
        Span<byte> xs = stackalloc byte[16];
        Span<byte> ys = stackalloc byte[16];
        Span<byte> greens = stackalloc byte[4];
        int columns = (map.Width + 3) / 4;
        for (int block = 0; block < blocks.Length / BlockBytes; block++)
        {
            (byte xLow, byte xHigh, byte yLow, byte yHigh) = (255, 0, 255, 0);
            for (int pixel = 0; pixel < 16; pixel++)
            {
                int column = Math.Min(block % columns * 4 + pixel % 4, map.Width - 1);
                int row = Math.Min(block / columns * 4 + pixel / 4, map.Height - 1);
                (byte x, byte y) = (map.X[row * map.Width + column], map.Y[row * map.Width + column]);
                (xs[pixel], ys[pixel]) = (x, y);
                (xLow, xHigh) = (Math.Min(xLow, x), Math.Max(xHigh, x));
                (yLow, yHigh) = (Math.Min(yLow, y), Math.Max(yHigh, y));
            }

            Span<byte> data = blocks.Slice(block * BlockBytes, BlockBytes);
            ulong alphaBits = 0;
            if (xHigh > xLow)
                for (int pixel = 0; pixel < 16; pixel++)
                    alphaBits |= (ulong)Step(xHigh, xLow, xs[pixel], 7) << (3 * pixel);
            BinaryPrimitives.WriteUInt64LittleEndian(data, alphaBits << 16 | (uint)xLow << 8 | xHigh);

            ushort color0 = (ushort)(UnusedColor | (yHigh * 63 + 127) / 255 << 5);
            ushort color1 = (ushort)(UnusedColor | (yLow * 63 + 127) / 255 << 5);
            uint greenBits = 0;
            if (color0 != color1)
            {
                FillGreens(color0, color1, greens);
                for (int pixel = 0; pixel < 16; pixel++)
                    greenBits |= (uint)Step(greens[0], greens[1], ys[pixel], 3) << (2 * pixel);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(data[8..], color0);
            BinaryPrimitives.WriteUInt16LittleEndian(data[10..], color1);
            BinaryPrimitives.WriteUInt32LittleEndian(data[12..], greenBits);
        }
    }

    // The nearest of the evenly spaced values between both ends. The format counts them as first, last, then those between.
    private static int Step(int high, int low, int value, int steps)
    {
        int step = Math.Clamp(((high - value) * steps * 2 + (high - low)) / ((high - low) * 2), 0, steps);
        return step == 0 ? 0 : step == steps ? 1 : step + 1;
    }

    private static void FillAlphas(int first, int second, Span<byte> values)
    {
        values[0] = (byte)first;
        values[1] = (byte)second;
        int steps = first > second ? 7 : 5;
        for (int step = 1; step < steps; step++)
            values[step + 1] = (byte)(((steps - step) * first + step * second) / steps);
        if (first > second)
            return;
        values[6] = 0;
        values[7] = 255;
    }

    private static void FillGreens(ushort color0, ushort color1, Span<byte> values)
    {
        int first = Expand(color0 >> 5 & 63);
        int second = Expand(color1 >> 5 & 63);
        values[0] = (byte)first;
        values[1] = (byte)second;
        values[2] = (byte)((2 * first + second) / 3);
        values[3] = (byte)((first + 2 * second) / 3);
    }

    private static int Expand(int value) => value << 2 | value >> 4;
}
