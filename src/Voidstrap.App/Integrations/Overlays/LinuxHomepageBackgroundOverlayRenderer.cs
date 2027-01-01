using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Platform.Linux;
#if CROSSPLAT
using System.Windows.Media.ProGPU;
#endif

namespace Voidstrap.Integrations.Overlays;

internal sealed class LinuxHomepageBackgroundOverlayRenderer : IDisposable
{
    private static int _nextSurfaceId;
    private const int InactivePollMilliseconds = 83;
    private const int FocusGraceMilliseconds = 400;
    private const int SettleMilliseconds = 500;
    private const int RefreshQueryMilliseconds = 5000;
    private const double IdlePollHz = 60;
    private const int ParkedPosition = -32000;
    private const int NativeFinalizeMaxAttempts = 50;
    private const long MaxCapturePixels = 9_437_184;
    private static readonly bool LowEndCpu = Environment.ProcessorCount <= 4;

    private readonly Border _surface;
    private readonly Image _image;
    private readonly LinuxHomepageOverlayWindow _window;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _renderTask;
    private readonly object _nativeGate = new();
    private readonly object _frameGate = new();
    private DispatcherTimer? _nativeFinalizeTimer;
    private WriteableBitmap? _overlayBitmap;
    private byte[]? _pendingFrame;
    private byte[]? _reusableFrame;
    private int _pendingFrameWidth;
    private int _pendingFrameHeight;
    private int _presentedFrameWidth;
    private int _presentedFrameHeight;
    private int _presentationQueued;
    private TaskCompletionSource<bool>? _frameSizeReady;
    private nint _overlayHandle;
    private int _nativeFinalizePending;
    private int _nativeFinalizeAttempts;
    private int _nativeFailureQueued;
    private int _nativeStartedLogged;
    private int _startupComplete;
    private string _nativeFailure = "not started";
    private int _disposed;
    private int _stopping;
    private volatile bool _inputPassthroughReady;
    private volatile bool _nativeFinalized;
    private bool _nativeParked;
    private bool _nativePositioned;
    private int _nativeLeft;
    private int _nativeTop;
    private int _nativeWidth;
    private int _nativeHeight;
    private readonly Action _renderFailed;
    private bool _surfaceVisible;
    private bool _compositorAvailable;
    private long _nextCompositorCheck;
    private long _nextInputCheck;
    private long _nextRefreshQuery;
    private long _focusedAt;
    private double _refreshHz = IdlePollHz;
    private Int32Rect _bounds;
    private string _lastProblem = "";

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    internal bool IsSurfaceOpen => _window.IsVisible && HasNativeSurface && !IsDisposed;
    internal bool UsesApplicationDispatcher => ReferenceEquals(_window.Dispatcher, Application.Current?.Dispatcher);
    internal bool HasExclusiveSurface => ReferenceEquals(_window.Content, _surface) && ReferenceEquals(_surface.Child, _image);
    internal nint NativeHandle => Volatile.Read(ref _overlayHandle);
    internal string NativeTitle => _window.Title;
    internal string NativeFailure => _nativeFailure;
    internal bool HasNativeSurface
    {
        get
        {
            nint handle = Volatile.Read(ref _overlayHandle);
            return _nativeFinalized
                && _inputPassthroughReady
                && handle != 0
                && LinuxWindowInterop.IsLiveWindow(handle)
                && LinuxWindowInterop.IsPreparedOverlayWindow(handle)
                && LinuxWindowInterop.IsOverrideRedirectWindow(handle)
                && LinuxWindowInterop.TryGetInputShapeRectangleCount(handle, out int count)
                && count == 0;
        }
    }

