using System.Numerics;
using System.Runtime.Intrinsics;

namespace Voidstrap.Integrations.Overlays;

internal sealed class HomepageMatte(bool opaque)
{
    private const uint ColorMask = 0x00FFFFFF;
    private const uint Opaque = 0xFF000000;
    private const int BaseTile = 8;
    private const int MinimumEdge = 8;
    private const int FadeTiles = 12;
    private const int FadeReach = 4;
    private const int SoftRange = 14;
    private const int EdgeRadius = 2;
    private const int LooseSupport = 3;
    private const int SolidSupport = 4;
    private const int TextContrast = 90;

    public static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
    private static readonly uint[] KnownPages = [0x121215, 0x121218];

    private readonly record struct Page(uint Color, float Scale, float Weight);

    private readonly record struct Tile(uint Color, float Share, int Range);

    private readonly record struct Patch(int Page, float Own, float Trust);

    private enum Area : byte
    {
        Outside,
        Plain,
        Mixed,
    }

    private readonly record struct Fade(float Weight, int First, int Last);

    private readonly Page[] _pages = new Page[2];
    private readonly Dictionary<uint, int> _votes = [];
    private Tile[] _tiles = [];
    private Patch[] _patches = [];
    private float[] _shade = [];
    private Area[] _areas = [];
    private uint[] _covers = [];
    private Fade[] _fades = [];
    private int _width;
    private int _height;
    private int _tile;
    private int _columns;
    private int _rows;

    public unsafe bool Analyze(byte[] source, int width, int height)
    {
        if (width < MinimumEdge || height < MinimumEdge)
            return false;
        Resize(source, width, height);
        fixed (byte* start = source)
        {
            uint* pixels = (uint*)start;
            Parallel.For(0, _rows, Workers, row => ReadTiles(pixels, row));
            if (!FindPages())
                return false;
            Parallel.For(0, _rows, Workers, FindFade);
            KeepTallFades();
            Parallel.For(0, _rows, Workers, SpreadTrust);
            Parallel.For(0, _rows, Workers, row => CoverTiles(pixels, row));
        }
        return true;
    }

    public bool NeedsBackground(int column, int row) => _areas[row / _tile * _columns + column] != Area.Outside;

    public int TileSize => _tile;

    public unsafe void Compose(byte[] source, byte[] background, byte[] overlay)
    {
        int bytes = _width * _height * 4;
        if (source.Length < bytes || background.Length < bytes || overlay.Length < bytes)
            throw new ArgumentException("The homepage buffers do not match the analyzed frame");
        fixed (byte* sourceStart = source)
        fixed (byte* backgroundStart = background)
        fixed (byte* overlayStart = overlay)
        {
            uint* pixels = (uint*)sourceStart;
            uint* behind = (uint*)backgroundStart;
            uint* target = (uint*)overlayStart;
            Parallel.For(0, _rows, Workers, row => ComposeTiles(pixels, behind, target, row));
        }
    }

    private void Resize(byte[] source, int width, int height)
    {
        if (source.Length < checked(width * height * 4))
            throw new ArgumentException("The homepage frame does not match its size");
        if (width == _width && height == _height)
            return;
        _width = width;
        _height = height;
        _tile = BaseTile * Math.Max(1, (int)MathF.Round(height / 1080f));
        _columns = (width + _tile - 1) / _tile;
        _rows = (height + _tile - 1) / _tile;
        _tiles = new Tile[_columns * _rows];
        _patches = new Patch[_tiles.Length];
        _shade = new float[_tiles.Length];
        _areas = new Area[_tiles.Length];
        _covers = new uint[width * height];
        _fades = new Fade[_rows];
    }

    private unsafe void ReadTiles(uint* pixels, int row)
    {
        int top = row * _tile;
        int bottom = Math.Min(_height, top + _tile);
        for (int column = 0; column < _columns; column++)
        {
            int left = column * _tile;
            int right = Math.Min(_width, left + _tile);
            uint first = pixels[(long)top * _width + left] & ColorMask;
            _tiles[row * _columns + column] = IsFlat(pixels, left, top, right, bottom, first)
                ? new Tile(first, 1f, 0)
                : ReadMixedTile(pixels, left, top, right, bottom, first);
        }
    }

