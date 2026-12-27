using System.Buffers.Binary;

namespace Voidstrap.Integrations.TextureSwaps;

// The water of the Android version, which Sober and Mocktail run: sideways is kept in red, up and down in green and how much
// it faces the sky in blue. An ETC1 block is split into two halves of eight pixels. Each half has one color, and every pixel
// is that color made brighter or darker by one of two amounts.
internal static class Etc1Normals
{
    private const int BlockBytes = 8;

    private static readonly int[] SmallSteps = [2, 5, 9, 13, 18, 24, 33, 47];

    private static readonly int[] LargeSteps = [8, 17, 29, 42, 60, 80, 106, 183];

    private readonly record struct Color(int Red, int Green, int Blue);

    public static void Decode(ReadOnlySpan<byte> blocks, NormalMap map)
    {
        int columns = (map.Width + 3) / 4;
        for (int block = 0; block < blocks.Length / BlockBytes; block++)
        {
            uint high = BinaryPrimitives.ReadUInt32BigEndian(blocks[(block * BlockBytes)..]);
            uint low = BinaryPrimitives.ReadUInt32BigEndian(blocks[(block * BlockBytes + 4)..]);
            bool flipped = (high & 1) != 0;
            (Color first, Color second) = ReadColors(high);
            for (int pixel = 0; pixel < 16; pixel++)
            {
                (int x, int y) = (pixel >> 2, pixel & 3);
                int column = block % columns * 4 + x;
                int row = block / columns * 4 + y;
                if (column >= map.Width || row >= map.Height)
                    continue;
                bool secondHalf = (flipped ? y : x) >= 2;
                int table = (int)(high >> (secondHalf ? 2 : 5) & 7);
                int step = (low >> pixel & 1) != 0 ? LargeSteps[table] : SmallSteps[table];
                if ((low >> (pixel + 16) & 1) != 0)
                    step = -step;
                Color color = secondHalf ? second : first;
                map.X[row * map.Width + column] = (byte)Math.Clamp(color.Red + step, 0, 255);
                map.Y[row * map.Width + column] = (byte)Math.Clamp(color.Green + step, 0, 255);
            }
        }
    }

    public static void Encode(NormalMap map, Span<byte> blocks)
    {
        Span<Color> pixels = stackalloc Color[16];
        int columns = (map.Width + 3) / 4;
        for (int block = 0; block < blocks.Length / BlockBytes; block++)
        {
            for (int pixel = 0; pixel < 16; pixel++)
            {
                int column = Math.Min(block % columns * 4 + (pixel >> 2), map.Width - 1);
                int row = Math.Min(block / columns * 4 + (pixel & 3), map.Height - 1);
                pixels[pixel] = ToColor(map.X[row * map.Width + column], map.Y[row * map.Width + column]);
            }
            ulong upright = EncodeBlock(pixels, false, out int uprightError);
            ulong flipped = EncodeBlock(pixels, true, out int flippedError);
            BinaryPrimitives.WriteUInt64BigEndian(blocks[(block * BlockBytes)..], flippedError < uprightError ? flipped : upright);
        }
    }

    private static ulong EncodeBlock(ReadOnlySpan<Color> pixels, bool flipped, out int error)
    {
        Span<Color> halves = stackalloc Color[2];
        for (int pixel = 0; pixel < 16; pixel++)
        {
            ref Color sum = ref halves[Half(pixel, flipped)];
            Color color = pixels[pixel];
            sum = new Color(sum.Red + color.Red, sum.Green + color.Green, sum.Blue + color.Blue);
        }

        // The second color is saved as the difference to the first one if they are close, that leaves more bits for both
        (Color first, Color second) = (Shrink(halves[0], 31), Shrink(halves[1], 31));
        bool close = Fits(second.Red - first.Red) && Fits(second.Green - first.Green) && Fits(second.Blue - first.Blue);
        uint high;
        if (close)
        {
            high =
                (uint)first.Red << 27 | (uint)(second.Red - first.Red & 7) << 24
                | (uint)first.Green << 19 | (uint)(second.Green - first.Green & 7) << 16
                | (uint)first.Blue << 11 | (uint)(second.Blue - first.Blue & 7) << 8
                | 2;
        }
        else
        {
            (first, second) = (Shrink(halves[0], 15), Shrink(halves[1], 15));
            high =
                (uint)first.Red << 28 | (uint)second.Red << 24
                | (uint)first.Green << 20 | (uint)second.Green << 16
                | (uint)first.Blue << 12 | (uint)second.Blue << 8;
        }
        (first, second) = ReadColors(high);

        uint low = 0;
        int firstTable = PickSteps(pixels, flipped, 0, first, ref low, out int firstError);
        int secondTable = PickSteps(pixels, flipped, 1, second, ref low, out int secondError);
        error = firstError + secondError;
        high |= (uint)firstTable << 5 | (uint)secondTable << 2 | (flipped ? 1u : 0u);
        return (ulong)high << 32 | low;
    }

