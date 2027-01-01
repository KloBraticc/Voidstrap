using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Integrations.Overlays;

internal sealed class LinuxHomepageOverlayWindow : Window
{
    internal LinuxHomepageOverlayWindow(Border surface, int surfaceId)
    {
        Title =
            "Voidstrap Homepage Background Overlay "
            + Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
            + "-"
            + surfaceId.ToString(CultureInfo.InvariantCulture);
        Width = 1;
        Height = 1;
        Left = -32000;
        Top = -32000;
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        Content = surface;
    }
}

internal sealed class LinuxHomepageBackgroundOverlay : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly bool _forceRenderer;
    private LinuxHomepageBackgroundOverlayRenderer? _renderer;
    private IDisposable? _trackerLease;
    private int _reconcilePending;
    private bool _trackerSubscribed;
    private int _disposed;

    public static bool IsSupported =>
        Voidstrap.Utility.Platform.UsesLinuxHost && LinuxOverlaySurface.IsSupported && LinuxWindowInterop.HasActiveX11Compositor;

    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
    public bool IsSafeToRelease => IsDisposed && _renderer == null && _trackerLease == null;
    internal bool IsSurfaceOpen => _renderer is { IsSurfaceOpen: true };
    internal bool UsesApplicationDispatcher => _renderer is { UsesApplicationDispatcher: true };
    internal bool HasExclusiveSurface => _renderer is { HasExclusiveSurface: true };
    internal bool HasNativeSurface => _renderer is { HasNativeSurface: true };
    internal nint NativeHandle => _renderer?.NativeHandle ?? 0;
    internal string NativeTitle => _renderer?.NativeTitle ?? string.Empty;
    internal string NativeFailure => _renderer?.NativeFailure ?? string.Empty;

    public LinuxHomepageBackgroundOverlay()
        : this(false) { }

    internal LinuxHomepageBackgroundOverlay(bool forceRenderer)
    {
        if (!IsSupported)
            throw new InvalidOperationException("The Linux homepage overlay needs an available X11 or XWayland display");
        Application? application = Application.Current;
        if (application == null || !application.Dispatcher.CheckAccess())
            throw new InvalidOperationException("The Linux homepage overlay must be created on the application dispatcher");
        _dispatcher = application.Dispatcher;
        _forceRenderer = forceRenderer;
        if (forceRenderer)
        {
            CreateRenderer();
            return;
        }

        RobloxWindowTracker.Changed += OnTrackerChanged;
        _trackerSubscribed = true;
        try
        {
            _trackerLease = RobloxWindowTracker.Acquire();
            QueueReconcile();
        }
        catch
        {
            ReleaseTracker();
            throw;
        }
    }

    private void OnTrackerChanged(object? sender, RobloxWindowRect current)
    {
        QueueReconcile();
    }

    private void QueueReconcile()
    {
        if (_forceRenderer || IsDisposed || Interlocked.Exchange(ref _reconcilePending, 1) != 0)
            return;
        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Reconcile));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _reconcilePending, 0);
        }
    }

    private void Reconcile()
    {
        Interlocked.Exchange(ref _reconcilePending, 0);
        if (IsDisposed)
            return;
        bool shouldRun = OverlayHub.HomepageBackgroundActive && RobloxWindowTracker.Current.Valid;
        if (!shouldRun)
        {
            LinuxHomepageBackgroundOverlayRenderer? renderer = _renderer;
            _renderer = null;
            renderer?.Dispose();
            return;
        }
        if (_renderer is { IsDisposed: false })
            return;
        try
        {
            CreateRenderer();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("LinuxHomepageBackgroundOverlay::Reconcile", ex);
            OnRendererFailure();
        }
    }

    private void CreateRenderer()
    {
        if (IsDisposed || _renderer is { IsDisposed: false })
            return;
        Application application =
            Application.Current ?? throw new InvalidOperationException("The Linux homepage overlay needs an active WPF application");
        Window? previousMainWindow = application.MainWindow;
        Window? mainWindowGuard = null;
        try
        {
            if (previousMainWindow == null)
            {
                mainWindowGuard = new Window();
                application.MainWindow = mainWindowGuard;
            }
            LinuxHomepageBackgroundOverlayRenderer renderer = new(OnRendererFailure);
            // Showing its window lets other work run, and joining a game can stop this overlay right then
            if (IsDisposed)
                renderer.Dispose();
            else
                _renderer = renderer;
        }
        finally
        {
            if (ReferenceEquals(application.MainWindow, mainWindowGuard) || application.MainWindow is LinuxHomepageOverlayWindow)
                application.MainWindow = previousMainWindow!;
            mainWindowGuard?.Close();
        }
    }

    private void OnRendererFailure()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        ReleaseTracker();
        LinuxHomepageBackgroundOverlayRenderer? renderer = _renderer;
        _renderer = null;
        renderer?.Dispose();
        OverlayHub.OnLinuxHomepageOverlayStopped(this);
    }

    private void ReleaseTracker()
    {
        if (_trackerSubscribed)
        {
            RobloxWindowTracker.Changed -= OnTrackerChanged;
            _trackerSubscribed = false;
        }
        IDisposable? trackerLease = _trackerLease;
        _trackerLease = null;
        trackerLease?.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        ReleaseTracker();
        LinuxHomepageBackgroundOverlayRenderer? renderer = _renderer;
        _renderer = null;
        renderer?.Dispose();
    }
}
