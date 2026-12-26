using Voidstrap.Platform.Linux;

namespace Voidstrap.Integrations.Overlays;

internal sealed class LinuxHomepageCapture : IDisposable
{
    private byte[] _pending = [];
    private byte[] _layer = [];
    private uint _layerSequence;
    private nint _window;
    private nint _damage;
    private int _damageEvent;
    private bool _layerRequested;
    private bool _hasFrame;

    public byte[] Pixels { get; private set; } = [];

    public int Width { get; private set; }

    public int Height { get; private set; }

    public bool Failed { get; private set; }

    public bool Update(nint window, int width, int height)
    {
        if (window != _window || (window == 0) != _layerRequested)
            Attach(window);
        if (width != Width || height != Height)
        {
            Width = width;
            Height = height;
            Pixels = new byte[checked(width * height * 4)];
            _pending = new byte[Pixels.Length];
            _hasFrame = false;
        }
        if (!IsDue())
            return false;
        Failed = !(window == 0 ? ReadLayer() : ReadWindow());
        if (Failed)
        {
            _hasFrame = false;
            return false;
        }
        if (_hasFrame && _pending.AsSpan().SequenceEqual(Pixels))
            return false;
        (Pixels, _pending) = (_pending, Pixels);
        _hasFrame = true;
        return true;
    }

    private void Attach(nint window)
    {
        Release();
        _window = window;
        if (window == 0)
        {
            LinuxGameOverlay.RequestFrames(true);
            _layerRequested = true;
        }
        else if (!LinuxWindowInterop.TryCreateWindowDamage(window, out _damage, out _damageEvent))
        {
            _damage = 0;
        }
    }

    private bool IsDue()
    {
        if (_window == 0)
            return !_hasFrame || LinuxGameOverlay.FrameSequence != _layerSequence;
        if (_damage == 0)
            return true;
        if (!LinuxWindowInterop.TryConsumeWindowDamage(_damage, _damageEvent))
            return !_hasFrame;
        LinuxWindowInterop.RefreshWindowCapturePixmap(_window);
        return true;
    }

    private bool ReadWindow() =>
        LinuxWindowInterop.TryCaptureWindowBgrx32(_window, _pending, out int width, out int height) && width == Width && height == Height;

    private bool ReadLayer()
    {
        if (!_hasFrame)
            _layerSequence = 0;
        if (!LinuxGameOverlay.TryReadFrame(ref _layer, ref _layerSequence, out int frameWidth, out int frameHeight, out bool rgba))
            return false;
        int red = rgba ? 0 : 2;
        for (int y = 0; y < Height; y++)
        {
            int sourceRow = (int)((long)y * frameHeight / Height) * frameWidth;
            int target = y * Width * 4;
            for (int x = 0; x < Width; x++, target += 4)
            {
                int source = (sourceRow + (int)((long)x * frameWidth / Width)) * 4;
                _pending[target] = _layer[source + 2 - red];
                _pending[target + 1] = _layer[source + 1];
                _pending[target + 2] = _layer[source + red];
            }
        }
        return true;
    }

    public void Release()
    {
        if (_window != 0)
        {
            LinuxWindowInterop.ReleaseWindowCapture(_window);
            LinuxWindowInterop.DestroyWindowDamage(_damage, _damageEvent);
        }
        if (_layerRequested)
            LinuxGameOverlay.RequestFrames(false);
        _window = 0;
        _damage = 0;
        _layerRequested = false;
        _hasFrame = false;
        Failed = false;
        Pixels = [];
        _pending = [];
        _layer = [];
        Width = 0;
        Height = 0;
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }
}
