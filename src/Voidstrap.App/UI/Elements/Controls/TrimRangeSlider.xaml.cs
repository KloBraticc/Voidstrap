using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Voidstrap.UI.Elements.Controls;

public partial class TrimRangeSlider : UserControl
{
    public enum TrimBoundary
    {
        Start,
        End,
    }

    private enum DragMode
    {
        None,
        Start,
        End,
        Scrub,
        PendingRange,
        Range,
    }

    private const double HandleWidth = 20;
    private const double HandleHitRadius = 13;
    private const double RangeDragThreshold = 4;

    private DragMode _dragging;
    private Point _dragOrigin;
    private long _dragStartMs;
    private long _dragEndMs;
    private long _dragPreviewMs;
    private long _dragOffsetMs;

    public TrimRangeSlider()
    {
        InitializeComponent();
    }

    public event EventHandler? Changed;

    public long DurationMs { get; private set; }

    public long MinimumLengthMs { get; private set; }

    public long SelectionStartMs { get; private set; }

    public long SelectionEndMs { get; private set; }

    public long PreviewPositionMs { get; private set; }

    public TrimBoundary ActiveBoundary { get; private set; }

    public void Configure(long durationMs, long startMs, long endMs, long previewMs, long minimumLengthMs)
    {
        _dragging = DragMode.None;
        if (Surface.IsMouseCaptured)
            Surface.ReleaseMouseCapture();
        DurationMs = Math.Max(0, durationMs);
        MinimumLengthMs = Math.Min(Math.Max(0, minimumLengthMs), DurationMs);
        SelectionEndMs = Math.Clamp(endMs, MinimumLengthMs, DurationMs);
        SelectionStartMs = Math.Clamp(startMs, 0, Math.Max(0, SelectionEndMs - MinimumLengthMs));
        PreviewPositionMs = Math.Clamp(previewMs, 0, DurationMs);
        ActiveBoundary = PreviewPositionMs >= SelectionEndMs && SelectionEndMs > SelectionStartMs
            ? TrimBoundary.End
            : TrimBoundary.Start;
        UpdateVisuals();
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisuals();

    private void Surface_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DurationMs <= 0 || e.LeftButton != MouseButtonState.Pressed)
            return;
        Point point = e.GetPosition(Parts);
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        double startDistance = Math.Abs(point.X - startX);
        double endDistance = Math.Abs(point.X - endX);
        _dragOrigin = point;
        if (Math.Min(startDistance, endDistance) <= HandleHitRadius)
        {
            bool start = startDistance <= endDistance;
            ActiveBoundary = start ? TrimBoundary.Start : TrimBoundary.End;
            _dragging = start ? DragMode.Start : DragMode.End;
            _dragOffsetMs = XToTime(point.X) - (start ? SelectionStartMs : SelectionEndMs);
            (start ? StartHandle : EndHandle).Focus();
            UpdateVisuals();
            ApplyValues(
                SelectionStartMs,
                SelectionEndMs,
                start ? SelectionStartMs : SelectionEndMs
            );
        }
        else if (point.X >= startX && point.X <= endX)
        {
            _dragging = DragMode.PendingRange;
            _dragStartMs = SelectionStartMs;
            _dragEndMs = SelectionEndMs;
            _dragPreviewMs = PreviewPositionMs;
        }
        else
        {
            _dragging = DragMode.Scrub;
            ApplyValues(SelectionStartMs, SelectionEndMs, XToTime(point.X));
        }
        Surface.CaptureMouse();
        UpdateCursor(point);
        e.Handled = true;
    }

    private void Surface_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        Point point = e.GetPosition(Parts);
        if (_dragging == DragMode.None)
        {
            UpdateCursor(point);
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDrag();
            return;
        }
        switch (_dragging)
        {
            case DragMode.Start:
                MoveBoundary(true, XToTime(point.X) - _dragOffsetMs);
                break;
            case DragMode.End:
                MoveBoundary(false, XToTime(point.X) - _dragOffsetMs);
                break;
            case DragMode.Scrub:
                ApplyValues(SelectionStartMs, SelectionEndMs, XToTime(point.X));
                break;
            case DragMode.PendingRange:
                if (Math.Abs(point.X - _dragOrigin.X) < RangeDragThreshold)
                    return;
                _dragging = DragMode.Range;
                MoveRange(point);
                break;
            case DragMode.Range:
                MoveRange(point);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Surface_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging == DragMode.None)
            return;
        if (_dragging == DragMode.PendingRange)
            ApplyValues(SelectionStartMs, SelectionEndMs, XToTime(_dragOrigin.X));
        FinishDrag();
        e.Handled = true;
    }

    private void Surface_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_dragging == DragMode.None)
            Cursor = Cursors.Arrow;
    }

    private void Surface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_dragging != DragMode.None)
        {
            _dragging = DragMode.None;
            Cursor = Cursors.Arrow;
        }
    }

    private void Handle_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ActiveBoundary = ReferenceEquals(sender, EndHandle) ? TrimBoundary.End : TrimBoundary.Start;
        UpdateVisuals();
    }

    private void Handle_KeyDown(object sender, KeyEventArgs e)
    {
        bool start = ReferenceEquals(sender, StartHandle);
        long step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1000 : 100;
        long current = start ? SelectionStartMs : SelectionEndMs;
        long? target = e.Key switch
        {
            Key.Left => current - step,
            Key.Right => current + step,
            Key.Home => start ? 0 : SelectionStartMs + MinimumLengthMs,
            Key.End => start ? SelectionEndMs - MinimumLengthMs : DurationMs,
            _ => null,
        };
        if (target is null)
            return;
        ActiveBoundary = start ? TrimBoundary.Start : TrimBoundary.End;
        MoveBoundary(start, target.Value);
        e.Handled = true;
    }

    private void MoveBoundary(bool start, long targetMs)
    {
        long startMs = SelectionStartMs;
        long endMs = SelectionEndMs;
        if (start)
            startMs = Math.Clamp(targetMs, 0, Math.Max(0, endMs - MinimumLengthMs));
        else
            endMs = Math.Clamp(targetMs, Math.Min(DurationMs, startMs + MinimumLengthMs), DurationMs);
        ApplyValues(startMs, endMs, start ? startMs : endMs);
    }

    private void MoveRange(Point point)
    {
        double width = Parts.ActualWidth;
        if (width <= 0)
            return;
        long requested = (long)Math.Round((point.X - _dragOrigin.X) / width * DurationMs);
        long delta = Math.Clamp(requested, -_dragStartMs, DurationMs - _dragEndMs);
        long startMs = _dragStartMs + delta;
        long endMs = _dragEndMs + delta;
        long previewMs = Math.Clamp(_dragPreviewMs + delta, startMs, endMs);
        ApplyValues(startMs, endMs, previewMs);
    }

    private void ApplyValues(long startMs, long endMs, long previewMs)
    {
        startMs = Math.Clamp(startMs, 0, Math.Max(0, DurationMs - MinimumLengthMs));
        endMs = Math.Clamp(endMs, Math.Min(DurationMs, startMs + MinimumLengthMs), DurationMs);
        previewMs = Math.Clamp(previewMs, 0, DurationMs);
        bool changed = startMs != SelectionStartMs || endMs != SelectionEndMs || previewMs != PreviewPositionMs;
        SelectionStartMs = startMs;
        SelectionEndMs = endMs;
        PreviewPositionMs = previewMs;
        UpdateVisuals();
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private void FinishDrag()
    {
        _dragging = DragMode.None;
        if (Surface.IsMouseCaptured)
            Surface.ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    private void UpdateCursor(Point point)
    {
        if (_dragging != DragMode.None)
        {
            Cursor = Cursors.SizeWE;
            return;
        }
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        bool onHandle =
            Math.Abs(point.X - startX) <= HandleHitRadius || Math.Abs(point.X - endX) <= HandleHitRadius;
        Cursor = onHandle || point.X >= startX && point.X <= endX ? Cursors.SizeWE : Cursors.Hand;
    }

    private void UpdateVisuals()
    {
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        Canvas.SetLeft(RangeFill, startX);
        RangeFill.Width = Math.Max(0, endX - startX);
        Canvas.SetLeft(Playhead, TimeToX(PreviewPositionMs) - 1);
        Canvas.SetLeft(StartHandle, startX - HandleWidth / 2);
        Canvas.SetLeft(EndHandle, endX - HandleWidth / 2);
        Panel.SetZIndex(StartHandle, ActiveBoundary == TrimBoundary.Start ? 3 : 2);
        Panel.SetZIndex(EndHandle, ActiveBoundary == TrimBoundary.End ? 3 : 2);
    }

    private double TimeToX(long milliseconds)
    {
        double width = Parts.ActualWidth;
        if (width <= 0 || DurationMs <= 0)
            return 0;
        return Math.Clamp((double)milliseconds / DurationMs, 0, 1) * width;
    }

    private long XToTime(double x)
    {
        double width = Parts.ActualWidth;
        if (width <= 0 || DurationMs <= 0)
            return 0;
        return (long)Math.Round(Math.Clamp(x / width, 0, 1) * DurationMs);
    }
}
