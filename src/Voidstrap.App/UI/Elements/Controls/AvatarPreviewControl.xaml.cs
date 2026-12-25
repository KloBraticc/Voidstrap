using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Voidstrap.UI.Elements.Controls
{
    public partial class AvatarPreviewControl : UserControl
    {
        private const double DefaultPitch = 6.0;

        private const double DefaultZoom = 1.0;

        private const double MinZoom = 0.3;

        private const double MaxZoom = 1.5;

        private const double FieldOfView = 30.0;

        private const int FrameLimit = 900;

        private const double FrameBudget = 24.0;

        private const double MinDetail = 0.75;

        private const int WarmupFrames = 4;

        private const double RotateDegreesPerSecond = 14.0;

        private static readonly TimeSpan RotateInterval = TimeSpan.FromMilliseconds(30);

        private static readonly TimeSpan RotateResumeDelay = TimeSpan.FromSeconds(2.5);

        public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(
            nameof(Scene),
            typeof(AvatarScene),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(null, OnSceneChanged)
        );

        public static readonly DependencyProperty ImageUrlProperty = DependencyProperty.Register(
            nameof(ImageUrl),
            typeof(string),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(null)
        );

        public static readonly DependencyProperty BackgroundUrlProperty = DependencyProperty.Register(
            nameof(BackgroundUrl),
            typeof(string),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(null)
        );

        public static readonly DependencyProperty BackgroundImageProperty = DependencyProperty.Register(
            nameof(BackgroundImage),
            typeof(ImageSource),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(null, OnBackgroundImageChanged)
        );

        public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
            nameof(IsLoading),
            typeof(bool),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(false)
        );

        private double _yaw;

        private double _pitch = DefaultPitch;

        private double _zoom = DefaultZoom;

        private Vector3D _pan;

        private Point _lastMouse;

        private bool _orbiting;

        private bool _panning;

        private AvatarRenderer? _renderer;

        private AvatarTexture? _backdrop;

        private AvatarCamera _camera;

        private WriteableBitmap? _bitmap;

        private int[] _frame = [];

        private bool _renderPending;

        private bool _renderRequested;

        private double _detail = 1.0;

        private double _frameCost;

        private int _framesDrawn;

        private DispatcherTimer? _rotateTimer;

        private bool _autoRotate = true;

        private DateTime _lastInteraction = DateTime.MinValue;

        private DateTime _lastRotateTick;

        private double _animationTime;

        private double _renderedTime;

        public AvatarPreviewControl()
        {
            InitializeComponent();
        }

        public AvatarScene? Scene
        {
            get => (AvatarScene?)GetValue(SceneProperty);
            set => SetValue(SceneProperty, value);
        }

        public string? ImageUrl
        {
            get => (string?)GetValue(ImageUrlProperty);
            set => SetValue(ImageUrlProperty, value);
        }

        public string? BackgroundUrl
        {
            get => (string?)GetValue(BackgroundUrlProperty);
            set => SetValue(BackgroundUrlProperty, value);
        }

        public ImageSource? BackgroundImage
        {
            get => (ImageSource?)GetValue(BackgroundImageProperty);
            set => SetValue(BackgroundImageProperty, value);
        }

        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        private static void OnSceneChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is AvatarPreviewControl control)
                control.ApplyScene(e.OldValue == null);
        }

        private static void OnBackgroundImageChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is AvatarPreviewControl control)
                control.ApplyBackdrop();
        }

        private void ApplyScene(bool resetView)
        {
            const string LOG_IDENT = "AvatarPreviewControl::ApplyScene";
            AvatarScene? scene = Scene;
            _renderer = null;
            try
            {
                if (scene != null)
                    _renderer = new AvatarRenderer(scene);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The 3D avatar could not be shown: " + ex.Message);
            }
            ShowControls(_renderer != null);
            UpdateRotateTimer();
            if (scene == null || _renderer == null)
                return;
            if (resetView)
                ResetView(scene);
            UpdateCamera(scene);
        }

        private void ShowControls(bool show)
        {
            Visibility visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ResetButton.Visibility = visibility;
            RotateButton.Visibility = visibility;
            Cursor = show ? Cursors.SizeAll : null;
            if (show)
                return;
            SceneView.Visibility = Visibility.Collapsed;
            FlatHost.Visibility = Visibility.Visible;
        }

        private void ResetView(AvatarScene scene)
        {
            _yaw = scene.Yaw;
            _pitch = DefaultPitch;
            _zoom = DefaultZoom;
            _pan = default;
        }

        private void ApplyBackdrop()
        {
            const string LOG_IDENT = "AvatarPreviewControl::ApplyBackdrop";
            _backdrop = null;
            try
            {
                if (BackgroundImage is BitmapSource image && AvatarTexture.Read(image) is (byte[] pixels, int width, int height))
                    _backdrop = AvatarTexture.Create(pixels, width, height);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The 3D background could not be shown: " + ex.Message);
            }
            if (Scene is AvatarScene current)
                UpdateCamera(current);
        }

        private void RequestRender()
        {
            if (_renderer == null || !IsLoaded || !IsVisible)
                return;
            _renderRequested = true;
            if (_renderPending)
                return;
            _renderPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RenderFrame));
        }

        private async void RenderFrame()
        {
            const string LOG_IDENT = "AvatarPreviewControl::RenderFrame";
            AvatarRenderer? renderer = _renderer;
            try
            {
                _renderRequested = false;
                if (renderer == null || !IsLoaded)
                    return;
                DpiScale dpi = VisualTreeHelper.GetDpi(this);
                double pixelWidth = ActualWidth * dpi.DpiScaleX;
                double pixelHeight = ActualHeight * dpi.DpiScaleY;
                double scale = Math.Min(1.0, FrameLimit / Math.Max(Math.Max(pixelWidth, pixelHeight), 1.0)) * _detail;
                int width = (int)Math.Round(pixelWidth * scale);
                int height = (int)Math.Round(pixelHeight * scale);
                if (width <= 0 || height <= 0)
                    return;
                if (_frame.Length != width * height)
                    _frame = new int[width * height];
                int[] frame = _frame;
                AvatarCamera camera = _camera;
                AvatarTexture? backdrop = _backdrop;
                double time = _animationTime;
                double elapsed = Math.Clamp(time - _renderedTime, 0.0, 0.25);
                _renderedTime = time;
                double cost = await Task.Run(() =>
                {
                    long started = Stopwatch.GetTimestamp();
                    renderer.Render(frame, width, height, camera, time, elapsed, backdrop);
                    return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                });
                if (!ReferenceEquals(renderer, _renderer) || !IsLoaded)
                    return;
                if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
                {
                    _bitmap = new WriteableBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32, null);
                    SceneView.Source = _bitmap;
                }
                _bitmap.WritePixels(new Int32Rect(0, 0, width, height), frame, width * 4, 0);
                SceneView.Visibility = Visibility.Visible;
                FlatHost.Visibility = Visibility.Collapsed;
                AdaptDetail(cost);
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(renderer, _renderer))
                {
                    App.Logger?.WriteLine(LOG_IDENT, "The 3D avatar could not be drawn: " + ex.Message);
                    _renderer = null;
                    StopRotateTimer();
                    ShowControls(false);
                }
            }
            finally
            {
                _renderPending = false;
                if (_renderRequested)
                    RequestRender();
            }
        }

        private void AdaptDetail(double cost)
        {
            if (++_framesDrawn <= WarmupFrames)
                return;
            _frameCost = _frameCost <= 0.0 ? cost : _frameCost * 0.9 + cost * 0.1;
            if (_framesDrawn % 15 != 0 || _frameCost <= FrameBudget || _detail <= MinDetail)
                return;
            _detail = Math.Max(MinDetail, _detail * Math.Clamp(Math.Sqrt(FrameBudget / _frameCost), 0.7, 0.95));
            _frameCost = 0.0;
        }

        private void UpdateRotateTimer()
        {
            bool run = (_autoRotate || Moves(Scene)) && IsLoaded && IsVisible && _renderer != null;
            if (run && _rotateTimer == null)
            {
                _lastRotateTick = DateTime.UtcNow;
                _rotateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RotateInterval };
                _rotateTimer.Tick += OnRotateTick;
                _rotateTimer.Start();
            }
            else if (!run)
                StopRotateTimer();
        }

        private static bool Moves(AvatarScene? scene) => scene != null && (scene.Rig?.Animation != null || scene.Effects.Count > 0);

        private void StopRotateTimer()
        {
            if (_rotateTimer == null)
                return;
            _rotateTimer.Stop();
            _rotateTimer.Tick -= OnRotateTick;
            _rotateTimer = null;
        }

        private void OnRotateTick(object? sender, EventArgs e)
        {
            if (_renderPending || Scene is not AvatarScene scene)
                return;
            DateTime now = DateTime.UtcNow;
            double elapsed = Math.Min((now - _lastRotateTick).TotalSeconds, 0.25);
            _lastRotateTick = now;
            if (Window.GetWindow(this) is { WindowState: System.Windows.WindowState.Minimized })
                return;
            _animationTime += elapsed;
            if (_autoRotate && !_orbiting && !_panning && now - _lastInteraction >= RotateResumeDelay)
            {
                _yaw = (_yaw + RotateDegreesPerSecond * elapsed) % 360.0;
                UpdateCamera(scene);
            }
            else if (Moves(scene))
            {
                RequestRender();
            }
        }

        private void OnRotateClick(object sender, RoutedEventArgs e)
        {
            _autoRotate = !_autoRotate;
            RotateButton.Icon = _autoRotate ? Wpf.Ui.Common.SymbolRegular.Pause24 : Wpf.Ui.Common.SymbolRegular.Play24;
            UpdateRotateTimer();
        }

        private void OnPreviewLoaded(object sender, RoutedEventArgs e)
        {
            if (Scene != null && _renderer == null)
                ApplyScene(false);
            UpdateRotateTimer();
            RequestRender();
        }

        private void OnPreviewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateRotateTimer();
            RequestRender();
        }

        private void OnPreviewUnloaded(object sender, RoutedEventArgs e)
        {
            StopRotateTimer();
            _renderer = null;
            _bitmap = null;
            _frame = [];
            SceneView.Source = null;
        }

        private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (Scene is AvatarScene scene)
                UpdateCamera(scene);
        }

        private static (Point3D Center, double Radius) Measure(AvatarScene scene)
        {
            Rect3D bounds = scene.Bounds;
            Point3D center = new(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
            double radius = Math.Max(0.5 * Math.Sqrt(bounds.SizeX * bounds.SizeX + bounds.SizeY * bounds.SizeY + bounds.SizeZ * bounds.SizeZ), 0.01);
            return (center, radius);
        }

        private void UpdateCamera(AvatarScene scene)
        {
            (Point3D center, double radius) = Measure(scene);
            double maxPitch = _backdrop != null ? 28.0 : 60.0;
            double minPitch = _backdrop != null ? -18.0 : -35.0;
            _pitch = Math.Clamp(_pitch, minPitch, maxPitch);
            double maxPan = radius * 1.4;
            if (_pan.Length > maxPan)
                _pan *= maxPan / _pan.Length;
            double tanX = Math.Tan(FieldOfView * Math.PI / 360.0);
            double tanY = tanX * (ActualWidth > 1.0 && ActualHeight > 1.0 ? ActualHeight / ActualWidth : 1.25);
            double halfWidth = Math.Max(0.5 * Math.Sqrt(scene.Bounds.SizeX * scene.Bounds.SizeX + scene.Bounds.SizeZ * scene.Bounds.SizeZ), 0.01);
            double halfHeight = Math.Max(0.5 * scene.Bounds.SizeY, 0.01);
            double distance = (Math.Max(halfHeight / tanY, halfWidth / tanX) * 1.12 + halfWidth) * _zoom;
            double yaw = _yaw * Math.PI / 180.0;
            double pitch = _pitch * Math.PI / 180.0;
            Vector3D offset = new(Math.Sin(yaw) * Math.Cos(pitch) * distance, Math.Sin(pitch) * distance, Math.Cos(yaw) * Math.Cos(pitch) * distance);
            Point3D position = center + _pan + offset;
            _camera = new AvatarCamera(
                new Vector3((float)position.X, (float)position.Y, (float)position.Z),
                new Vector3((float)-offset.X, (float)-offset.Y, (float)-offset.Z),
                (float)FieldOfView
            );
            RequestRender();
        }

        private void OnPreviewDown(object sender, MouseButtonEventArgs e)
        {
            if (Scene == null || _orbiting || _panning || e.OriginalSource is DependencyObject source && IsInsideButton(source))
                return;
            _lastMouse = e.GetPosition(this);
            _lastInteraction = DateTime.UtcNow;
            bool pan = e.ChangedButton == MouseButton.Right || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!CaptureMouse())
                return;
            _panning = pan;
            _orbiting = !pan;
            e.Handled = true;
        }

        private bool IsInsideButton(DependencyObject source)
        {
            for (DependencyObject? current = source; current != null && !ReferenceEquals(current, this); current = current is Visual ? VisualTreeHelper.GetParent(current) : null)
                if (ReferenceEquals(current, ResetButton) || ReferenceEquals(current, RotateButton))
                    return true;
            return false;
        }

        private void OnPreviewMove(object sender, MouseEventArgs e)
        {
            if (!_orbiting && !_panning || Scene is not AvatarScene scene)
                return;
            Point position = e.GetPosition(this);
            double dx = position.X - _lastMouse.X;
            double dy = position.Y - _lastMouse.Y;
            _lastMouse = position;
            if (_panning)
            {
                double radius = Measure(scene).Radius;
                double step = radius * 2.4 * _zoom / Math.Max(ActualHeight, 1.0);
                double yaw = _yaw * Math.PI / 180.0;
                Vector3D right = new(Math.Cos(yaw), 0, -Math.Sin(yaw));
                _pan += right * (-dx * step) + new Vector3D(0, dy * step, 0);
            }
            else
            {
                _yaw -= dx * 0.6;
                _pitch += dy * 0.4;
            }
            UpdateCamera(scene);
        }

        private void OnPreviewUp(object sender, MouseButtonEventArgs e)
        {
            _lastInteraction = DateTime.UtcNow;
            if (_orbiting || _panning)
                ReleaseMouseCapture();
        }

        private void OnPreviewLostCapture(object sender, MouseEventArgs e)
        {
            _orbiting = false;
            _panning = false;
        }

        private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
        {
            if (Scene is not AvatarScene scene)
                return;
            _lastInteraction = DateTime.UtcNow;
            _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 0.9 : 1.1), MinZoom, MaxZoom);
            UpdateCamera(scene);
            e.Handled = true;
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            if (Scene is not AvatarScene scene)
                return;
            ResetView(scene);
            UpdateCamera(scene);
        }
    }
}