    // A step moves all three channels by the same amount. So only the summed distance of a pixel to the color matters, and the
    // squared error of a step is 3 * step * step - 2 * step * distance plus a part that no step can change.
    private static int PickSteps(ReadOnlySpan<Color> pixels, bool flipped, int half, Color color, ref uint low, out int error)
    {
        Span<int> distances = stackalloc int[8];
        Span<int> places = stackalloc int[8];
        int count = 0;
        int constant = 0;
        for (int pixel = 0; pixel < 16; pixel++)
        {
            if (Half(pixel, flipped) != half)
                continue;
            (int red, int green, int blue) = (pixels[pixel].Red - color.Red, pixels[pixel].Green - color.Green, pixels[pixel].Blue - color.Blue);
            constant += red * red + green * green + blue * blue;
            places[count] = pixel;
            distances[count++] = red + green + blue;
        }

        int best = 0;
        int bestError = int.MaxValue;
        for (int table = 0; table < SmallSteps.Length; table++)
        {
            (int small, int large) = (SmallSteps[table], LargeSteps[table]);
            int sum = 0;
            foreach (int distance in distances)
            {
                int far = Math.Abs(distance) * 2;
                sum += Math.Min(small * (3 * small - far), large * (3 * large - far));
            }
            if (sum < bestError)
                (best, bestError) = (table, sum);
        }

        for (int index = 0; index < count; index++)
        {
            int far = Math.Abs(distances[index]) * 2;
            (int small, int large) = (SmallSteps[best], LargeSteps[best]);
            if (large * (3 * large - far) < small * (3 * small - far))
                low |= 1u << places[index];
            if (distances[index] < 0)
                low |= 1u << (places[index] + 16);
        }
        error = constant + bestError;
        return best;
    }

    private static int Half(int pixel, bool flipped) => (flipped ? pixel & 3 : pixel >> 2) >> 1;

    private static (Color First, Color Second) ReadColors(uint high)
    {
        if ((high & 2) == 0)
        {
            Color individual(int shift) =>
                new((int)(high >> (shift + 16) & 15) * 17, (int)(high >> (shift + 8) & 15) * 17, (int)(high >> shift & 15) * 17);
            return (individual(12), individual(8));
        }
        Color first = new((int)(high >> 27 & 31), (int)(high >> 19 & 31), (int)(high >> 11 & 31));
        Color second = new(first.Red + Signed(high >> 24), first.Green + Signed(high >> 16), first.Blue + Signed(high >> 8));
        return (Expand(first), Expand(second));
    }

    // Three bits, from -4 to 3
    private static int Signed(uint bits) => (int)(bits & 7 ^ 4) - 4;

    private static bool Fits(int difference) => difference is >= -4 and <= 3;

    private static Color Expand(Color color) =>
        new(color.Red << 3 | color.Red >> 2, color.Green << 3 | color.Green >> 2, color.Blue << 3 | color.Blue >> 2);

    // The average of eight added up pixels, on a smaller scale
    private static Color Shrink(Color sum, int top) => new(Shrink(sum.Red, top), Shrink(sum.Green, top), Shrink(sum.Blue, top));

    private static int Shrink(int sum, int top) => (sum * top + 1020) / 2040;

    private static Color ToColor(byte x, byte y)
    {
        float slopeX = NormalMap.ToSlope(x);
        float slopeY = NormalMap.ToSlope(y);
        return new Color(x, y, NormalMap.ToByte(MathF.Sqrt(MathF.Max(0f, 1f - slopeX * slopeX - slopeY * slopeY))));
    }
}
