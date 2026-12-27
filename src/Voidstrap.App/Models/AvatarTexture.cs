using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.Models;

public sealed class AvatarTexture
{
    private const int MaxSide = 1024;

    private const int TransparentAlpha = 250;

    private const float OpaqueScan = 96f;

    private const int OpaqueMargin = 2;

    private const long MaxPixels = 16L * 1024 * 1024;

    private readonly Level[] _levels;

    private AvatarTexture(Level[] levels, bool transparent)
    {
        _levels = levels;
        Transparent = transparent;
    }

    public bool Transparent { get; }

    public int Width => _levels[0].Width;

    public int Height => _levels[0].Height;

    public static AvatarTexture Create(byte[] bgra, int width, int height)
    {
        uint[] pixels = new uint[width * height];
        Buffer.BlockCopy(bgra, 0, pixels, 0, pixels.Length * 4);
        Level level = new(pixels, width, height);
        while (level.Width > MaxSide || level.Height > MaxSide)
            level = Halve(level);
        bool transparent = Array.Exists(level.Pixels, pixel => pixel >> 24 < TransparentAlpha);
        List<Level> levels = [level];
        while (level.Width > 1 || level.Height > 1)
        {
            level = Halve(level);
            levels.Add(level);
        }
        return new AvatarTexture(levels.ToArray(), transparent);
    }

    public static (byte[] Pixels, int Width, int Height)? Decode(byte[]? bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return null;
        if (!Utility.Platform.IsWindows)
        {
            if (Utility.NativeImaging.TryDecodeBgra(bytes, 0, MaxPixels * 4, out int width, out int height, out byte[] pixels))
                return (pixels, width, height);
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
                return dispatcher.Invoke(() => Decode(bytes));
        }
        try
        {
            return SafeImaging.FromBytes(bytes) is BitmapSource source ? Read(source) : null;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static (byte[] Pixels, int Width, int Height)? Read(BitmapSource source)
    {
        if (source.Format != PixelFormats.Bgra32)
        {
            FormatConvertedBitmap converted = new(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            source = converted;
        }
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
            return null;
        byte[] pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        return (pixels, width, height);
    }

    private static Level Halve(Level source)
    {
        int width = Math.Max(1, source.Width / 2);
        int height = Math.Max(1, source.Height / 2);
        uint[] pixels = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            int top = Math.Min(y * 2, source.Height - 1) * source.Width;
            int bottom = Math.Min(y * 2 + 1, source.Height - 1) * source.Width;
            for (int x = 0; x < width; x++)
            {
                int left = Math.Min(x * 2, source.Width - 1);
                int right = Math.Min(x * 2 + 1, source.Width - 1);
                pixels[y * width + x] = Average(source.Pixels[top + left], source.Pixels[top + right], source.Pixels[bottom + left], source.Pixels[bottom + right]);
            }
        }
        return new Level(pixels, width, height);
    }

    private static uint Average(uint a, uint b, uint c, uint d)
    {
        uint wa = a >> 24;
        uint wb = b >> 24;
        uint wc = c >> 24;
        uint wd = d >> 24;
        uint total = wa + wb + wc + wd;
        uint alpha = (total + 2) / 4;
        if (total == 0)
            wa = wb = wc = wd = 1;
        uint weight = wa + wb + wc + wd;
        uint Channel(int shift) => (((a >> shift) & 255) * wa + ((b >> shift) & 255) * wb + ((c >> shift) & 255) * wc + ((d >> shift) & 255) * wd + weight / 2) / weight;
        return alpha << 24 | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public Vector4 Sample(float u, float v, float lod)
    {
        lod = float.IsFinite(lod) ? Math.Clamp(lod, 0f, _levels.Length - 1) : 0f;
        u = float.IsFinite(u) ? u - MathF.Floor(u) : 0f;
        v = float.IsFinite(v) ? v - MathF.Floor(v) : 0f;
        int level = (int)lod;
        float blend = lod - level;
        Vector128<float> color = Bilinear(_levels[level], u, v);
        if (blend > 0.02f)
            color += (Bilinear(_levels[level + 1], u, v) - color) * blend;
        return color.AsVector4();
    }

    public bool IsOpaque(Vector2 a, Vector2 b, Vector2 c)
    {
        Level level = _levels[0];
        Vector2 size = new(level.Width, level.Height);
        Vector2 low = Vector2.Min(a, Vector2.Min(b, c));
        Vector2 whole = new(MathF.Floor(low.X), MathF.Floor(low.Y));
        low = (low - whole) * size;
        Vector2 high = (Vector2.Max(a, Vector2.Max(b, c)) - whole) * size;
        if (!(high.X - low.X < OpaqueScan && high.Y - low.Y < OpaqueScan))
            return false;
        for (int y = (int)low.Y - OpaqueMargin; y <= (int)high.Y + OpaqueMargin; y++)
        for (int x = (int)low.X - OpaqueMargin; x <= (int)high.X + OpaqueMargin; x++)
            if ((uint)x < (uint)level.Width && (uint)y < (uint)level.Height && level.Pixels[y * level.Width + x] >> 24 < TransparentAlpha)
                return false;
        return high.X <= level.Width && high.Y <= level.Height;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Covers(float u, float v)
    {
        Level level = _levels[Math.Min(1, _levels.Length - 1)];
        int x = Math.Clamp((int)((u - MathF.Floor(u)) * level.Width), 0, level.Width - 1);
        int y = Math.Clamp((int)((v - MathF.Floor(v)) * level.Height), 0, level.Height - 1);
        return level.Pixels[y * level.Width + x] >> 24 > 110;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Bilinear(Level level, float u, float v)
    {
        float fx = u * level.Width - 0.5f;
        float fy = v * level.Height - 0.5f;
        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        float tx = fx - x0;
        float ty = fy - y0;
        int x1 = Math.Min(x0 + 1, level.Width - 1);
        int y1 = Math.Min(y0 + 1, level.Height - 1) * level.Width;
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0) * level.Width;
        uint[] pixels = level.Pixels;
        Vector128<float> top = Unpack(pixels[y0 + x0]);
        top += (Unpack(pixels[y0 + x1]) - top) * tx;
        Vector128<float> bottom = Unpack(pixels[y1 + x0]);
        bottom += (Unpack(pixels[y1 + x1]) - bottom) * tx;
        return top + (bottom - top) * ty;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Unpack(uint pixel) =>
        Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(pixel).AsByte())).AsInt32());

    private sealed record Level(uint[] Pixels, int Width, int Height);
}