    private unsafe bool IsFlat(uint* pixels, int left, int top, int right, int bottom, uint color)
    {
        Vector256<uint> mask = Vector256.Create(ColorMask);
        Vector256<uint> expected = Vector256.Create(color);
        for (int y = top; y < bottom; y++)
        {
            uint* line = pixels + (long)y * _width;
            int x = left;
            for (; x + Vector256<uint>.Count <= right; x += Vector256<uint>.Count)
                if ((Vector256.Load(line + x) & mask) != expected)
                    return false;
            for (; x < right; x++)
                if ((line[x] & ColorMask) != color)
                    return false;
        }
        return true;
    }

    private unsafe Tile ReadMixedTile(uint* pixels, int left, int top, int right, int bottom, uint first)
    {
        ReadOnlySpan<uint> corners =
        [
            first,
            pixels[(long)top * _width + right - 1] & ColorMask,
            pixels[(long)(bottom - 1) * _width + left] & ColorMask,
            pixels[(long)(bottom - 1) * _width + right - 1] & ColorMask,
        ];
        uint color = first;
        int best = 0;
        foreach (uint corner in corners)
        {
            if (PageScale(corner) <= 0f)
                continue;
            int count = 0;
            for (int y = top; y < bottom; y++)
                count += BitOperations.PopCount(FindMatches(pixels, left, right, y, corner));
            if (count <= best)
                continue;
            best = count;
            color = corner;
        }
        return new Tile(color, best / (float)((right - left) * (bottom - top)), Range(pixels, left, top, right, bottom, color));
    }

    private unsafe int Range(uint* pixels, int left, int top, int right, int bottom, uint color)
    {
        int range = 0;
        for (int y = top; y < bottom && range <= SoftRange; y++)
        {
            uint* line = pixels + (long)y * _width;
            int x = left;
            for (; x + Vector256<uint>.Count <= right; x += Vector256<uint>.Count)
            {
                Vector256<uint> distance = Distances(line + x, color);
                if (Vector256.GreaterThanAny(distance, Vector256.Create((uint)SoftRange)))
                    return SoftRange + 1;
                Vector128<uint> half = Vector128.Max(distance.GetLower(), distance.GetUpper());
                range = Math.Max(range, (int)Math.Max(Math.Max(half[0], half[1]), Math.Max(half[2], half[3])));
            }
            for (; x < right; x++)
                range = Math.Max(range, Distance(line[x] & ColorMask, color));
        }
        return range;
    }

    private static unsafe Vector256<uint> Distances(uint* line, uint color)
    {
        Vector256<byte> value = Vector256.Load((byte*)line);
        Vector256<byte> origin = Vector256.Create(color).AsByte();
        Vector256<uint> difference = (Vector256.Max(value, origin) - Vector256.Min(value, origin)).AsUInt32();
        Vector256<uint> low = Vector256.Create(255u);
        return Vector256.Max(difference & low, Vector256.Max(difference >>> 8 & low, difference >>> 16 & low));
    }

    private bool FindPages()
    {
        _votes.Clear();
        foreach (Tile tile in _tiles)
            if (tile.Share >= 1f && (_votes.ContainsKey(tile.Color) || PageScale(tile.Color) > 0f))
                _votes[tile.Color] = _votes.GetValueOrDefault(tile.Color) + 1;
        Page most = default;
        Page bright = default;
        foreach ((uint color, int count) in _votes)
        {
            Page page = new(color, PageScale(color), count / (float)_tiles.Length);
            if (page.Weight > most.Weight)
                most = page;
            if (page.Scale > 0.95f && page.Weight > bright.Weight)
                bright = page;
        }
        float presence = Smooth(0.10f, 0.18f, most.Weight);
        _pages[0] = most with { Weight = presence };
        _pages[1] = bright with { Weight = presence * Smooth(0.02f, 0.05f, bright.Weight) };
        return presence > 0f;
    }

    private void FindFade(int row)
    {
        float range = SoftRange * _pages[0].Scale;
        int fading = 0;
        int first = _columns;
        int last = 0;
        for (int column = 0; column < _columns; column++)
        {
            Tile tile = _tiles[row * _columns + column];
            if (tile.Share > 0.5f || tile.Range > range || Distance(tile.Color, _pages[0].Color) > range)
                continue;
            fading++;
            first = Math.Min(first, column);
            last = column;
        }
        _fades[row] = new Fade(Smooth(0.2f, 0.4f, fading / (float)_columns), first, last);
    }

