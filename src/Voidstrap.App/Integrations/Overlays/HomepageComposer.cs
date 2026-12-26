using System.Runtime.Intrinsics;

namespace Voidstrap.Integrations.Overlays;

internal sealed class HomepageComposer(bool opaque = false) : IDisposable
{
    private const uint Opaque = 0xFF000000;
    private const long MissingMediaRetryMs = 1000;

    private readonly HomepageMatte _matte = new(opaque);
    private HomepageBackgroundSettings _settings;
    private HomepageBackgroundMedia? _media;
    private string _mediaPath = "";
    private long _mediaRetryAt;
    private long _mediaVersion;
    private int[] _mediaColumns = [];
    private byte[] _background = [];
    private int _width;
    private int _height;

    public byte[] Frame { get; set; } = [];

    public bool IsVisible { get; private set; }

    public bool IsAnimated => _media?.IsAnimated == true;

    public bool Render(byte[] source, int width, int height, bool sourceChanged)
    {
        HomepageBackgroundSettings settings = HomepageBackgroundSettings.Read();
        bool resized = width != _width || height != _height;
        bool redraw = resized || settings != _settings;
        _settings = settings;
        if (resized)
            Resize(width, height);
        if (resized || sourceChanged)
            IsVisible = _matte.Analyze(source, width, height);
        redraw |= SelectMedia(settings.MediaPath, resized);
        if (!IsVisible)
        {
            if (redraw)
                _settings = default;
            return resized || sourceChanged;
        }
        if (redraw || sourceChanged)
            _mediaVersion = 0;
        bool played = _media?.TryReadFrame(_mediaVersion, DrawMedia) == true;
        if (redraw && !played)
            DrawColors(settings);
        if (!redraw && !played && !sourceChanged)
            return false;
        if (Frame.Length != _background.Length)
            Frame = new byte[_background.Length];
        _matte.Compose(source, _background, Frame);
        return true;
    }

    private void Resize(int width, int height)
    {
        _width = width;
        _height = height;
        _background = new byte[checked(width * height * 4)];
        _mediaColumns = new int[width];
    }

    private bool SelectMedia(string path, bool resized)
    {
        long now = Environment.TickCount64;
        bool current = path == _mediaPath && !(resized && _media is { IsReduced: true });
        if (current && (path.Length == 0 || _media != null || now < _mediaRetryAt))
            return false;
        _mediaRetryAt = now + MissingMediaRetryMs;
        ReleaseMedia();
        _mediaPath = path;
        if (File.Exists(path))
            _media = new HomepageBackgroundMedia(path, _width, _height);
        return !current;
    }

    private unsafe void DrawColors(HomepageBackgroundSettings settings)
    {
        fixed (byte* start = _background)
        {
            uint* target = (uint*)start;
            if (settings.Mode != "Gradient")
            {
                new Span<uint>(target, _width * _height).Fill(Opaque | settings.First);
                return;
            }
            Vector128<float> first = ToVector(settings.First);
            Vector128<float> range = ToVector(settings.Second) - first;
            float x = (float)Math.Cos(settings.Angle * Math.PI / 180);
            float y = (float)Math.Sin(settings.Angle * Math.PI / 180);
            float length = MathF.Max(MathF.Abs(x) + MathF.Abs(y), 0.0001f);
            float stepX = x / length / _width;
            float stepY = y / length / _height;
            Parallel.For(
                0,
                _height,
                HomepageMatte.Workers,
                row =>
                {
                    uint* line = target + (long)row * _width;
                    float amount = (row + 0.5f - _height * 0.5f) * stepY + (0.5f - _width * 0.5f) * stepX + 0.5f;
                    for (int column = 0; column < _width; column++)
                    {
                        float grain = Fraction(52.9829189f * Fraction(column * 0.06711056f + row * 0.00583715f));
                        Vector128<float> color = first + range * Math.Clamp(amount + column * stepX, 0f, 1f) + Vector128.Create(grain);
                        Vector128<int> value = Vector128.ConvertToInt32(Vector128.Min(color, Vector128.Create(255f)) - Vector128.Create(0.5f));
                        line[column] = Opaque | (uint)Math.Max(0, value[2]) << 16 | (uint)Math.Max(0, value[1]) << 8 | (uint)Math.Max(0, value[0]);
                    }
                }
            );
        }
    }

