using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Voidstrap.UI;
using Wpf.Ui.Animations;

namespace Voidstrap.Integrations.Overlays;

internal sealed partial class MusicIslandView
{
    internal const double PullRoom = 36;
    private const double PullReach = 22;
    private const double PullThreshold = 3;
    private const double PressedScale = 0.97;
    private const double MaxStretch = 0.06;
    private const double AppearScale = 0.6;
    private const double LeaveScale = 0.85;

    private static readonly TimeSpan MorphTime = TimeSpan.FromMilliseconds(560);
    private static readonly TimeSpan PressTime = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(180);

    private readonly ScaleTransform _motionScale = new();
    private readonly TranslateTransform _pull = new();
    private readonly ScaleTransform _coverScale = new();
    private readonly ScaleTransform _musicButtonScale = new();
    private readonly DispatcherTimer _motionTimer = new(DispatcherPriority.Input);
    private Point? _pressAt;
    private bool _dragging;
    private DateTime _motionEnd;

    public event Action? PillClicked;

    public event Action? MovingChanged;

    public bool IsMoving { get; private set; }

    public bool IsLeaving { get; private set; }

    private bool MotionEnabled =>
        _settings.Animations
        && !RenderReady.ReducedMotion
        && (!Voidstrap.Utility.Platform.IsWindows || SystemParameters.ClientAreaAnimation);

    public void Appear()
    {
        bool resumed = IsLeaving;
        IsLeaving = false;
        Visibility = Visibility.Visible;
        if (!MotionEnabled)
        {
            ResetMotion();
            return;
        }
        UpdateMotionOrigin();
        Spring(_motionScale, ScaleTransform.ScaleXProperty, 1, MorphTime, resumed ? null : AppearScale);
        Spring(_motionScale, ScaleTransform.ScaleYProperty, 1, MorphTime, resumed ? null : AppearScale);
        _assembly.BeginAnimation(OpacityProperty, new DoubleAnimation(1, FadeTime) { From = resumed ? null : 0 });
        BeginMotion(MorphTime);
    }