    private void KeepTallFades()
    {
        float[] weights = Array.ConvertAll(_fades, fade => fade.Weight);
        for (int row = 0; row < _rows; row++)
        {
            float height = 0f;
            for (int near = Math.Max(0, row - FadeReach); near <= Math.Min(_rows - 1, row + FadeReach); near++)
                height += weights[near];
            _fades[row] = _fades[row] with { Weight = weights[row] * Smooth(2.5f, 4.5f, height) };
        }
    }

    private void SpreadTrust(int row)
    {
        for (int column = 0; column < _columns; column++)
        {
            int index = row * _columns + column;
            (int page, float own) = Owner(index);
            float trust = own;
            for (int y = Math.Max(0, row - 1); y <= Math.Min(_rows - 1, row + 1); y++)
            for (int x = Math.Max(0, column - 1); x <= Math.Min(_columns - 1, column + 1); x++)
            {
                (int nearPage, float weight) = Owner(y * _columns + x);
                if (weight <= trust)
                    continue;
                trust = weight;
                page = own > 0f ? page : nearPage;
            }
            _patches[index] = new Patch(page, own, trust);
            _shade[index] = Shade(row, column);
        }
    }

    private float Shade(int row, int column)
    {
        float shade = 0f;
        for (int step = 0; step < FadeTiles && step <= row; step++)
        {
            Fade fade = _fades[row - step];
            if (fade.Weight > 0f && column >= fade.First && column <= fade.Last)
                shade = MathF.Max(shade, fade.Weight * (1f - step / (float)FadeTiles));
        }
        return shade;
    }

    private (int Page, float Weight) Owner(int index)
    {
        Tile tile = _tiles[index];
        int page = tile.Color == _pages[0].Color ? 0 : 1;
        return (page, tile.Color == _pages[page].Color ? _pages[page].Weight * Smooth(0.1f, 0.3f, tile.Share) : 0f);
    }

    private unsafe void CoverTiles(uint* pixels, int row)
    {
        int top = row * _tile;
        int bottom = Math.Min(_height, top + _tile);
        Span<ulong> near = stackalloc ulong[bottom - top + 2 * EdgeRadius];
        for (int column = 0; column < _columns; column++)
        {
            int index = row * _columns + column;
            Patch patch = _patches[index];
            if (patch.Trust <= 0f)
            {
                _areas[index] = Area.Outside;
                continue;
            }
            bool shaded = IsShaded(row, column);
            if (!shaded && _tiles[index].Share >= 1f && patch.Own >= 1f && _pages[patch.Page].Scale >= 1f)
            {
                _areas[index] = Area.Plain;
                continue;
            }
            int left = column * _tile;
            int right = Math.Min(_width, left + _tile);
            bool any = false;
            for (int line = 0; line < near.Length; line++)
            {
                near[line] = FindMatches(pixels, left - EdgeRadius, right + EdgeRadius, top - EdgeRadius + line, _pages[patch.Page].Color);
                any |= near[line] != 0;
            }
            _areas[index] = any ? Area.Mixed : Area.Outside;
            if (!any)
                continue;
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
                _covers[y * _width + x] = CoverPixel(pixels, x, y, patch, shaded, CountNear(near, x - left, y - top));
        }
    }

    private unsafe uint CoverPixel(uint* pixels, int x, int y, Patch patch, bool shaded, int support)
    {
        uint pixel = pixels[(long)y * _width + x] & ColorMask;
        int index = patch.Page;
        Vector128<float> cover = Vector128.Create(1f);
        if (pixel != _pages[index].Color || patch.Own <= 0f)
        {
            Page other = _pages[1 - index];
            if (other.Weight > 0f && pixel == other.Color && IsOwnedNearby(x / _tile, y / _tile, 1 - index))
            {
                index = 1 - index;
                support = CountMatches(pixels, x, y, EdgeRadius, pixel);
            }
            cover = Uncover(pixels, pixel, x, y, _pages[index].Color, support);
        }
        cover *= (shaded ? 1f - ShadeAt(x, y) : 1f) * _pages[index].Weight;
        return Pack(cover * 255f + Vector128.Create(0.5f)) | (uint)index << 24;
    }

