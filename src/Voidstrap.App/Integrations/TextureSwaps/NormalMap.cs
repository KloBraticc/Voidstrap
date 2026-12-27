namespace Voidstrap.Integrations.TextureSwaps;

// Which way every point of the water leans, sideways and up or down. 128 is flat, 0 and 255 are as steep as it gets.
internal sealed class NormalMap(int width, int height)
{
    private const float HeightSlope = 4f;

    public int Width { get; } = width;

    public int Height { get; } = height;

    public byte[] X { get; } = new byte[width * height];

    public byte[] Y { get; } = new byte[width * height];

    public static float ToSlope(byte value) => value / 127.5f - 1f;

    public static byte ToByte(float slope) => (byte)Math.Clamp((int)MathF.Round((slope + 1f) * 127.5f), 0, 255);

    public static NormalMap Flat(int width, int height)
    {
        NormalMap map = new(width, height);
        Array.Fill(map.X, ToByte(0f));
        Array.Fill(map.Y, ToByte(0f));
        return map;
    }

    // Bright parts of a picture become the tops of the ripples. The edges wrap around, the water is tiled in the game.
    public static NormalMap FromHeights(byte[] heights, int width, int height)
    {
        NormalMap map = new(width, height);
        for (int row = 0; row < height; row++)
        {
            int above = (row + height - 1) % height * width;
            int below = (row + 1) % height * width;
            int current = row * width;
            for (int column = 0; column < width; column++)
            {
                int left = (column + width - 1) % width;
                int right = (column + 1) % width;
                float x = (heights[current + left] - heights[current + right]) / 255f * HeightSlope;
                float y = (heights[above + column] - heights[below + column]) / 255f * HeightSlope;
                float length = MathF.Sqrt(x * x + y * y + 1f);
                map.X[current + column] = ToByte(x / length);
                map.Y[current + column] = ToByte(y / length);
            }
        }
        return map;
    }

    public NormalMap Clone()
    {
        NormalMap copy = new(Width, Height);
        X.CopyTo(copy.X, 0);
        Y.CopyTo(copy.Y, 0);
        return copy;
    }

    // 0 is flat, 1 changes nothing, more makes it choppier
    public NormalMap Scale(float strength)
    {
        if (strength == 1f)
            return this;
        NormalMap scaled = new(Width, Height);
        for (int index = 0; index < X.Length; index++)
        {
            float x = ToSlope(X[index]) * strength;
            float y = ToSlope(Y[index]) * strength;
            float length = MathF.Max(1f, MathF.Sqrt(x * x + y * y));
            scaled.X[index] = ToByte(x / length);
            scaled.Y[index] = ToByte(y / length);
        }
        return scaled;
    }

    // The next smaller copy, which Roblox uses for water that is further away
    public NormalMap Halve()
    {
        NormalMap half = new(Math.Max(1, Width / 2), Math.Max(1, Height / 2));
        for (int row = 0; row < half.Height; row++)
        {
            int above = row * 2 * Width;
            int below = Math.Min(row * 2 + 1, Height - 1) * Width;
            for (int column = 0; column < half.Width; column++)
            {
                int left = column * 2;
                int right = Math.Min(left + 1, Width - 1);
                int target = row * half.Width + column;
                half.X[target] = (byte)((X[above + left] + X[above + right] + X[below + left] + X[below + right] + 2) / 4);
                half.Y[target] = (byte)((Y[above + left] + Y[above + right] + Y[below + left] + Y[below + right] + 2) / 4);
            }
        }
        return half;
    }
}
