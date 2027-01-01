using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Voidstrap.UI.Elements.Controls
{
    public partial class AvatarPreviewControl : UserControl
    {
        private const double YawPerPixel = 0.6;

        private const double PitchPerPixel = 0.4;

        private static readonly TimeSpan SnapshotDelay = TimeSpan.FromMilliseconds(800);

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
            new PropertyMetadata(false, OnIsLoadingChanged)
        );

        public static readonly DependencyProperty SnapshotPathProperty = DependencyProperty.Register(
            nameof(SnapshotPath),
            typeof(string),
            typeof(AvatarPreviewControl),
            new PropertyMetadata(null, OnSnapshotPathChanged)
        );

        private Point _lastMouse;

        private bool _orbiting;

        private bool _panning;

        private bool _live;

        private bool _failed;

        private int _snapshotVersion;

        private Window? _window;

        private ScrollViewer? _scroller;

        public AvatarPreviewControl()
        {
            InitializeComponent();
            Stage.Shown += OnStageShown;
            Stage.Failed += OnStageFailed;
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

        public string? SnapshotPath
        {
            get => (string?)GetValue(SnapshotPathProperty);
            set => SetValue(SnapshotPathProperty, value);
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

        private static void OnIsLoadingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is AvatarPreviewControl control)
                control.UpdateLayers();
        }

        private static void OnSnapshotPathChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is AvatarPreviewControl control)
                control.ShowSnapshot();
        }

        private void ApplyScene(bool resetView)
        {
            AvatarScene? scene = Scene;
            _failed = false;
            if (scene != null && resetView)
                Stage.Motion.Place(scene.Yaw);
            if (scene == null)
                _live = false;
            if (IsLoaded)
                Stage.Show(scene);
            UpdateLayers();
        }

        private void ShowSnapshot()
        {
            _snapshotVersion++;
            SnapshotView.Source = _live ? null : AvatarSnapshot.Read(SnapshotPath);
            UpdateLayers();
        }

        private void UpdateLayers()
        {
            bool picture = !_live && !_failed && SnapshotView.Source != null;
            bool solid = _live || picture;
            SnapshotView.Visibility = picture ? Visibility.Visible : Visibility.Collapsed;
            FlatHost.Visibility = solid ? Visibility.Collapsed : Visibility.Visible;
            ResetButton.Visibility = RotateButton.Visibility = solid ? Visibility.Visible : Visibility.Collapsed;
            LoadingRing.Visibility = IsLoading && !picture ? Visibility.Visible : Visibility.Collapsed;
            Cursor = solid ? Cursors.SizeAll : null;
        }

        private void OnStageShown(object? sender, EventArgs e)
        {
            _live = true;
            UpdateLayers();
            SnapshotView.Source = null;
            _ = KeepSnapshotAsync();
        }

        private void OnStageFailed(object? sender, string message)
        {
            const string LOG_IDENT = "AvatarPreviewControl::OnStageFailed";
            App.Logger?.WriteWarning(LOG_IDENT, "The 3D avatar could not be drawn: " + message);
            _live = false;
            _failed = true;
            Stage.Stop();
            UpdateLayers();
        }

        private async Task KeepSnapshotAsync()
        {
            int version = ++_snapshotVersion;
            await Task.Delay(SnapshotDelay);
            if (version == _snapshotVersion && _live && SnapshotPath is { Length: > 0 } path)
                await Stage.SaveSnapshotAsync(path);
        }

        private void ApplyBackdrop()
        {
            const string LOG_IDENT = "AvatarPreviewControl::ApplyBackdrop";
            AvatarTexture? backdrop = null;
            try
            {
                if (BackgroundImage is BitmapSource image && AvatarTexture.Read(image) is (byte[] pixels, int width, int height))
                    backdrop = AvatarTexture.Create(pixels, width, height);
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The 3D background could not be shown: " + ex.Message);
            }
            Stage.SetBackdrop(backdrop);
            if (_live)
                _ = KeepSnapshotAsync();
        }

        private void UpdateActivity()
        {
            bool shown = IsLoaded && IsVisible && _window is { WindowState: not System.Windows.WindowState.Minimized } && IsInView();
            Stage.SetActive(shown, _window is { IsActive: false } || LinuxUiPerformance.ReducedMotion);
        }

        private bool IsInView() =>
            _scroller == null
            || !_scroller.IsAncestorOf(this)
            || TransformToAncestor(_scroller).TransformBounds(new Rect(RenderSize)).IntersectsWith(new Rect(_scroller.RenderSize));

        private void OnWindowChanged(object? sender, EventArgs e) => UpdateActivity();

        private void OnScrolled(object sender, ScrollChangedEventArgs e) => UpdateActivity();

        private void OnRotateClick(object sender, RoutedEventArgs e)
        {
            Stage.Motion.AutoRotate = !Stage.Motion.AutoRotate;
            RotateButton.Icon = Stage.Motion.AutoRotate ? Wpf.Ui.Common.SymbolRegular.Pause24 : Wpf.Ui.Common.SymbolRegular.Play24;
            Stage.Wake();
        }

        private void OnPreviewLoaded(object sender, RoutedEventArgs e)
        {
            DetachWindow();
            _window = Window.GetWindow(this);
            if (_window != null)
            {
                _window.StateChanged += OnWindowChanged;
                _window.Activated += OnWindowChanged;
                _window.Deactivated += OnWindowChanged;
            }
            for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent != null && _scroller == null; parent = VisualTreeHelper.GetParent(parent))
                _scroller = parent as ScrollViewer;
            if (_scroller != null)
                _scroller.ScrollChanged += OnScrolled;
            if (SnapshotView.Source == null)
                ShowSnapshot();
            if (Scene != null)
                ApplyScene(false);
            UpdateActivity();
        }

        private void OnPreviewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateActivity();

        private void OnPreviewUnloaded(object sender, RoutedEventArgs e)
        {
            DetachWindow();
            _snapshotVersion++;
            _live = false;
            Stage.Stop();
            UpdateLayers();
        }

        private void DetachWindow()
        {
            if (_scroller != null)
                _scroller.ScrollChanged -= OnScrolled;
            _scroller = null;
            if (_window == null)
                return;
            _window.StateChanged -= OnWindowChanged;
            _window.Activated -= OnWindowChanged;
            _window.Deactivated -= OnWindowChanged;
            _window = null;
        }

        private void OnPreviewDown(object sender, MouseButtonEventArgs e)
        {
            if (Scene == null || _orbiting || _panning || e.OriginalSource is DependencyObject source && IsInsideButton(source))
                return;
            _lastMouse = e.GetPosition(this);
            bool pan = e.ChangedButton == MouseButton.Right || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (!CaptureMouse())
                return;
            _panning = pan;
            _orbiting = !pan;
            Stage.Motion.Hold();
            Stage.SetHeld(true);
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
                Stage.Motion.Shift(-dx, dy, ActualHeight, scene);
            else
                Stage.Motion.Turn(-dx * YawPerPixel, dy * PitchPerPixel);
            Stage.Wake();
        }

        private void OnPreviewUp(object sender, MouseButtonEventArgs e)
        {
            if (_orbiting || _panning)
                ReleaseMouseCapture();
        }

        private void OnPreviewLostCapture(object sender, MouseEventArgs e)
        {
            _orbiting = false;
            _panning = false;
            Stage.Motion.Release();
            Stage.SetHeld(false);
        }

        private void OnPreviewWheel(object sender, MouseWheelEventArgs e)
        {
            if (Scene == null)
                return;
            Stage.Motion.Zoom(e.Delta > 0 ? 0.9 : 1.1);
            Stage.Wake();
            e.Handled = true;
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            if (Scene is not AvatarScene scene)
                return;
            Stage.Motion.Recenter(scene.Yaw);
            Stage.Wake();
        }
    }
}
