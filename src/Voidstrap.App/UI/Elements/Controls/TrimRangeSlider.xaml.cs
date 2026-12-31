using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Voidstrap.UI.Elements.Controls;

public partial class TrimRangeSlider : UserControl
{
    private enum DragMode
    {
        None,
        Start,
        End,
        Scrub,
        PendingRange,
        Range,
    }

    private const double HandleRadius = 10;

    private const double HandleHitRadius = 13;

    private const double RangeDragThreshold = 4;

    private const long FineStepMs = 100;

    private const long CoarseStepMs = 1000;

    private DragMode _dragging;

    private double _dragOriginX;

    private double _grabOffset;

    private long _dragStartMs;

    private long _dragPreviewMs;

    private long _durationMs;

    private long _minimumLengthMs;

    public TrimRangeSlider()
    {
        InitializeComponent();
    }

    public event EventHandler? Changed;

    public long SelectionStartMs { get; private set; }

    public long SelectionEndMs { get; private set; }

    public long PreviewPositionMs { get; private set; }

    private bool CanMoveRange => SelectionStartMs > 0 || SelectionEndMs < _durationMs;

    public void Configure(long durationMs, long startMs, long endMs, long previewMs, long minimumLengthMs)
    {
        _dragging = DragMode.None;
        _durationMs = Math.Max(0, durationMs);
        _minimumLengthMs = Math.Clamp(minimumLengthMs, 0, _durationMs);
        SelectionEndMs = Math.Clamp(endMs, _minimumLengthMs, _durationMs);
        SelectionStartMs = Math.Clamp(startMs, 0, SelectionEndMs - _minimumLengthMs);
        PreviewPositionMs = Math.Clamp(previewMs, 0, _durationMs);
        UpdateVisuals();
    }

    private void OnResized(object sender, SizeChangedEventArgs e) => UpdateVisuals();

    private void OnPressed(object sender, MouseButtonEventArgs e)
    {
        if (_durationMs <= 0)
            return;
        e.Handled = true;
        double x = e.GetPosition(Parts).X;
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        double startDistance = Math.Abs(x - startX);
        double endDistance = Math.Abs(x - endX);
        UIElement captured = this;
        if (Math.Min(startDistance, endDistance) <= HandleHitRadius)
        {
            bool start = startDistance <= endDistance;
            captured = start ? StartHandle : EndHandle;
            _grabOffset = x - (start ? startX : endX);
            captured.Focus();
            BringToFront(captured);
            Apply(SelectionStartMs, SelectionEndMs, start ? SelectionStartMs : SelectionEndMs);
            _dragging = start ? DragMode.Start : DragMode.End;
        }
        else if (CanMoveRange && x >= startX && x <= endX)
        {
            _dragOriginX = x;
            _dragStartMs = SelectionStartMs;
            _dragPreviewMs = PreviewPositionMs;
            _dragging = DragMode.PendingRange;
        }
        else
        {
            Apply(SelectionStartMs, SelectionEndMs, XToTime(x));
            _dragging = DragMode.Scrub;
        }
        if (!captured.CaptureMouse())
            _dragging = DragMode.None;
    }

    private void OnPointerMoved(object sender, MouseEventArgs e)
    {
        double x = e.GetPosition(Parts).X;
        switch (_dragging)
        {
            case DragMode.None:
                UpdateCursor(x);
                return;
            case DragMode.Start:
                MoveBoundary(true, XToTime(x - _grabOffset));
                break;
            case DragMode.End:
                MoveBoundary(false, XToTime(x - _grabOffset));
                break;
            case DragMode.Scrub:
                Apply(SelectionStartMs, SelectionEndMs, XToTime(x));
                break;
            case DragMode.PendingRange when Math.Abs(x - _dragOriginX) < RangeDragThreshold:
                break;
            case DragMode.PendingRange:
            case DragMode.Range:
                _dragging = DragMode.Range;
                MoveRange(x);
                break;
        }
        e.Handled = true;
    }

