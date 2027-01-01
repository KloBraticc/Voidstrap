using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class AvatarStage : FrameworkElement
{
    private readonly bool _ownThread = Voidstrap.Utility.Platform.IsWindows;

    private Visual? _child;

    private AvatarPump? _pump;

    private Dispatcher? _pumpDispatcher;

    private VisualTarget? _target;

    private AvatarScene? _scene;

    private AvatarTexture? _backdrop;

    private int _version;

    private bool _active;

    private bool _calm;

    public AvatarMotion Motion { get; } = new();

    public int FramesShown => _pump?.FramesShown ?? 0;

    public event EventHandler? Shown;

    public event EventHandler<string>? Failed;

    protected override int VisualChildrenCount => _child == null ? 0 : 1;

    protected override Visual GetVisualChild(int index) => _child ?? throw new ArgumentOutOfRangeException(nameof(index));

    public void Show(AvatarScene? scene)
    {
        if (scene == null)
        {
            Stop();
            return;
        }
        _scene = scene;
        _ = PrepareAsync(scene, ++_version);
    }

    public void SetBackdrop(AvatarTexture? backdrop)
    {
        _backdrop = backdrop;
        _pump?.SetBackdrop(backdrop);
    }

    public void SetActive(bool active, bool calm)
    {
        _active = active;
        _calm = calm;
        _pump?.SetActive(active, calm);
    }

    public void SetHeld(bool held) => _pump?.SetHeld(held);

    public void Wake() => _pump?.Wake();

    public void Stop()
    {
        _version++;
        _scene = null;
        AvatarPump? pump = _pump;
        Dispatcher? dispatcher = _pumpDispatcher;
        VisualTarget? target = _target;
        _pump = null;
        _pumpDispatcher = null;
        _target = null;
        if (_child != null)
            RemoveVisualChild(_child);
        _child = null;
        if (pump == null || dispatcher == null)
            return;
        if (!_ownThread)
        {
            pump.Stop();
            return;
        }
        dispatcher.BeginInvoke(() =>
        {
            pump.Stop();
            target?.Dispose();
            dispatcher.InvokeShutdown();
        });
    }

    public async Task SaveSnapshotAsync(string path)
    {
        const string LOG_IDENT = "AvatarStage::SaveSnapshotAsync";
        if (_scene is not AvatarScene scene)
            return;
        (int width, int height) = PixelSize();
        AvatarTexture? backdrop = _backdrop;
        if (width <= 0 || height <= 0)
            return;
        try
        {
            await Task.Run(() =>
            {
                int[] frame = new int[width * height];
                new AvatarRenderer(scene).Render(frame, width, height, AvatarMotion.Rest(scene, height / (double)width), 0.0, 0.0, backdrop);
                return AvatarSnapshot.WriteAsync(path, frame, width, height);
            });
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The avatar picture could not be kept: " + ex.Message);
        }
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
        _pump?.Resize(RenderSize, width, height);
    }

    private (int Width, int Height) PixelSize()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        return ((int)Math.Round(ActualWidth * dpi.DpiScaleX), (int)Math.Round(ActualHeight * dpi.DpiScaleY));
    }

    private async Task PrepareAsync(AvatarScene scene, int version)
    {
        try
        {
            (int width, int height) = PixelSize();
            AvatarTexture? backdrop = _backdrop;
            AvatarRenderer renderer = await Task.Run(() =>
            {
                AvatarRenderer fresh = new(scene);
                if (width > 0 && height > 0)
                    fresh.Render(new int[width * height], width, height, AvatarMotion.Rest(scene, height / (double)width), 0.0, 0.0, backdrop);
                return fresh;
            });
            if (version != _version)
                return;
            AvatarPump pump = _pump ?? Start();
            pump.Use(scene, renderer);
            Resize();
            pump.SetBackdrop(_backdrop);
            pump.SetActive(_active, _calm);
        }
        catch (Exception ex)
        {
            if (version == _version)
                Failed?.Invoke(this, ex.Message);
        }
    }

    private AvatarPump Start()
    {
        DrawingVisual CreateSurface()
        {
            DrawingVisual surface = new();
            RenderOptions.SetBitmapScalingMode(surface, BitmapScalingMode.Linear);
            return surface;
        }
        if (!_ownThread)
        {
            DrawingVisual surface = CreateSurface();
            _child = surface;
            AddVisualChild(surface);
            _pumpDispatcher = Dispatcher;
            return _pump = CreatePump(Dispatcher, surface);
        }
        HostVisual host = new();
        _child = host;
        AddVisualChild(host);
        TaskCompletionSource<(Dispatcher, AvatarPump, VisualTarget)> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                DrawingVisual surface = CreateSurface();
                VisualTarget target = new(host) { RootVisual = surface };
                started.SetResult((dispatcher, CreatePump(dispatcher, surface), target));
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
        (_pumpDispatcher, _pump, _target) = started.Task.GetAwaiter().GetResult();
        return _pump;
    }

    private AvatarPump CreatePump(Dispatcher dispatcher, DrawingVisual surface)
    {
        AvatarPump? pump = null;
        pump = new AvatarPump(
            dispatcher,
            _ownThread ? DispatcherPriority.Send : DispatcherPriority.Background,
            surface,
            Motion,
            () => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(pump, _pump))
                    Shown?.Invoke(this, EventArgs.Empty);
            }),
            ex => Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(pump, _pump))
                    Failed?.Invoke(this, ex.Message);
            })
        );
        return pump;
    }
}
