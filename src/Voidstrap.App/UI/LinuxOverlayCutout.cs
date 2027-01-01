using System.Windows;
using System.Windows.Controls.Primitives;
#if CROSSPLAT
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;
#endif

namespace Voidstrap.UI;

internal static class LinuxOverlayCutout
{
#if CROSSPLAT
    private const int DesktopCheckMilliseconds = 2000;

    private const int SeeThroughDepth = 32;

    private static readonly ConditionalWeakTable<Window, Cutout> Windows = new();

    private static readonly ConditionalWeakTable<ProGpuWpfWindowHost, Cutout> Hosts = new();

    private static readonly List<Window> Shown = [];

    private static DispatcherTimer? _desktopCheck;

    private static bool _shapesWork;

    private static bool _blended;

    private static long _checkAt;

    private static bool _reported;

    public static void Attach(Window window)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return;
        window.SourceInitialized += OnSourceInitialized;
        window.IsVisibleChanged += OnVisibleChanged;
        window.Closed += OnClosed;
    }

    public static void Attach(Popup list, object nativeHost)
    {
        const string LOG_IDENT = "LinuxOverlayCutout::Attach";
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || list.Child == null || LinuxSharedGpuDevice.PopupHost(nativeHost) is not { } host)
            return;
        CheckDesktop();
        if (!_shapesWork || _blended)
            return;
        try
        {
            LinuxWindowReveal.InitializeHidden?.Invoke(host, null);
            Track(host, list.Child);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A list could not be cut to its shape: " + ex.GetBaseException().Message);
        }
    }

    public static bool IsCutting(Window window) => Windows.TryGetValue(window, out Cutout? cutout) && cutout.IsNeeded;

    public static bool TryClip(Window window, Int32Rect? area)
    {
        if (!Windows.TryGetValue(window, out Cutout? cutout) || !cutout.TryClip(area, out bool changed))
            return false;
        if (changed)
            LinuxOverlaySurface.WakePresentation(window);
        return true;
    }

    public static void BeforePresent(ProGpuWpfWindowHost host)
    {
        if (Hosts.TryGetValue(host, out Cutout? cutout))
            cutout.Update();
    }

    private static Cutout Track(ProGpuWpfWindowHost host, Visual content)
    {
        Cutout cutout = new(host, content);
        Hosts.AddOrUpdate(host, cutout);
        cutout.Conceal();
        return cutout;
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is Window { AllowsTransparency: true } window && ProGpuWpfDiagnostics.TryGetWindowHost(window, out ProGpuWpfWindowHost? host) && host is not null)
            Windows.AddOrUpdate(window, Track(host, window));
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Window window = (Window)sender;
        Shown.Remove(window);
        if (window.IsVisible)
            Shown.Add(window);
        if (_desktopCheck == null)
        {
            _desktopCheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(DesktopCheckMilliseconds) };
            _desktopCheck.Tick += OnDesktopCheck;
        }
        _desktopCheck.IsEnabled = Shown.Count > 0;
    }

    private static void OnClosed(object? sender, EventArgs e)
    {
        Window window = (Window)sender!;
        window.SourceInitialized -= OnSourceInitialized;
        window.IsVisibleChanged -= OnVisibleChanged;
        window.Closed -= OnClosed;
        Windows.Remove(window);
        Shown.Remove(window);
    }

    private static void OnDesktopCheck(object? sender, EventArgs e)
    {
        foreach (Window window in Shown)
        {
            if (Windows.TryGetValue(window, out Cutout? cutout) && cutout.IsCut != cutout.IsNeeded)
                LinuxOverlaySurface.WakePresentation(window);
        }
    }

    private static void CheckDesktop()
    {
        long now = Environment.TickCount64;
        if (now < _checkAt)
            return;
        _checkAt = now + DesktopCheckMilliseconds;
        _shapesWork =
            LinuxWindowInterop.IsAvailable
            && !LinuxX11CompositorController.IsWaylandSession()
            && !LinuxSteamOS.Current.IsGamescopeSession;
        _blended = _shapesWork && LinuxWindowInterop.HasActiveX11Compositor;
    }

    private sealed class Cutout(ProGpuWpfWindowHost host, Visual content)
    {
        private List<(int X, int Y, int Width, int Height)>? _applied;

        private Int32Rect? _area;

        private nint _handle;

        private bool _seeThrough;

        private bool _failed;

        public bool IsCut => _applied != null;

        public bool IsNeeded
        {
            get
            {
                CheckDesktop();
                if (!_shapesWork || _failed || host.SilkWindow?.Native?.X11 is not { } x11 || x11.Window == 0)
                    return false;
                nint handle = (nint)x11.Window;
                if (handle != _handle)
                {
                    _handle = handle;
                    _applied = null;
                    _seeThrough = !LinuxWindowInterop.TryGetWindowDepth(handle, out int depth) || depth == SeeThroughDepth;
                }
                return !_blended || !_seeThrough;
            }
        }

        private FrameworkElement? Root
        {
            get
            {
                DependencyObject root = content;
                while (VisualTreeHelper.GetParent(root) is { } parent)
                    root = parent;
                return root as FrameworkElement;
            }
        }

        public void Conceal()
        {
            if (IsNeeded)
                Apply([]);
        }

        public bool TryClip(Int32Rect? area, out bool changed)
        {
            bool moved = !_area.Equals(area);
            _area = area;
            bool needed = IsNeeded;
            changed = needed && moved && Cut();
            return needed;
        }

        public void Update()
        {
            if (IsNeeded)
                Cut();
            else
                Restore();
        }

        private bool Cut()
        {
            const string LOG_IDENT = "LinuxOverlayCutout::Cut";
            try
            {
                if (Root is not { ActualWidth: > 0 } root || !LinuxWindowInterop.TryGetWindowGeometry(_handle, out _, out _, out int width, out int height))
                    return false;
                Rect visible = new(0, 0, width, height);
                if (_area is { } area)
                    visible.Intersect(new Rect(area.X, area.Y, area.Width, area.Height));
                return Apply(LinuxOverlayShape.Measure(root, width / root.ActualWidth, visible));
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "An overlay could not be cut to its shape: " + ex.Message);
                _failed = true;
                Restore();
                return false;
            }
        }

        private bool Apply(List<(int X, int Y, int Width, int Height)> rows)
        {
            const string LOG_IDENT = "LinuxOverlayCutout::Apply";
            if (_applied != null && _applied.SequenceEqual(rows))
                return false;
            _applied = LinuxWindowInterop.TrySetBoundingRectangles(_handle, rows) ? rows : null;
            if (!_reported)
            {
                _reported = true;
                App.Logger.WriteLine(
                    LOG_IDENT,
                    (_blended ? "Windows are opaque with this renderer" : "No compositor is running") + ", so overlays are cut to what they show"
                );
            }
            return true;
        }

        private void Restore()
        {
            if (_applied == null)
                return;
            _applied = null;
            LinuxWindowInterop.TryClearShape(_handle);
        }
    }
#else
    public static void Attach(Window window) { }

    public static void Attach(Popup list, object nativeHost) { }

    public static bool IsCutting(Window window) => false;

    public static bool TryClip(Window window, Int32Rect? area) => false;
#endif
}
