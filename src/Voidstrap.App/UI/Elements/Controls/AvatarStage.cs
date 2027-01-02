using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class AvatarStage : FrameworkElement
{
    private readonly bool _ownThread = Voidstrap.Utility.Platform.IsWindows;

    private Visual? _child;

    private AvatarScreen? _screen;

    private Dispatcher? _screenDispatcher;

    private VisualTarget? _target;

    private AvatarScene? _scene;

    private AvatarBackdropHandle _backdrop = new();

    private uint _wanted;

    private uint _shown;

    private bool _active;

    private bool _calm;

    private bool _turning = true;

    private bool _still;

    private double? _stance;

    public event EventHandler? Shown;

    public event EventHandler<string>? Failed;

    public bool Turning
    {
        get => _turning;
        set
        {
            _turning = value;
            if (_screen != null)
                NativeAvatar.Rotate(_screen.Stage, value);
        }
    }

    public bool Still
    {
        get => _still;
        set
        {
            _still = value;
            if (_screen != null)
                NativeAvatar.SetStill(_screen.Stage, value);
        }
    }

    public double? Stance
    {
        get => _stance;
        set
        {
            _stance = value;
            if (_screen != null && value is { } turned)
                NativeAvatar.Stand(_screen.Stage, turned);
        }
    }

    protected override int VisualChildrenCount => _child == null ? 0 : 1;

    protected override Visual GetVisualChild(int index) => _child ?? throw new ArgumentOutOfRangeException(nameof(index));

    public void Show(AvatarScene? scene)
    {
        if (scene == null)
        {
            Stop();
            return;
        }
        try
        {
            bool aim = _scene == null;
            _scene = scene;
            AvatarScreen screen = _screen ?? Start();
            _wanted = NativeAvatar.Show(screen.Stage, scene.Handle, aim);
        }
        catch (Exception ex)
        {
            Failed?.Invoke(this, ex.Message);
        }
    }

    public void SetBackdrop(AvatarBackdropHandle backdrop)
    {
        AvatarBackdropHandle old = _backdrop;
        _backdrop = backdrop;
        if (_screen != null)
            NativeAvatar.SetBackdrop(_screen.Stage, backdrop);
        old.Dispose();
    }

    public void SetActive(bool active, bool calm)
    {
        _active = active;
        _calm = calm;
        if (_screen != null)
            NativeAvatar.SetActive(_screen.Stage, active, calm);
    }

    public void Hold(bool held)
    {
        if (_screen != null)
            NativeAvatar.Hold(_screen.Stage, held);
    }

    public void Turn(double yaw, double pitch)
    {
        if (_screen != null)
            NativeAvatar.Turn(_screen.Stage, yaw, pitch);
    }

    public void Shift(double right, double up)
    {
        double height = Math.Max(ActualHeight, 1.0);
        if (_screen != null)
            NativeAvatar.Shift(_screen.Stage, right / height, up / height);
    }

    public void Zoom(double factor)
    {
        if (_screen != null)
            NativeAvatar.Zoom(_screen.Stage, factor);
    }

    public void Play(AvatarAnimationHandle animation, double seconds)
    {
        if (_screen != null)
            NativeAvatar.Play(_screen.Stage, animation, seconds);
    }

    public void Recenter()
    {
        if (_screen != null)
            NativeAvatar.Recenter(_screen.Stage);
    }

    public void Stop()
    {
        _scene = null;
        _shown = _wanted = 0;
        AvatarScreen? screen = _screen;
        Dispatcher? dispatcher = _screenDispatcher;
        VisualTarget? target = _target;
        _screen = null;
        _screenDispatcher = null;
        _target = null;
        if (_child != null)
            RemoveVisualChild(_child);
        _child = null;
        if (screen == null || dispatcher == null)
            return;
        if (!_ownThread)
        {
            screen.Stop();
            return;
        }
        dispatcher.BeginInvoke(() =>
        {
            screen.Stop();
            target?.Dispose();
            dispatcher.InvokeShutdown();
        });
    }

    public Task SaveSnapshotAsync(string path)
    {
        (int width, int height) = PixelSize();
        return _scene is AvatarScene scene && width > 0 && height > 0 ? AvatarSnapshot.WriteAsync(scene, _backdrop, width, height, path) : Task.CompletedTask;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Resize();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Resize();
    }

    private void Resize()
    {
        (int width, int height) = PixelSize();
        _screen?.Resize(RenderSize, width, height);
    }

    private (int Width, int Height) PixelSize()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        return ((int)Math.Round(ActualWidth * dpi.DpiScaleX), (int)Math.Round(ActualHeight * dpi.DpiScaleY));
    }

    private static DrawingVisual CreateSurface()
    {
        DrawingVisual surface = new();
        RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.Linear);
        return surface;
    }

    private AvatarScreen Start()
    {
        if (_ownThread)
        {
            HostVisual host = new();
            (_screenDispatcher, _screen, _target) = StartThread(host);
            _child = host;
        }
        else
        {
            DrawingVisual surface = CreateSurface();
            _screen = CreateScreen(Dispatcher, surface);
            _screenDispatcher = Dispatcher;
            _child = surface;
        }
        AddVisualChild(_child);
        NativeAvatar.Rotate(_screen.Stage, _turning);
        NativeAvatar.SetStill(_screen.Stage, _still);
        if (_stance is { } turned)
            NativeAvatar.Stand(_screen.Stage, turned);
        NativeAvatar.SetBackdrop(_screen.Stage, _backdrop);
        NativeAvatar.SetActive(_screen.Stage, _active, _calm);
        Resize();
        return _screen;
    }

    private (Dispatcher Dispatcher, AvatarScreen Screen, VisualTarget Target) StartThread(HostVisual host)
    {
        TaskCompletionSource<(Dispatcher, AvatarScreen, VisualTarget)> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                DrawingVisual surface = CreateSurface();
                VisualTarget target = new(host) { RootVisual = surface };
                started.SetResult((dispatcher, CreateScreen(dispatcher, surface), target));
            }
            catch (Exception ex)
            {
                started.SetException(ex);
                return;
            }
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "Avatar preview",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return started.Task.GetAwaiter().GetResult();
    }

    private AvatarScreen CreateScreen(Dispatcher dispatcher, DrawingVisual surface)
    {
        AvatarScreen? screen = null;
        uint last = 0;
        screen = new AvatarScreen(
            dispatcher,
            _ownThread ? DispatcherPriority.Send : DispatcherPriority.Background,
            surface,
            _ownThread,
            scene =>
            {
                if (scene == last)
                    return;
                last = scene;
                Dispatcher.BeginInvoke(() => OnFrameShown(screen, scene));
            },
            message => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(screen, _screen))
                    Failed?.Invoke(this, message);
            })
        );
        return screen;
    }

    private void OnFrameShown(AvatarScreen? screen, uint scene)
    {
        if (!ReferenceEquals(screen, _screen) || scene != _wanted || scene == _shown)
            return;
        _shown = scene;
        Shown?.Invoke(this, EventArgs.Empty);
    }
}
