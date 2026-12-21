using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.UI.Elements.Overlay;

public sealed partial class SessionPanelWindow
{
    [Flags]
    private enum PanelEdges
    {
        None = 0,
        Left = 1,
        Right = 2,
        Bottom = 4,
    }

    private sealed record PointerGesture(PanelEdges Edges, Point Pointer, Rect Bounds);

    private static readonly TimeSpan GestureInterval = TimeSpan.FromMilliseconds(8);

    private PointerGesture? _gesture;
    private DispatcherTimer? _gestureTimer;

    private bool IsSliding => _gesture is { Edges: PanelEdges.None };

    private void OnGestureStarted(object sender, DragStartedEventArgs e)
    {
        if (!PortableOverlay.Active || !_placed || sender is not Thumb thumb || !PortableOverlay.TryGetPointer(out _, out _))
            return;
        EndGesture();
        PanelEdges edges =
            sender == _resize ? PanelEdges.Right | PanelEdges.Bottom
            : sender == _resizeRight ? PanelEdges.Right
            : sender == _resizeBottom ? PanelEdges.Bottom
            : sender == _resizeLeft ? PanelEdges.Left
            : sender == _resizeBottomLeft ? PanelEdges.Left | PanelEdges.Bottom
            : PanelEdges.None;
        Point pressed = thumb.TranslatePoint(new Point(e.HorizontalOffset, e.VerticalOffset), this);
        _gesture = new PointerGesture(edges, new Point(_lastLeft + pressed.X, _lastTop + pressed.Y), new Rect(_lastLeft, _lastTop, _lastWidth, _lastHeight));
        _gestureTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = GestureInterval };
        _gestureTimer.Tick += OnGestureTick;
        _gestureTimer.Start();
    }

    private void OnGestureTick(object? sender, EventArgs e)
    {
        if (_closed || !_placed || !PortableOverlay.TryGetPointer(out Point pointer, out bool pressed))
        {
            EndGesture();
            return;
        }
        FollowPointer(pointer);
        if (!pressed)
            EndGesture();
    }

    private void FollowPointer(Point pointer)
    {
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (_gesture is not { } gesture || !bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        Rect start = gesture.Bounds;
        Rect usable = new(UsableLeft(bounds, dpi), bounds.Top + UsableTopOffset(bounds, dpi), UsableWidth(bounds, dpi), UsableHeight(bounds, dpi));
        Vector moved = pointer - gesture.Pointer;
        double left = start.Left;
        double top = start.Top;
        double width = start.Width;
        double height = start.Height;
        if (gesture.Edges == PanelEdges.None)
        {
            left += moved.X;
            top += moved.Y;
        }
        if (gesture.Edges.HasFlag(PanelEdges.Right))
            width = LimitLength(start.Width + moved.X, MinWidth, Math.Min(MaxWidth, usable.Right - start.Left));
        if (gesture.Edges.HasFlag(PanelEdges.Left))
        {
            width = LimitLength(start.Width - moved.X, MinWidth, Math.Min(MaxWidth, start.Right - usable.Left));
            left = start.Right - width;
        }
        if (gesture.Edges.HasFlag(PanelEdges.Bottom))
            height = LimitLength(start.Height + moved.Y, MinHeight, Math.Min(MaxHeight, usable.Bottom - start.Top));
        _x = Math.Clamp((left - usable.Left) / Math.Max(1, usable.Width - width), 0, 1);
        _y = Math.Clamp((top - usable.Top) / Math.Max(1, usable.Height - height), 0, 1);
        if (gesture.Edges != PanelEdges.None)
        {
            Width = width;
            Height = height;
        }
        ApplyBounds(bounds);
    }

    private static double LimitLength(double value, double minimum, double maximum) => Math.Round(Math.Max(minimum, Math.Min(value, maximum)));

    private void EndGesture()
    {
        if (_gestureTimer != null)
        {
            _gestureTimer.Stop();
            _gestureTimer.Tick -= OnGestureTick;
            _gestureTimer = null;
        }
        bool slid = IsSliding && _placed && !_closed;
        _gesture = null;
        if (!slid)
            return;
        PortableOverlay.ForgetBounds(this);
        _placed = false;
        ApplyBounds(RobloxWindowTracker.Current);
    }
}