    public LinuxHomepageBackgroundOverlayRenderer(Action renderFailed)
    {
        if (!LinuxHomepageBackgroundOverlay.IsSupported)
            throw new InvalidOperationException("The Linux homepage overlay needs an available X11 or XWayland display");
        _renderFailed = renderFailed;

        _image = new Image
        {
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
        };
        _surface = new Border
        {
            Background = Brushes.Transparent,
            Opacity = 0d,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
            Child = _image,
        };
        _window = new LinuxHomepageOverlayWindow(_surface, Interlocked.Increment(ref _nextSurfaceId));
        LinuxOverlaySurface.ReleaseMainWindowClaim(_window);
        _window.SourceInitialized += OnWindowSourceInitialized;
        _window.Loaded += OnWindowLoaded;
        _window.Closed += OnWindowClosed;
        try
        {
            _window.Show();
            LinuxOverlaySurface.ReleaseMainWindowClaim(_window);
            if (!_window.IsVisible)
                throw new InvalidOperationException("The Linux homepage overlay surface closed during startup");
            ScheduleNativeFinalization();
            _renderTask = Task
                .Factory.StartNew(
                    () => RunAsync(_cancellation.SafeToken()),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                )
                .Unwrap();
            Interlocked.Exchange(ref _startupComplete, 1);
        }
        catch
        {
            Interlocked.Exchange(ref _disposed, 1);
            Interlocked.Exchange(ref _stopping, 1);
            try
            {
                _cancellation.Cancel();
            }
            catch (ObjectDisposedException) { }
            StopNativeFinalization();
            _window.SourceInitialized -= OnWindowSourceInitialized;
            _window.Loaded -= OnWindowLoaded;
            _window.Closed -= OnWindowClosed;
            nint handle = Volatile.Read(ref _overlayHandle);
            OverlayDiagnostics.UnregisterOverlayHandle(handle);
            LinuxWindowInterop.ForgetPreparedOverlayWindow(handle);
            if (_window.IsVisible)
                _window.Close();
            _cancellation.Dispose();
            throw;
        }
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        ScheduleNativeFinalization();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ScheduleNativeFinalization();
    }