    private unsafe void ComposeTiles(uint* pixels, uint* background, uint* overlay, int row)
    {
        int bottom = Math.Min(_height, (row + 1) * _tile);
        for (int column = 0; column < _columns; column++)
        {
            int left = column * _tile;
            int right = Math.Min(_width, left + _tile);
            Area area = _areas[row * _columns + column];
            for (int y = row * _tile; y < bottom; y++)
            {
                long line = (long)y * _width;
                Span<uint> target = new(overlay + line + left, right - left);
                if (area == Area.Outside)
                    CopyOutside(new ReadOnlySpan<uint>(pixels + line + left, right - left), target);
                else if (area == Area.Plain)
                    new ReadOnlySpan<uint>(background + line + left, right - left).CopyTo(target);
                else
                    for (int x = left; x < right; x++)
                        overlay[line + x] = ComposePixel(pixels[line + x] & ColorMask, background[line + x], _covers[line + x]);
            }
        }
    }

    private void CopyOutside(ReadOnlySpan<uint> pixels, Span<uint> target)
    {
        if (!opaque)
        {
            target.Clear();
            return;
        }
        for (int x = 0; x < target.Length; x++)
            target[x] = Opaque | pixels[x];
    }

    private uint ComposePixel(uint pixel, uint background, uint covers)
    {
        uint coverage = covers & ColorMask;
        if (coverage == 0)
            return opaque ? Opaque | pixel : 0;
        Page page = _pages[covers >> 24];
        if (coverage == ColorMask && pixel == page.Color && page.Scale >= 1f)
            return background;
        Vector128<float> cover = Unpack(coverage) * (1f / 255f);
        float alpha = opaque ? 1f : MathF.Max(cover[0], MathF.Max(cover[1], cover[2]));
        Vector128<float> color = Unpack(pixel) * alpha + cover * (Unpack(background) * page.Scale - Unpack(page.Color));
        color = Vector128.Min(Vector128.Max(color, Vector128<float>.Zero), Vector128.Create(alpha * 255f)) + Vector128.Create(0.5f);
        return Pack(color) | (uint)(alpha * 255f + 0.5f) << 24;
    }

    private bool IsShaded(int row, int column)
    {
        for (int y = Math.Max(0, row - 1); y <= Math.Min(_rows - 1, row + 1); y++)
        for (int x = Math.Max(0, column - 1); x <= Math.Min(_columns - 1, column + 1); x++)
            if (_shade[y * _columns + x] > 0f)
                return true;
        return false;
    }

    private bool IsOwnedNearby(int column, int row, int page)
    {
        for (int y = Math.Max(0, row - 1); y <= Math.Min(_rows - 1, row + 1); y++)
        for (int x = Math.Max(0, column - 1); x <= Math.Min(_columns - 1, column + 1); x++)
            if (_patches[y * _columns + x] is { Own: > 0f } patch && patch.Page == page)
                return true;
        return false;
    }

    private unsafe Vector128<float> Uncover(uint* pixels, uint pixel, int x, int y, uint page, int support)
    {
        if (pixel == page && support >= LooseSupport)
            return Vector128.Create(1f);
        if (support == 0)
            return Vector128<float>.Zero;
        uint far = FindFarthest(pixels, x, y, page, out int farthest);
        Vector128<float> toFar = Unpack(far) - Unpack(page);
        Vector128<float> toPixel = Unpack(pixel) - Unpack(page);
        float brightest = MathF.Max(toFar[0], MathF.Max(toFar[1], toFar[2]));
        float darkest = MathF.Min(toFar[0], MathF.Min(toFar[1], toFar[2]));
        bool neutral = darkest > 0f && brightest - darkest < brightest * 0.2f;
        bool text = neutral && farthest > TextContrast;
        if (pixel == page)
            return text ? Vector128.Create(1f) : Vector128<float>.Zero;
        if (!text && CountMatches(pixels, x, y, 1, pixel) > SolidSupport)
            return Vector128<float>.Zero;
        if (neutral)
            return Vector128.Min(Vector128.Max(Vector128.Create(1f) - toPixel / toFar, Vector128<float>.Zero), Vector128.Create(1f));
        float amount = Math.Clamp(Dot(toPixel, toFar) / Dot(toFar, toFar), 0f, 1f);
        Vector128<float> error = Vector128.Abs(toPixel - toFar * amount);
        return Vector128.Create((1f - amount) * (1f - Smooth(4f, 16f, MathF.Max(error[0], MathF.Max(error[1], error[2])))));
    }

