using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.VoidRender;

internal sealed class VoidRenderScene : IDisposable
{
    private const int MaxDimension = 4096;

    private readonly object _sceneLock = new();
    private readonly SemaphoreSlim _frameRequest = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private nint _scene;
    private nint _buffer;
    private int _bufferBytes;
    private int _requestedWidth;
    private int _requestedHeight;
    private int _pending;
    private int _frameReady;
    private long _lastStepTimestamp;
    private bool _failureLogged;
    private bool _disposed;
    private Task? _loop;

    private VoidRenderScene(nint scene)
    {
        _scene = scene;
    }

    public int FrameWidth { get; private set; }

    public int FrameHeight { get; private set; }

    public int FrameStride => FrameWidth * 4;

    public double LastRenderMilliseconds { get; private set; }

    public bool Failed { get; private set; }

    public static VoidRenderScene? TryOpen(string placePath)
    {
        const string LOG_IDENT = "VoidRenderScene::TryOpen";
        try
        {
            nint scene = VoidRenderNative.Open(placePath);
            if (scene == 0)
            {
                App.Logger.WriteLine(LOG_IDENT, "The scene could not be opened: " + VoidRenderNative.LastError());
                return null;
            }
            App.Logger.WriteLine(LOG_IDENT, "Opened the scene");
            return new VoidRenderScene(scene);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The renderer library is not available: " + ex.Message);
            return null;
        }
    }

    public void Start()
    {
        if (_loop != null || _disposed)
            return;
        _lastStepTimestamp = Stopwatch.GetTimestamp();
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void RequestFrame(int width, int height)
    {
        if (_disposed || Failed)
            return;
        _requestedWidth = Math.Clamp(width, 1, MaxDimension);
        _requestedHeight = Math.Clamp(height, 1, MaxDimension);
        if (Interlocked.Exchange(ref _pending, 1) == 0)
            _frameRequest.Release();
    }

    public bool TryTakeFrame(out nint buffer, out int width, out int height)
    {
        buffer = _buffer;
        width = FrameWidth;
        height = FrameHeight;
        return Interlocked.Exchange(ref _frameReady, 0) == 1 && buffer != 0;
    }

    public bool IsBusy => Volatile.Read(ref _pending) == 1;

    public int Pointer(int kind, float x, float y, int width, int height)
    {
        const string LOG_IDENT = "VoidRenderScene::Pointer";
        lock (_sceneLock)
        {
            if (_scene == 0)
                return 0;
            try
            {
                return VoidRenderNative.Pointer(_scene, kind, x, y, Math.Max(1, width), Math.Max(1, height));
            }
            catch (EntryPointNotFoundException ex)
            {
                App.Logger.WriteLine(LOG_IDENT, ex.Message);
                return 0;
            }
        }
    }

    public bool LoadAvatar(string objPath, string pngPath)
    {
        const string LOG_IDENT = "VoidRenderScene::LoadAvatar";
        lock (_sceneLock)
        {
            if (_scene == 0)
                return false;
            int result = VoidRenderNative.LoadAvatarObj(_scene, objPath, pngPath);
            if (result == 0)
            {
                App.Logger.WriteLine(LOG_IDENT, "The avatar could not be loaded: " + VoidRenderNative.LastError());
                return false;
            }
            App.Logger.WriteLine(LOG_IDENT, "Loaded the avatar into the scene");
            return true;
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        const string LOG_IDENT = "VoidRenderScene::RunLoopAsync";
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _frameRequest.WaitAsync(token).ConfigureAwait(false);
                int width = _requestedWidth;
                int height = _requestedHeight;
                EnsureBuffer(width, height);
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - _lastStepTimestamp) / (double)Stopwatch.Frequency, 0.0, 0.1);
                _lastStepTimestamp = now;
                int result;
                lock (_sceneLock)
                {
                    if (_scene == 0)
                        return;
                    VoidRenderNative.Step(_scene, dt);
                    result = VoidRenderNative.Render(_scene, _buffer, width, height, width * 4);
                }
                LastRenderMilliseconds = Stopwatch.GetElapsedTime(now).TotalMilliseconds;
                if (result == 0)
                {
                    if (!_failureLogged)
                    {
                        _failureLogged = true;
                        App.Logger.WriteLine(LOG_IDENT, "Rendering failed: " + VoidRenderNative.LastError());
                    }
                    Failed = true;
                    Volatile.Write(ref _pending, 0);
                    return;
                }
                FrameWidth = width;
                FrameHeight = height;
                Volatile.Write(ref _frameReady, 1);
                Volatile.Write(ref _pending, 0);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Failed = true;
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void EnsureBuffer(int width, int height)
    {
        int bytes = width * height * 4;
        if (_buffer != 0 && _bufferBytes >= bytes)
            return;
        nint previous = _buffer;
        _buffer = Marshal.AllocHGlobal(bytes);
        _bufferBytes = bytes;
        FrameWidth = 0;
        FrameHeight = 0;
        if (previous != 0)
            Marshal.FreeHGlobal(previous);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException) { }
        lock (_sceneLock)
        {
            if (_scene != 0)
            {
                VoidRenderNative.Close(_scene);
                _scene = 0;
            }
        }
        if (_buffer != 0)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = 0;
        }
        _cts.Dispose();
        _frameRequest.Dispose();
        GC.SuppressFinalize(this);
    }
}