    private unsafe void DrawMedia(byte[] pixels, int mediaWidth, int mediaHeight, long version)
    {
        _mediaVersion = version;
        float scale = Math.Min((float)mediaWidth / _width, (float)mediaHeight / _height);
        float left = (mediaWidth - _width * scale) * 0.5f;
        float top = (mediaHeight - _height * scale) * 0.5f;
        for (int column = 0; column < _width; column++)
            _mediaColumns[column] = ToFixed(left + (column + 0.5f) * scale - 0.5f, mediaWidth);
        uint under = Opaque | _settings.First;
        int tile = _matte.TileSize;
        fixed (byte* sourceStart = pixels)
        fixed (byte* targetStart = _background)
        {
            uint* source = (uint*)sourceStart;
            uint* target = (uint*)targetStart;
            Parallel.For(
                0,
                _height,
                HomepageMatte.Workers,
                row =>
                {
                    int position = ToFixed(top + (row + 0.5f) * scale - 0.5f, mediaHeight);
                    uint* upper = source + (long)(position >> 8) * mediaWidth;
                    uint* lower = source + (long)Math.Min((position >> 8) + 1, mediaHeight - 1) * mediaWidth;
                    uint* line = target + (long)row * _width;
                    uint* blended = stackalloc uint[mediaWidth + 1];
                    BlendRows(upper, lower, blended, mediaWidth, position & 255);
                    blended[mediaWidth] = blended[mediaWidth - 1];
                    for (int start = 0; start < _width; start += tile)
                    {
                        if (!_matte.NeedsBackground(start / tile, row))
                            continue;
                        for (int column = start; column < Math.Min(start + tile, _width); column++)
                        {
                            int across = _mediaColumns[column];
                            uint color = Mix(blended[across >> 8], blended[(across >> 8) + 1], (uint)across & 255);
                            uint alpha = color >> 24;
                            line[column] = alpha == 255 ? color : Opaque | Mix(under, color, alpha + (alpha >> 7));
                        }
                    }
                }
            );
        }
    }

    private static unsafe void BlendRows(uint* upper, uint* lower, uint* target, int width, int amount)
    {
        Vector256<ushort> second = Vector256.Create((ushort)amount);
        Vector256<ushort> first = Vector256.Create((ushort)(256 - amount));
        Vector256<ushort> half = Vector256.Create((ushort)128);
        int x = 0;
        for (; x + Vector256<uint>.Count <= width; x += Vector256<uint>.Count)
        {
            (Vector256<ushort> upperLow, Vector256<ushort> upperHigh) = Vector256.Widen(Vector256.Load((byte*)(upper + x)));
            (Vector256<ushort> lowerLow, Vector256<ushort> lowerHigh) = Vector256.Widen(Vector256.Load((byte*)(lower + x)));
            Vector256
                .Narrow((upperLow * first + lowerLow * second + half) >>> 8, (upperHigh * first + lowerHigh * second + half) >>> 8)
                .Store((byte*)(target + x));
        }
        for (; x < width; x++)
            target[x] = Mix(upper[x], lower[x], (uint)amount);
    }

    private static int ToFixed(float position, int length) => (int)(Math.Clamp(position, 0f, length - 1) * 256f);

    private static uint Mix(uint first, uint second, uint amount)
    {
        const uint Pair = 0x00FF00FF;
        uint inverse = 256 - amount;
        uint low = (first & Pair) * inverse + (second & Pair) * amount + 0x00800080;
        uint high = (first >> 8 & Pair) * inverse + (second >> 8 & Pair) * amount + 0x00800080;
        return low >> 8 & Pair | high & ~Pair;
    }

    private static float Fraction(float value) => value - MathF.Floor(value);

    private static Vector128<float> ToVector(uint color) => Vector128.Create(color & 255, color >> 8 & 255, color >> 16 & 255, 255f);

    private void ReleaseMedia()
    {
        _media?.Dispose();
        _media = null;
        _mediaVersion = 0;
    }

    public void Release()
    {
        ReleaseMedia();
        _settings = default;
        _mediaPath = "";
        _mediaRetryAt = 0;
        _background = [];
        _mediaColumns = [];
        Frame = [];
        _width = 0;
        _height = 0;
        IsVisible = false;
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }
}
