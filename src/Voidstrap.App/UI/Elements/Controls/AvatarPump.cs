using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls;

internal sealed class AvatarPump
{
    private const int FrameLimit = 900;

    private const double MinDetail = 0.75;

    private const double Headroom = 1.15;

    private const double SmoothInterval = 1.0 / 75.0;

    private const double HeldInterval = 1.0 / 150.0;

    private const double CalmInterval = 1.0 / 32.0;

    private const double StepSlack = 0.15;

    private const double LongestStep = 0.1;

    private const double PhaseGain = 0.1;

    private const int CostWindow = 15;

    private const int DetailWindow = 3;

    private static readonly TimeSpan StopCheck = TimeSpan.FromMilliseconds(200);

    // Only Windows can show a frame without drawing the whole window again. Slow turning looks just as smooth at half the rate.
    private readonly bool _everyFrame = Voidstrap.Utility.Platform.IsWindows;

    private readonly Dispatcher _dispatcher;

    private readonly DispatcherPriority _priority;

    private readonly DrawingVisual _visual;

    private readonly AvatarMotion _motion;

    private readonly Action _shown;

    private readonly Action<Exception> _failed;

    private readonly Lock _gate = new();

    private readonly AutoResetEvent _go = new(false);

    private readonly SemaphoreSlim _free = new(2);

    private readonly AvatarClock _clock = new();

    private readonly double[] _costs = new double[CostWindow];

    private readonly int[][] _frames = [[], []];

    private Setup? _setup;

    private Size _area;

    private int _pixelWidth;

    private int _pixelHeight;

    private AvatarTexture? _backdrop;

    private bool _active;

    private bool _calm;

    private bool _held;

    private volatile bool _stopped;

    private Job _job;

    private double _time;

    private double _animationTime;

    private int _cadence = 1;

    private double _detail = 1.0;

    private double _detailVote = 1.0;

    private int _costCount;

    private int _windows;

    private WriteableBitmap? _bitmap;

    private Size _drawnArea;

    private Setup? _shownSetup;

    public AvatarPump(Dispatcher dispatcher, DispatcherPriority priority, DrawingVisual visual, AvatarMotion motion, Action shown, Action<Exception> failed)
    {
        _dispatcher = dispatcher;
        _priority = priority;
        _visual = visual;
        _motion = motion;
        _shown = shown;
        _failed = failed;
        new Thread(Draw) { IsBackground = true, Name = "Avatar preview drawing" }.Start();
    }

    public int FramesShown { get; private set; }

    public void Resize(Size area, int pixelWidth, int pixelHeight)
    {
        lock (_gate)
        {
            double scale = Math.Min(1.0, FrameLimit / (double)Math.Max(Math.Max(pixelWidth, pixelHeight), 1));
            _area = area;
            _pixelWidth = (int)Math.Round(pixelWidth * scale);
            _pixelHeight = (int)Math.Round(pixelHeight * scale);
        }
        Wake();
    }

    public void Use(AvatarScene scene, AvatarRenderer renderer)
    {
        lock (_gate)
            _setup = new Setup(scene, renderer);
        Wake();
    }

    public void SetBackdrop(AvatarTexture? backdrop)
    {
        lock (_gate)
            _backdrop = backdrop;
        Wake();
    }

    public void SetActive(bool active, bool calm)
    {
        lock (_gate)
        {
            _active = active;
            _calm = calm;
        }
        Wake();
    }

    public void SetHeld(bool held)
    {
        lock (_gate)
            _held = held;
        Wake();
    }

    public void Wake() => _go.Set();

    public void Stop()
    {
        _stopped = true;
        _bitmap = null;
        Wake();
    }

    private void Draw()
    {
        int buffer = 0;
        try
        {
            while (!_stopped)
            {
                if (!_free.Wait(StopCheck))
                    continue;
                double due = Plan();
                if (due <= 0.0)
                {
                    _free.Release();
                    _go.WaitOne();
                    _time = 0.0;
                    continue;
                }
                Job job = _job;
                int size = job.Width * job.Height;
                if (_frames[buffer].Length != size)
                    _frames[buffer] = new int[size];
                int[] frame = _frames[buffer];
                buffer ^= 1;
                long started = Stopwatch.GetTimestamp();
                job.Setup!.Renderer.Render(frame, job.Width, job.Height, job.Camera, job.Time, job.Elapsed, job.Backdrop);
                Adapt(Stopwatch.GetElapsedTime(started).TotalSeconds);
                double reached = _clock.WaitUntil(due);
                double late = reached - due;
                _time = Math.Abs(late) > _clock.Period * 0.5 ? reached : due + late * PhaseGain;
                _dispatcher.BeginInvoke(_priority, () => Present(job, frame));
            }
        }
        catch (Exception ex)
        {
            _failed(ex);
        }
    }

