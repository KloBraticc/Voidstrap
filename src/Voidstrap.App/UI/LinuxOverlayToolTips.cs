using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;

namespace Voidstrap.UI;

internal static class LinuxOverlayToolTips
{
    private static readonly ConditionalWeakTable<Window, State> States = new();

    private static bool _installed;

    internal static void Attach(Window window)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || window is TipWindow)
            return;
        if (!_installed)
        {
            _installed = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent, new ToolTipEventHandler(OnOpening));
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipClosingEvent, new ToolTipEventHandler(OnClosing));
        }
        if (!States.TryGetValue(window, out _))
            States.Add(window, new State(window));
    }

    private static void OnOpening(object sender, ToolTipEventArgs e)
    {
        if (!e.Handled && sender is FrameworkElement target && Window.GetWindow(target) is Window owner
            && States.TryGetValue(owner, out State? state))
            state.Show(target, e);
    }

    private static void OnClosing(object sender, ToolTipEventArgs e)
    {
        if (sender is FrameworkElement target && Window.GetWindow(target) is Window owner
            && States.TryGetValue(owner, out State? state))
            state.Hide();
    }

    internal static void CloseAll()
    {
        foreach (var entry in States)
            entry.Value.Hide();
    }

    private sealed class TipWindow : Window
    {
        private static readonly Duration FadeDuration = new(TimeSpan.FromMilliseconds(120));
        private static readonly Duration MotionDuration = new(TimeSpan.FromMilliseconds(180));
        private static readonly CubicEase EntranceEase = CreateEase();

        internal readonly TextBlock Label = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        internal readonly Border Face;
        private readonly ScaleTransform _scale = new(0.97, 0.97);
        private readonly TranslateTransform _slide = new(0, -4);

        internal TipWindow()
        {
            Title = "Voidstrap tooltip";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Focusable = false;
            IsHitTestVisible = false;
            SizeToContent = SizeToContent.Manual;
            SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
            Label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            TransformGroup transform = new();
            transform.Children.Add(_scale);
            transform.Children.Add(_slide);
            Face = new Border
            {
                Padding = new Thickness(10, 6, 10, 6),
                BorderThickness = new Thickness(1),
                RenderTransformOrigin = new Point(0.5, 0),
                RenderTransform = transform,
                Child = Label
            };
            Face.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorSecondaryBrush");
            Face.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
            Content = Face;
            PortableOverlay.Prepare(this);
            SourceInitialized += (_, _) => LinuxWindowInterop.TrySetClickThrough(PortableOverlay.Handle(this));
            Closed += (_, _) => PortableOverlay.Release(this);
        }

        internal void PlayEntrance()
        {
            StopEntrance();
            if (!SystemParameters.ClientAreaAnimation)
            {
                Face.Opacity = 1;
                _scale.ScaleX = 1;
                _scale.ScaleY = 1;
                _slide.Y = 0;
                return;
            }

            Wpf.Ui.Animations.RenderReady.Hold(this, MotionDuration.TimeSpan);
            Face.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, FadeDuration) { EasingFunction = EntranceEase });
            _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4, 0, MotionDuration) { EasingFunction = EntranceEase });
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1, MotionDuration) { EasingFunction = EntranceEase });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1, MotionDuration) { EasingFunction = EntranceEase });
        }

        internal void StopEntrance()
        {
            Face.BeginAnimation(OpacityProperty, null);
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }

        private static CubicEase CreateEase()
        {
            CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }
    }

    private sealed class State
    {
        private readonly Window _owner;
        private readonly DispatcherTimer _duration;
        private FrameworkElement? _target;
        private TipWindow? _tip;

        internal State(Window owner)
        {
            _owner = owner;
            _duration = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher);
            _duration.Tick += OnDuration;
            owner.PreviewMouseDown += OnMouseDown;
            owner.PreviewMouseWheel += OnMouseWheel;
            owner.IsVisibleChanged += OnVisibleChanged;
            owner.LocationChanged += OnLocationChanged;
            owner.Closed += OnClosed;
        }

        internal void Show(FrameworkElement target, ToolTipEventArgs e)
        {
            if (!_owner.IsVisible || _owner.Dispatcher.HasShutdownStarted || _owner.Dispatcher.HasShutdownFinished)
                return;
            object content = ToolTipService.GetToolTip(target);
            if (content is ToolTip tooltip)
                content = tooltip.Content;
            if (content is not string text || string.IsNullOrWhiteSpace(text))
                return;
            e.Handled = true;
            DetachTarget();
            try
            {
                _tip ??= new TipWindow();
                _tip.FontFamily = _owner.FontFamily;
                _tip.Label.Text = text;
                RobloxWindowRect game = RobloxWindowTracker.Current;
                double maximumWidth = game.Valid ? Math.Min(320, Math.Max(1, game.Width - 12)) : 320;
                _tip.Face.MaxWidth = maximumWidth;
                _tip.Face.Measure(new Size(maximumWidth, double.PositiveInfinity));
                Size size = _tip.Face.DesiredSize;
                Point point = target.TransformToAncestor(_owner).Transform(new Point(target.ActualWidth / 2, 0));
                if (LinuxWindowInterop.TryGetWindowGeometry(PortableOverlay.Handle(_owner), out int ownerLeft, out int ownerTop, out _, out _))
                {
                    point.Offset(ownerLeft, ownerTop);
                    if (_owner is Elements.Overlay.SessionDock)
                        point.Y = ownerTop;
                }
                else
                    point = target.PointToScreen(new Point(target.ActualWidth / 2, 0));
                double left = point.X - size.Width / 2;
                double top = point.Y - size.Height - 6;
                if (game.Valid)
                {
                    left = Math.Clamp(left, game.Left + 6, Math.Max(game.Left + 6, game.Left + game.Width - size.Width - 6));
                    if (top < game.Top + 6)
                        top = Math.Min(game.Top + game.Height - size.Height - 6, point.Y + target.ActualHeight + 6);
                }
                PortableOverlay.Place(_tip, left, top, Math.Ceiling(size.Width), Math.Ceiling(size.Height));
                _tip.PlayEntrance();
                nint handle = PortableOverlay.Handle(_tip);
                LinuxWindowInterop.TrySetClickThrough(handle);
                LinuxWindowInterop.TrySetRoundedCorners(handle, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 6);
                _target = target;
                target.MouseLeave += OnTargetLeave;
                _duration.Interval = TimeSpan.FromMilliseconds(Math.Clamp(ToolTipService.GetShowDuration(target), 100, 10000));
                _duration.Start();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                Hide();
                App.Logger?.WriteLine("LinuxOverlayToolTips", "The hover label could not be shown: " + ex.Message);
            }
        }

        private void DetachTarget()
        {
            _duration.Stop();
            if (_target is not null)
                _target.MouseLeave -= OnTargetLeave;
            _target = null;
            _tip?.StopEntrance();
        }

        internal void Hide()
        {
            DetachTarget();
            if (_tip?.IsVisible is true)
                _tip.Hide();
        }

        private void OnTargetLeave(object sender, MouseEventArgs e) => Hide();
        private void OnDuration(object? sender, EventArgs e) => Hide();
        private void OnMouseDown(object sender, MouseButtonEventArgs e) => Hide();
        private void OnMouseWheel(object sender, MouseWheelEventArgs e) => Hide();
        private void OnLocationChanged(object? sender, EventArgs e) => Hide();
        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is not true)
                Hide();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            Hide();
            _tip?.Close();
            _duration.Tick -= OnDuration;
            _owner.PreviewMouseDown -= OnMouseDown;
            _owner.PreviewMouseWheel -= OnMouseWheel;
            _owner.IsVisibleChanged -= OnVisibleChanged;
            _owner.LocationChanged -= OnLocationChanged;
            _owner.Closed -= OnClosed;
            States.Remove(_owner);
        }
    }
}