    private void ScheduleNativeFinalization()
    {
        if (IsDisposed || Volatile.Read(ref _stopping) != 0 || _nativeFinalized || Interlocked.Exchange(ref _nativeFinalizePending, 1) != 0)
            return;
        try
        {
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(BeginNativeFinalization));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _nativeFinalizePending, 0);
        }
    }

    private void BeginNativeFinalization()
    {
        Interlocked.Exchange(ref _nativeFinalizePending, 0);
        if (IsDisposed || Volatile.Read(ref _stopping) != 0)
            return;
        if (TryFinalizeNativeSurface())
            return;
        if (_nativeFinalizeTimer != null)
            return;
        _nativeFinalizeTimer = new DispatcherTimer(DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(100) };
        _nativeFinalizeTimer.Tick += OnNativeFinalizeTick;
        _nativeFinalizeTimer.Start();
    }

    private void OnNativeFinalizeTick(object? sender, EventArgs e)
    {
        if (IsDisposed || Volatile.Read(ref _stopping) != 0 || TryFinalizeNativeSurface())
        {
            StopNativeFinalization();
            return;
        }
        _nativeFinalizeAttempts++;
        if (_nativeFinalizeAttempts < NativeFinalizeMaxAttempts)
            return;
        StopNativeFinalization();
        App.Logger.WriteWarning("LinuxHomepageBackground", "The native X11 homepage surface did not let input pass through");
        if (Interlocked.Exchange(ref _nativeFailureQueued, 1) == 0)
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RestartAfterNativeFailure));
    }

    private bool TryFinalizeNativeSurface()
    {
        if (IsDisposed || Volatile.Read(ref _stopping) != 0)
            return false;
        nint current = Volatile.Read(ref _overlayHandle);
        if (_nativeFinalized && HasNativeSurface)
            return true;
        lock (_nativeGate)
        {
            current = _overlayHandle;
            _nativeFinalized = false;
            _inputPassthroughReady = false;
            if (current != 0)
                LinuxWindowInterop.TryMoveResize(current, ParkedPosition, ParkedPosition, 1, 1);
            _overlayHandle = 0;
            _nativeParked = false;
            _nativePositioned = false;
        }
        if (current != 0)
            ReleaseNativeCandidate(current);

        nint ensuredHandle = 0;
        try
        {
            ensuredHandle = new WindowInteropHelper(_window).EnsureHandle();
        }
        catch (Exception ex)
        {
            _nativeFailure = "WPF handle creation: " + ex.Message;
        }
        List<nint> candidates = new();
#if CROSSPLAT
		if (ProGpuWpfDiagnostics.TryGetWindowHost(_window, out ProGpuWpfWindowHost? host) && host?.SilkWindow?.Native?.X11 is { } x11)
		{
			nint portableHandle = (nint)x11.Window;
			if (portableHandle != 0)
				candidates.Add(portableHandle);
		}
#endif
        nint titledHandle = LinuxWindowInterop.FindOwnWindowByTitle(_window.Title);
        if (titledHandle != 0 && !candidates.Contains(titledHandle))
            candidates.Add(titledHandle);
        if (ensuredHandle != 0 && LinuxWindowInterop.IsLiveWindow(ensuredHandle) && !candidates.Contains(ensuredHandle))
            candidates.Add(ensuredHandle);
        if (candidates.Count == 0)
        {
            _nativeFailure =
                "native surface discovery, WPF handle 0x" + ensuredHandle.ToInt64().ToString("x", CultureInfo.InvariantCulture);
            return false;
        }

        nint handle = 0;
        string failure = "native surface preparation";
        foreach (nint candidate in candidates)
        {
            if (TryPrepareNativeCandidate(candidate, out failure))
            {
                handle = candidate;
                break;
            }
        }
        if (handle == 0)
        {
            _nativeFailure = failure;
            return false;
        }

        lock (_nativeGate)
        {
            if (IsDisposed || Volatile.Read(ref _stopping) != 0)
            {
                ReleaseNativeCandidate(handle);
                return false;
            }
            _overlayHandle = handle;
            _nativeParked = true;
            _nativePositioned = false;
            _inputPassthroughReady = true;
            _nativeFinalized = true;
        }
        _nativeFinalizeAttempts = 0;
        _nativeFailure = string.Empty;
        Interlocked.Exchange(ref _nativeFailureQueued, 0);
        StopNativeFinalization();
        if (Interlocked.Exchange(ref _nativeStartedLogged, 1) == 0)
            App.Logger.WriteLine("LinuxHomepageBackground", "Started the Sober homepage renderer");
        return true;
    }

    private static bool TryPrepareNativeCandidate(nint handle, out string failure)
    {
        failure = "native surface is not live";
        if (!LinuxWindowInterop.IsLiveWindow(handle))
            return false;
        if (!LinuxWindowInterop.TryMoveResize(handle, ParkedPosition, ParkedPosition, 1, 1))
        {
            failure = "initial native parking";
            ReleaseNativeCandidate(handle);
            return false;
        }
        if (
            !LinuxWindowInterop.TryPrepareOverlayWindow(handle)
            || !LinuxWindowInterop.IsLiveWindow(handle)
            || !LinuxWindowInterop.IsPreparedOverlayWindow(handle)
            || !LinuxWindowInterop.IsOverrideRedirectWindow(handle)
        )
        {
            failure = "override-redirect preparation";
            ReleaseNativeCandidate(handle);
            return false;
        }
        if (
            !LinuxWindowInterop.TryMoveResize(handle, ParkedPosition, ParkedPosition, 1, 1)
            || !LinuxWindowInterop.TryGetWindowGeometry(
                handle,
                out int parkedLeft,
                out int parkedTop,
                out int parkedWidth,
                out int parkedHeight
            )
            || parkedLeft != ParkedPosition
            || parkedTop != ParkedPosition
            || parkedWidth != 1
            || parkedHeight != 1
        )
        {
            failure = "post-prepare native parking";
            ReleaseNativeCandidate(handle);
            return false;
        }
        if (
            !LinuxWindowInterop.TrySetClickThrough(handle)
            || !LinuxWindowInterop.TryGetInputShapeRectangleCount(handle, out int inputRectangles)
            || inputRectangles != 0
        )
        {
            failure = "empty native input shape";
            ReleaseNativeCandidate(handle);
            return false;
        }
        OverlayDiagnostics.RegisterOverlayHandle(handle);
        LinuxWindowInterop.TrySetAlwaysOnTop(handle);
        failure = string.Empty;
        return true;
    }

    private static void ReleaseNativeCandidate(nint handle)
    {
        if (handle == 0)
            return;
        LinuxWindowInterop.TryMoveResize(handle, ParkedPosition, ParkedPosition, 1, 1);
        OverlayDiagnostics.UnregisterOverlayHandle(handle);
        LinuxWindowInterop.ForgetPreparedOverlayWindow(handle);
    }

    private void StopNativeFinalization()
    {
        Interlocked.Exchange(ref _nativeFinalizePending, 0);
        DispatcherTimer? timer = _nativeFinalizeTimer;
        _nativeFinalizeTimer = null;
        if (timer == null)
            return;
        timer.Stop();
        timer.Tick -= OnNativeFinalizeTick;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (IsDisposed || Volatile.Read(ref _startupComplete) == 0)
            return;
        Dispose();
        _renderFailed();
    }

    private async Task RunAsync(CancellationToken token)
    {
        const string LOG_IDENT = "LinuxHomepageBackgroundOverlayRenderer::RunAsync";
        using HomepageComposer composer = new(LinuxStartup.OpaqueWindows);
        using LinuxHomepageCapture capture = new();
        bool firstFrame = true;
        long changedAt = 0;
        try
        {
            while (!token.IsCancellationRequested && !IsDisposed)
            {
                long started = Stopwatch.GetTimestamp();
                long now = Environment.TickCount64;
                nint window = RobloxWindowTracker.Current.Hwnd;
                if (!TryFindSurface(now) || !await IsInputPassthroughAsync(now, token).ConfigureAwait(false))
                {
                    await HideAsync(token).ConfigureAwait(false);
                    composer.Release();
                    capture.Release();
                    await Task.Delay(InactivePollMilliseconds, token).ConfigureAwait(false);
                    continue;
                }
                if (now >= _nextRefreshQuery)
                {
                    _refreshHz = Math.Clamp(LinuxDisplayMetrics.RefreshRateForWindow(window), 24d, 360d);
                    _nextRefreshQuery = now + RefreshQueryMilliseconds;
                }

                bool sourceChanged = capture.Update(window, _bounds.Width, _bounds.Height);
                if (capture.Failed)
                    ReportProblem("The Roblox window could not be captured, the homepage background waits until it recovers");
                bool drawn = !capture.Failed && composer.Render(capture.Pixels, capture.Width, capture.Height, sourceChanged);
                if (sourceChanged || drawn)
                    changedAt = now;
                if (capture.Failed || !composer.IsVisible)
                {
                    await HideAsync(token).ConfigureAwait(false);
                }
                else if (drawn || !_surfaceVisible || !IsPlacedAt(_bounds))
                {
                    if (_surfaceVisible && !IsPlacedAt(_bounds))
                        await SetSurfaceVisibilityAsync(false, token).ConfigureAwait(false);
                    if (drawn)
                        await PresentAsync(composer, token).ConfigureAwait(false);
                    if (!MoveOverlay(_bounds))
                    {
                        await HideAsync(token).ConfigureAwait(false);
                    }
                    else if (!_surfaceVisible)
                    {
                        await SetSurfaceVisibilityAsync(true, token).ConfigureAwait(false);
                        if (firstFrame)
                            App.Logger.WriteLine(
                                LOG_IDENT,
                                $"Drew the first homepage background at {_bounds.Width}x{_bounds.Height} in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms"
                            );
                        firstFrame = false;
                        _lastProblem = "";
                    }
                }
                await DelayAsync(started, now - changedAt < SettleMilliseconds ? _refreshHz : IdlePollHz, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ParkOverlay();
            App.Logger.WriteException(LOG_IDENT, ex);
            await QueueRestartAsync(token).ConfigureAwait(false);
        }
        finally
        {
            ParkOverlay();
            _cancellation.Dispose();
        }
    }

    private async Task QueueRestartAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(2000, token).ConfigureAwait(false);
            if (!IsDisposed && !_window.Dispatcher.HasShutdownStarted)
                _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RestartAfterRenderFailure));
        }
        catch (OperationCanceledException) { }
    }

    private bool TryFindSurface(long now)
    {
        if (now >= _nextCompositorCheck)
        {
            _compositorAvailable = LinuxWindowInterop.HasActiveX11Compositor;
            _nextCompositorCheck = now + 2000;
        }
        if (!OverlayHub.HomepageBackgroundActive)
            return false;
        if (!_compositorAvailable)
        {
            ReportProblem("The X11 compositor is unavailable, the homepage background waits until it recovers");
            return false;
        }
        RobloxWindowRect window = RobloxWindowTracker.Current;
        if (TryResolveFocusedGeometry(window, out int left, out int top, out int width, out int height))
        {
            _focusedAt = now;
            _bounds = new Int32Rect(left, top, width, height);
        }
        else if (!window.Valid || !_surfaceVisible || now - _focusedAt >= FocusGraceMilliseconds)
        {
            return false;
        }
        if ((long)_bounds.Width * _bounds.Height <= MaxCapturePixels)
            return true;
        ReportProblem("The Roblox window is too large for the homepage background");
        return false;
    }

    private async Task<bool> IsInputPassthroughAsync(long now, CancellationToken token)
    {
        if (now >= _nextInputCheck)
        {
            _nextInputCheck = now + 2000;
            _inputPassthroughReady = await EnsureInputPassthroughAsync(token).ConfigureAwait(false);
        }
        if (!_inputPassthroughReady)
            ReportProblem("Clicks cannot pass through the overlay, so the homepage background stays hidden");
        return _inputPassthroughReady;
    }

    private void ReportProblem(string problem)
    {
        if (_lastProblem == problem)
            return;
        _lastProblem = problem;
        App.Logger.WriteWarning("LinuxHomepageBackground", problem);
    }

    private async Task HideAsync(CancellationToken token)
    {
        if (_surfaceVisible)
            await SetSurfaceVisibilityAsync(false, token).ConfigureAwait(false);
        ParkOverlay();
    }

    private static async Task DelayAsync(long started, double rate, CancellationToken token)
    {
        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        double remaining = Math.Max(1000d / rate, LowEndCpu ? elapsed * 2 : elapsed) - elapsed;
        if (remaining > 0.25d)
            await Task.Delay(TimeSpan.FromMilliseconds(remaining), token).ConfigureAwait(false);
        else
            await Task.Yield();
        token.ThrowIfCancellationRequested();
    }

    private void RestartAfterRenderFailure()
    {
        if (IsDisposed)
            return;
        Dispose();
        _renderFailed();
    }

    private void RestartAfterNativeFailure()
    {
        if (Interlocked.Exchange(ref _nativeFailureQueued, 0) == 0 || IsDisposed || _nativeFinalized)
            return;
        RestartAfterRenderFailure();
    }

    private static bool TryResolveFocusedGeometry(RobloxWindowRect current, out int left, out int top, out int width, out int height)
    {
        left = 0;
        top = 0;
        width = 0;
        height = 0;
        if (current.Valid && current.Hwnd == 0 && current.Foreground && LinuxGameOverlay.FramesAvailable)
        {
            left = current.Left;
            top = current.Top;
            width = current.Width;
            height = current.Height;
            return width > 0 && height > 0;
        }
        if (!current.Valid || current.Hwnd == 0)
            return false;

        nint focused = LinuxWindowInterop.GetFocusedWindow();
        nint active = LinuxWindowInterop.GetActiveTopLevelWindow();
        bool isFocused =
            LinuxWindowInterop.IsSameOrDescendantWindow(focused, current.Hwnd)
            || LinuxWindowInterop.IsSameOrDescendantWindow(active, current.Hwnd)
            || OverlayDiagnostics.IsOverlayHandle(focused)
            || OverlayDiagnostics.IsOverlayHandle(active);
        if (!isFocused)
            return false;

        return LinuxWindowInterop.TryGetWindowGeometry(current.Hwnd, out left, out top, out width, out height) && width > 0 && height > 0;
    }

    private bool IsPlacedAt(Int32Rect bounds) =>
        _nativePositioned
        && !_nativeParked
        && _nativeLeft == bounds.X
        && _nativeTop == bounds.Y
        && _nativeWidth == bounds.Width
        && _nativeHeight == bounds.Height;

    private bool MoveOverlay(Int32Rect bounds)
    {
        lock (_nativeGate)
        {
            if (Volatile.Read(ref _stopping) != 0 || !_nativeFinalized || !_inputPassthroughReady)
                return false;
            nint handle = Volatile.Read(ref _overlayHandle);
            if (handle == 0)
                return false;
            if (IsPlacedAt(bounds))
                return true;
            if (!LinuxWindowInterop.TryMoveResize(handle, bounds.X, bounds.Y, bounds.Width, bounds.Height))
            {
                _nativeFinalized = false;
                _inputPassthroughReady = false;
                _nativePositioned = false;
                return false;
            }
            LinuxWindowInterop.TrySetAlwaysOnTop(handle);
            _nativeLeft = bounds.X;
            _nativeTop = bounds.Y;
            _nativeWidth = bounds.Width;
            _nativeHeight = bounds.Height;
            _nativeParked = false;
            _nativePositioned = true;
            return true;
        }
    }

    private bool ParkOverlay()
    {
        lock (_nativeGate)
            return ParkOverlayLocked();
    }

    private bool ParkOverlayLocked()
    {
        if (_nativeParked)
            return true;
        nint handle = Volatile.Read(ref _overlayHandle);
        if (handle != 0 && LinuxWindowInterop.TryMoveResize(handle, ParkedPosition, ParkedPosition, 1, 1))
        {
            _nativeParked = true;
            _nativePositioned = false;
            return true;
        }
        return false;
    }

    public bool RequestStop()
    {
        Interlocked.Exchange(ref _stopping, 1);
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException) { }
        return ParkOverlay();
    }

    private async Task PresentAsync(HomepageComposer composer, CancellationToken token)
    {
        Task? resized = null;
        lock (_frameGate)
        {
            byte[] reusable = _pendingFrame ?? _reusableFrame ?? [];
            _pendingFrame = composer.Frame;
            _reusableFrame = null;
            composer.Frame = reusable;
            _pendingFrameWidth = _bounds.Width;
            _pendingFrameHeight = _bounds.Height;
            if (_presentedFrameWidth != _bounds.Width || _presentedFrameHeight != _bounds.Height)
            {
                _frameSizeReady ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                resized = _frameSizeReady.Task;
            }
        }
        SchedulePresentation();
        if (resized != null)
            await resized.WaitAsync(token).ConfigureAwait(false);
    }

    private void SchedulePresentation()
    {
        if (Interlocked.Exchange(ref _presentationQueued, 1) != 0)
            return;
        Dispatcher dispatcher = _window.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            Interlocked.Exchange(ref _presentationQueued, 0);
            return;
        }
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(PresentLatestFrame));
            LinuxOverlaySurface.WakePresentation(_window);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _presentationQueued, 0);
        }
    }

    private void PresentLatestFrame()
    {
        byte[]? pixels;
        int width;
        int height;
        lock (_frameGate)
        {
            pixels = _pendingFrame;
            width = _pendingFrameWidth;
            height = _pendingFrameHeight;
            _pendingFrame = null;
        }

        if (pixels != null && !IsDisposed)
        {
            if (_overlayBitmap == null || _overlayBitmap.PixelWidth != width || _overlayBitmap.PixelHeight != height)
            {
                _overlayBitmap = new WriteableBitmap(width, height, 96d, 96d, PixelFormats.Pbgra32, null);
                _image.Source = _overlayBitmap;
            }
            CopyFrame(_overlayBitmap, pixels, width, height);
            TaskCompletionSource<bool>? ready = null;
            lock (_frameGate)
            {
                _reusableFrame = pixels;
                _presentedFrameWidth = width;
                _presentedFrameHeight = height;
                if (_frameSizeReady != null)
                {
                    ready = _frameSizeReady;
                    _frameSizeReady = null;
                }
            }
            ready?.TrySetResult(true);
        }

        Interlocked.Exchange(ref _presentationQueued, 0);
        lock (_frameGate)
        {
            if (_pendingFrame == null)
                return;
        }
        SchedulePresentation();
    }

    internal static void CopyFrame(WriteableBitmap bitmap, byte[] pixels, int width, int height)
    {
        int sourceStride = checked(width * 4);
        bitmap.Lock();
        try
        {
            unsafe
            {
                fixed (byte* source = pixels)
                {
                    byte* destination = (byte*)bitmap.BackBuffer;
                    if (bitmap.BackBufferStride == sourceStride)
                    {
                        Buffer.MemoryCopy(source, destination, pixels.Length, pixels.Length);
                    }
                    else
                    {
                        for (int row = 0; row < height; row++)
                            Buffer.MemoryCopy(
                                source + row * sourceStride,
                                destination + row * bitmap.BackBufferStride,
                                sourceStride,
                                sourceStride
                            );
                    }
                }
            }
            bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally
        {
            bitmap.Unlock();
        }
    }

    private async Task<bool> EnsureInputPassthroughAsync(CancellationToken token)
    {
        Dispatcher dispatcher = _window.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return false;
        bool ready = false;
        DispatcherOperation operation = dispatcher.InvokeAsync(
            () =>
            {
                if (!IsDisposed)
                    ready = TryFinalizeNativeSurface();
            },
            DispatcherPriority.Send,
            token
        );
        await operation.Task.ConfigureAwait(false);
        return ready;
    }

    private async Task SetSurfaceVisibilityAsync(bool visible, CancellationToken token)
    {
        Dispatcher dispatcher = _window.Dispatcher;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;
        DispatcherOperation operation = dispatcher.InvokeAsync(
            () =>
            {
                if (!IsDisposed)
                    _surface.Opacity = visible ? 1d : 0d;
            },
            DispatcherPriority.Send,
            token
        );
        await operation.Task.ConfigureAwait(false);
        _surfaceVisible = visible;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        StopNativeFinalization();
        _nativeFinalized = false;
        _inputPassthroughReady = false;
        RequestStop();
        _window.SourceInitialized -= OnWindowSourceInitialized;
        _window.Loaded -= OnWindowLoaded;
        _window.Closed -= OnWindowClosed;
        nint handle = Volatile.Read(ref _overlayHandle);
        ReleaseNativeCandidate(handle);
        if (_window.IsVisible)
            _window.Close();
        if (Volatile.Read(ref _nativeStartedLogged) != 0)
            App.Logger.WriteLine("LinuxHomepageBackground", "Stopped the Sober homepage renderer");
    }
}