    private unsafe uint FindFarthest(uint* pixels, int x, int y, uint page, out int farthest)
    {
        int left = Math.Clamp(x - EdgeRadius, 0, Math.Max(0, _width - Vector256<int>.Count));
        int width = Math.Min(x + EdgeRadius, _width - 1) - left + 1;
        farthest = 0;
        uint far = page;
        for (int row = Math.Max(0, y - EdgeRadius); row <= Math.Min(_height - 1, y + EdgeRadius); row++)
        {
            uint* line = pixels + (long)row * _width + left;
            Vector256<uint> distance = Distances(line, page);
            if (!Vector256.GreaterThanAny(distance, Vector256.Create((uint)farthest)))
                continue;
            for (int column = Math.Max(0, x - EdgeRadius - left); column < width; column++)
            {
                if (distance[column] <= farthest)
                    continue;
                farthest = (int)distance[column];
                far = line[column] & ColorMask;
            }
        }
        return far;
    }

    private static int CountNear(ReadOnlySpan<ulong> near, int column, int row)
    {
        const ulong Window = (1 << 2 * EdgeRadius + 1) - 1;
        int count = 0;
        for (int line = row; line <= row + 2 * EdgeRadius; line++)
            count += BitOperations.PopCount(near[line] >> column & Window);
        return count;
    }

    private unsafe int CountMatches(uint* pixels, int x, int y, int radius, uint color)
    {
        int count = 0;
        for (int row = y - radius; row <= y + radius; row++)
            count += BitOperations.PopCount(FindMatches(pixels, x - radius, x + radius + 1, row, color));
        return count;
    }

    private unsafe ulong FindMatches(uint* pixels, int left, int right, int row, uint color)
    {
        if (row < 0 || row >= _height)
            return 0;
        uint* line = pixels + (long)row * _width;
        int end = Math.Min(right, _width);
        int x = Math.Max(left, 0);
        ulong found = 0;
        for (; x + Vector256<uint>.Count <= end; x += Vector256<uint>.Count)
        {
            Vector256<uint> same = Vector256.Equals(Vector256.Load(line + x) & Vector256.Create(ColorMask), Vector256.Create(color));
            found |= (ulong)same.ExtractMostSignificantBits() << x - left;
        }
        for (; x < end; x++)
            if ((line[x] & ColorMask) == color)
                found |= 1ul << x - left;
        return found;
    }

    private float ShadeAt(int x, int y)
    {
        float column = Math.Clamp((x + 0.5f) / _tile - 0.5f, 0f, _columns - 1);
        float row = Math.Clamp((y + 0.5f) / _tile - 0.5f, 0f, _rows - 1);
        int left = (int)column;
        int top = (int)row * _columns;
        int right = Math.Min(left + 1, _columns - 1);
        int bottom = Math.Min(top + _columns, (_rows - 1) * _columns);
        return float.Lerp(
            float.Lerp(_shade[top + left], _shade[top + right], column - left),
            float.Lerp(_shade[bottom + left], _shade[bottom + right], column - left),
            row - (int)row
        );
    }

    private static float PageScale(uint color)
    {
        if ((color & 255) <= Math.Max(color >> 8 & 255, color >> 16))
            return 0f;
        Vector128<float> value = Unpack(color);
        foreach (uint known in KnownPages)
        {
            Vector128<float> key = Unpack(known);
            float scale = Dot(value, key) / Dot(key, key);
            if (scale is < 0.28f or > 1.2f)
                continue;
            Vector128<float> error = Vector128.Abs(value - key * scale);
            if (error[0] <= 0.6f && error[1] <= 0.6f && error[2] <= 0.6f)
                return MathF.Min(scale, 1f);
        }
        return 0f;
    }

    private static Vector128<float> Unpack(uint color) =>
        Vector128.ConvertToSingle(Vector128.Create((int)(color & 255), (int)(color >> 8 & 255), (int)(color >> 16 & 255), 0));

    private static uint Pack(Vector128<float> color) => (uint)color[0] | (uint)color[1] << 8 | (uint)color[2] << 16;

    private static float Dot(Vector128<float> left, Vector128<float> right) => Vector128.Dot(left, right);

    private static int Distance(uint left, uint right) =>
        Math.Max(
            Math.Abs((int)(left & 255) - (int)(right & 255)),
            Math.Max(Math.Abs((int)(left >> 8 & 255) - (int)(right >> 8 & 255)), Math.Abs((int)(left >> 16 & 255) - (int)(right >> 16 & 255)))
        );

    private static float Smooth(float from, float to, float value)
    {
        float amount = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return amount * amount * (3f - 2f * amount);
    }
}
