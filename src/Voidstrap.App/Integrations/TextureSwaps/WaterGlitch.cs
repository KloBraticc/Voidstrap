namespace Voidstrap.Integrations.TextureSwaps;

// Breaks the water on purpose: pictures out of order, moved squares, tilted squares and smeared lines
internal static class WaterGlitch
{
    private const int MostSquares = 24;

    private const float SteepestTilt = 0.8f;

    // The same settings always give the same water, so the preview shows what the game gets
    public static NormalMap Apply(IReadOnlyList<NormalMap> waves, int source, int slot, float amount)
    {
        Random random = new(unchecked((int)(amount * 100f) * 7919 + slot * 104729 + 0x5EED));
        if (random.NextSingle() < amount * 0.5f)
            source = random.Next(waves.Count);
        NormalMap map = waves[source].Clone();
        int squares = Math.Max(1, (int)MathF.Round(amount * MostSquares));
        for (int square = 0; square < squares; square++)
        {
            int size = 16 << random.Next(3);
            int left = random.Next(map.Width);
            int top = random.Next(map.Height);
            NormalMap other = waves[random.Next(waves.Count)];
            int moveX = random.Next(8, 65);
            int moveY = random.Next(map.Height);
            byte tiltX = NormalMap.ToByte((random.NextSingle() * 2f - 1f) * SteepestTilt);
            byte tiltY = NormalMap.ToByte((random.NextSingle() * 2f - 1f) * SteepestTilt);
            int kind = random.Next(3);
            for (int step = 0; step < size * size; step++)
            {
                int column = (left + step % size) % map.Width;
                int row = (top + step / size) % map.Height;
                int target = row * map.Width + column;
                int from = kind switch
                {
                    0 => (row + moveY) % map.Height * map.Width + (column + moveX) % map.Width,
                    1 => -1,
                    _ => top * map.Width + (column + moveX) % map.Width,
                };
                map.X[target] = from < 0 ? tiltX : other.X[from];
                map.Y[target] = from < 0 ? tiltY : other.Y[from];
            }
        }
        return map;
    }
}