    private void OnReleased(object sender, MouseButtonEventArgs e)
    {
        if (_dragging == DragMode.None)
            return;
        if (_dragging == DragMode.PendingRange)
            Apply(SelectionStartMs, SelectionEndMs, XToTime(_dragOriginX));
        _dragging = DragMode.None;
        Mouse.Capture(null);
        UpdateCursor(e.GetPosition(Parts).X);
        e.Handled = true;
    }

    private void OnCaptureLost(object sender, MouseEventArgs e) => _dragging = DragMode.None;

    private void Handle_KeyDown(object sender, KeyEventArgs e)
    {
        bool start = ReferenceEquals(sender, StartHandle);
        long current = start ? SelectionStartMs : SelectionEndMs;
        long step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? CoarseStepMs : FineStepMs;
        if (FlowDirection == FlowDirection.RightToLeft)
            step = -step;
        long? target = e.Key switch
        {
            Key.Left => current - step,
            Key.Right => current + step,
            Key.Home => 0,
            Key.End => _durationMs,
            _ => null,
        };
        if (target is not { } targetMs)
            return;
        BringToFront((UIElement)sender);
        MoveBoundary(start, targetMs);
        e.Handled = true;
    }

    private void MoveBoundary(bool start, long targetMs)
    {
        if (start)
        {
            long startMs = Math.Clamp(targetMs, 0, SelectionEndMs - _minimumLengthMs);
            Apply(startMs, SelectionEndMs, startMs);
        }
        else
        {
            long endMs = Math.Clamp(targetMs, SelectionStartMs + _minimumLengthMs, _durationMs);
            Apply(SelectionStartMs, endMs, endMs);
        }
    }

    private void MoveRange(double x)
    {
        if (Parts.ActualWidth <= 0)
            return;
        long lengthMs = SelectionEndMs - SelectionStartMs;
        long movedMs = (long)Math.Round((x - _dragOriginX) / Parts.ActualWidth * _durationMs);
        long startMs = Math.Clamp(_dragStartMs + movedMs, 0, _durationMs - lengthMs);
        long previewMs = Math.Clamp(_dragPreviewMs + startMs - _dragStartMs, startMs, startMs + lengthMs);
        Apply(startMs, startMs + lengthMs, previewMs);
    }

    private void Apply(long startMs, long endMs, long previewMs)
    {
        if (startMs == SelectionStartMs && endMs == SelectionEndMs && previewMs == PreviewPositionMs)
            return;
        SelectionStartMs = startMs;
        SelectionEndMs = endMs;
        PreviewPositionMs = previewMs;
        UpdateVisuals();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void BringToFront(UIElement handle)
    {
        Panel.SetZIndex(StartHandle, handle == StartHandle ? 1 : 0);
        Panel.SetZIndex(EndHandle, handle == EndHandle ? 1 : 0);
    }

    private void UpdateCursor(double x)
    {
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        bool onHandle = Math.Min(Math.Abs(x - startX), Math.Abs(x - endX)) <= HandleHitRadius;
        Cursor = onHandle || CanMoveRange && x >= startX && x <= endX ? Cursors.SizeWE : Cursors.Hand;
    }

    private void UpdateVisuals()
    {
        double startX = TimeToX(SelectionStartMs);
        double endX = TimeToX(SelectionEndMs);
        Canvas.SetLeft(RangeFill, startX);
        RangeFill.Width = endX - startX;
        Canvas.SetLeft(Playhead, TimeToX(PreviewPositionMs) - Playhead.Width / 2);
        Canvas.SetLeft(StartHandle, startX - HandleRadius);
        Canvas.SetLeft(EndHandle, endX - HandleRadius);
    }

    private double TimeToX(long milliseconds) => _durationMs <= 0 ? 0 : (double)milliseconds / _durationMs * Parts.ActualWidth;

    private long XToTime(double x) => Parts.ActualWidth <= 0 ? 0 : (long)Math.Round(Math.Clamp(x / Parts.ActualWidth, 0, 1) * _durationMs);
}