    public void Leave(bool animate)
    {
        EndPress();
        if (IsLeaving && animate)
            return;
        if (!animate || !MotionEnabled || !IsVisible)
        {
            FinishLeaving();
            return;
        }
        IsLeaving = true;
        CubicEase ease = new() { EasingMode = EasingMode.EaseIn };
        _motionScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(LeaveScale, FadeTime) { EasingFunction = ease });
        _motionScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(LeaveScale, FadeTime) { EasingFunction = ease });
        _assembly.BeginAnimation(OpacityProperty, new DoubleAnimation(0, FadeTime));
        _motionEnd = default;
        BeginMotion(FadeTime);
    }

    private void FinishLeaving()
    {
        IsLeaving = false;
        Visibility = Visibility.Collapsed;
        ResetMotion();
    }

    private void AttachMotion()
    {
        TransformGroup motion = new();
        motion.Children.Add(_motionScale);
        motion.Children.Add(_pull);
        _assembly.RenderTransform = motion;
        _coverFrame.RenderTransformOrigin = new Point(0, 0.5);
        _coverFrame.RenderTransform = _coverScale;
        _musicButtonHost.RenderTransformOrigin = new Point(0.5, 0.5);
        _musicButtonHost.RenderTransform = _musicButtonScale;
        _motionTimer.Tick += OnMotionTick;
        PreviewMouseLeftButtonDown += OnPointerPressed;
        PreviewMouseMove += OnPointerDragged;
        PreviewMouseLeftButtonUp += OnPointerReleased;
        LostMouseCapture += OnPointerCaptureLost;
    }

    private void DetachMotion()
    {
        _motionTimer.Stop();
        _motionTimer.Tick -= OnMotionTick;
        PreviewMouseLeftButtonDown -= OnPointerPressed;
        PreviewMouseMove -= OnPointerDragged;
        PreviewMouseLeftButtonUp -= OnPointerReleased;
        LostMouseCapture -= OnPointerCaptureLost;
    }

    private void AnimateContentChange(double previousWidth, double previousCover)
    {
        if (!IsVisible || !MotionEnabled)
            return;
        double width = _pillHost.Width;
        Spring(_pillHost, WidthProperty, width, MorphTime, previousWidth);
        double coverStart = previousCover / _coverFrame.Width;
        Spring(_coverScale, ScaleTransform.ScaleXProperty, 1, MorphTime, coverStart);
        Spring(_coverScale, ScaleTransform.ScaleYProperty, 1, MorphTime, coverStart);
        FadeIn(_metadata, 40, 200);
        FadeIn(_rightIndicators, 40, 200);
        if (_expanded)
        {
            FadeIn(_expandedPanel, 120, 220);
            FadeIn(_musicButtonHost, 60, 180);
            Spring(_musicButtonScale, ScaleTransform.ScaleXProperty, 1, MorphTime, AppearScale);
            Spring(_musicButtonScale, ScaleTransform.ScaleYProperty, 1, MorphTime, AppearScale);
        }
        BeginMotion(MorphTime);
    }

    private void BeginMotion(TimeSpan duration)
    {
        RenderReady.Hold(this, duration);
        DateTime end = DateTime.UtcNow + duration;
        if (end > _motionEnd)
            _motionEnd = end;
        _motionTimer.Stop();
        _motionTimer.Interval = _motionEnd - DateTime.UtcNow is { Ticks: > 0 } left ? left : TimeSpan.FromMilliseconds(1);
        _motionTimer.Start();
        SetMoving(true);
    }

    private void OnMotionTick(object? sender, EventArgs e)
    {
        _motionTimer.Stop();
        if (_pressAt != null)
            return;
        if (IsLeaving)
            FinishLeaving();
        SetMoving(false);
    }

    private void SetMoving(bool moving)
    {
        if (IsMoving == moving)
            return;
        IsMoving = moving;
        MovingChanged?.Invoke();
    }

    private void ResetMotion()
    {
        _motionTimer.Stop();
        _motionEnd = default;
        Place(_motionScale, ScaleTransform.ScaleXProperty, 1);
        Place(_motionScale, ScaleTransform.ScaleYProperty, 1);
        Place(_pull, TranslateTransform.XProperty, 0);
        Place(_pull, TranslateTransform.YProperty, 0);
        _assembly.BeginAnimation(OpacityProperty, null);
        SetMoving(false);
    }

    private void UpdateMotionOrigin()
    {
        double left = _settings.ButtonSide == Enums.MusicIslandButtonSide.Left ? ButtonSpace : 0;
        _motionScale.CenterX = left + _hoverWidth / 2;
        _motionScale.CenterY = _envelopeTopAligned ? 0 : _assembly.ActualHeight;
    }

    private void OnPointerPressed(object sender, MouseButtonEventArgs e)
    {
        if (IsLeaving || e.OriginalSource is not DependencyObject source || !IsPillSurfaceTarget(source) || IsControlTarget(source))
            return;
        _pressAt = e.GetPosition(this);
        _dragging = false;
        CaptureMouse();
        if (!MotionEnabled)
            return;
        Spring(_motionScale, ScaleTransform.ScaleXProperty, PressedScale, PressTime);
        Spring(_motionScale, ScaleTransform.ScaleYProperty, PressedScale, PressTime);
        BeginMotion(PressTime);
    }

    private void OnPointerDragged(object sender, MouseEventArgs e)
    {
        if (_pressAt is not Point start)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndPress();
            return;
        }
        Vector delta = e.GetPosition(this) - start;
        if (!_dragging)
        {
            if (Math.Abs(delta.X) < PullThreshold && Math.Abs(delta.Y) < PullThreshold)
                return;
            _dragging = true;
        }
        if (!MotionEnabled)
            return;
        double x = RubberBand(delta.X);
        double y = IsNotchStyle ? 0 : RubberBand(delta.Y);
        double stretch = 1 + Math.Min(MaxStretch, (Math.Abs(x) + Math.Abs(y)) / 400);
        Place(_pull, TranslateTransform.XProperty, x);
        Place(_pull, TranslateTransform.YProperty, y);
        Place(_motionScale, ScaleTransform.ScaleXProperty, stretch);
        Place(_motionScale, ScaleTransform.ScaleYProperty, stretch);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, MouseButtonEventArgs e)
    {
        if (_pressAt == null)
            return;
        bool dragged = _dragging;
        EndPress();
        e.Handled = true;
        if (!dragged)
            PillClicked?.Invoke();
    }

    private void OnPointerCaptureLost(object sender, MouseEventArgs e)
    {
        if (!IsMouseCaptured)
            EndPress();
    }

    private void EndPress()
    {
        if (_pressAt == null)
            return;
        _pressAt = null;
        _dragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        if (MotionEnabled)
        {
            Spring(_pull, TranslateTransform.XProperty, 0, MorphTime);
            Spring(_pull, TranslateTransform.YProperty, 0, MorphTime);
            Spring(_motionScale, ScaleTransform.ScaleXProperty, 1, MorphTime);
            Spring(_motionScale, ScaleTransform.ScaleYProperty, 1, MorphTime);
            BeginMotion(MorphTime);
        }
        else
        {
            ResetMotion();
        }
        TrackPointer();
    }

    private bool IsControlTarget(DependencyObject? source)
    {
        while (source != null && !ReferenceEquals(source, _pillHost))
        {
            if (source is ButtonBase or Slider or Thumb)
                return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static double RubberBand(double offset) =>
        Math.Sign(offset) * PullReach * (1 - 1 / (Math.Abs(offset) * 0.55 / PullReach + 1));

    private static void Spring(IAnimatable target, DependencyProperty property, double to, TimeSpan duration, double? from = null) =>
        target.BeginAnimation(property, new DoubleAnimation(to, duration) { From = from, EasingFunction = new SpringEase() }, HandoffBehavior.SnapshotAndReplace);

    private static void Place(Animatable target, DependencyProperty property, double value)
    {
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
    }

    private static void FadeIn(UIElement element, int delay, int milliseconds)
    {
        DoubleAnimationUsingKeyFrames fade = new() { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + milliseconds))));
        element.BeginAnimation(OpacityProperty, fade);
    }
}