    private double Plan()
    {
        lock (_gate)
        {
            if (_stopped || _setup == null || !_active || _pixelWidth <= 0 || _pixelHeight <= 0 || Settled(_setup))
                return 0.0;
            _clock.Update();
            double period = _clock.Period;
            double now = AvatarClock.Now();
            if (_time <= 0.0)
                _time = now;
            double shortest = _held ? HeldInterval : _calm || !_everyFrame && !_motion.Steered ? CalmInterval : SmoothInterval;
            double due = _time + Math.Max(_cadence, Steps(shortest, period)) * period;
            if (due < now)
                due += Math.Ceiling((now - due) / period) * period;
            double elapsed = Math.Min(due - _time, LongestStep);
            _animationTime += elapsed;
            AvatarCamera camera = _motion.Advance(elapsed, _setup.Scene, _pixelHeight / (double)_pixelWidth, _backdrop != null);
            _job = new Job(_setup, camera, _backdrop, _area, _pixelWidth, _pixelHeight, Math.Max(1, (int)Math.Round(_pixelWidth * _detail)), Math.Max(1, (int)Math.Round(_pixelHeight * _detail)), _animationTime, elapsed);
            return due;
        }
    }

    private static int Steps(double interval, double period) => Math.Max(1, (int)Math.Ceiling(interval / period - StepSlack));

    private bool Settled(Setup setup) =>
        !_motion.Moving
        && !setup.Animated
        && ReferenceEquals(_job.Setup, setup)
        && ReferenceEquals(_job.Backdrop, _backdrop)
        && _job.PixelWidth == _pixelWidth
        && _job.PixelHeight == _pixelHeight;

    private void Present(Job job, int[] frame)
    {
        try
        {
            if (_stopped)
                return;
            bool fresh = _bitmap == null || _bitmap.PixelWidth != job.Width || _bitmap.PixelHeight != job.Height;
            if (_bitmap == null || fresh)
                _bitmap = new WriteableBitmap(job.Width, job.Height, 96.0, 96.0, PixelFormats.Pbgra32, null);
            _bitmap.WritePixels(new Int32Rect(0, 0, job.Width, job.Height), frame, job.Width * 4, 0);
            if (fresh || _drawnArea != job.Area)
            {
                using DrawingContext context = _visual.RenderOpen();
                context.DrawImage(_bitmap, new Rect(job.Area));
                _drawnArea = job.Area;
            }
            FramesShown++;
            if (ReferenceEquals(_shownSetup, job.Setup))
                return;
            _shownSetup = job.Setup;
            _shown();
        }
        catch (Exception ex)
        {
            _stopped = true;
            _failed(ex);
        }
        finally
        {
            _free.Release();
        }
    }

    private void Adapt(double cost)
    {
        _costs[_costCount] = cost;
        if (++_costCount < CostWindow)
            return;
        _costCount = 0;
        Array.Sort(_costs);
        cost = _costs[CostWindow / 2] * Headroom;
        double period = _clock.Period;
        int needed = Math.Max(1, (int)Math.Ceiling(cost / period));
        if (needed > _cadence || cost * Headroom < (_cadence - 1) * period)
            _cadence = needed;
        if (++_windows % DetailWindow != 0)
            return;
        double full = cost / (_detail * _detail);
        double slot = period * Steps(SmoothInterval, period);
        double wanted = Math.Sqrt(slot / full);
        if (wanted < MinDetail)
            wanted = Math.Sqrt(slot * 2.0 / full);
        wanted = Math.Clamp(Math.Floor(wanted * 20.0) / 20.0, MinDetail, 1.0);
        if (Math.Abs(wanted - _detail) > 0.06 && Math.Abs(wanted - _detailVote) < 0.06)
            _detail = wanted;
        _detailVote = wanted;
    }

    private sealed record Setup(AvatarScene Scene, AvatarRenderer Renderer)
    {
        public bool Animated { get; } = Scene.Rig?.Animation != null || Scene.Effects.Count > 0;
    }

    private readonly record struct Job(Setup? Setup, AvatarCamera Camera, AvatarTexture? Backdrop, Size Area, int PixelWidth, int PixelHeight, int Width, int Height, double Time, double Elapsed);
}
