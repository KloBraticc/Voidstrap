using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Voidstrap.UI;

internal static class LinuxScrollWheel
{
    private const double PixelsPerNotch = 96.0;

    private static readonly ConditionalWeakTable<ScrollViewer, WheelOffsets> Offsets = new();

    private static bool _installed;

    public static void Install()
    {
        if (_installed || !Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnMouseWheel));
        _installed = true;
    }

    private static void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || sender is not ScrollViewer viewer)
            return;

        ModifierKeys modifiers = Keyboard.Modifiers;
        if ((modifiers & ModifierKeys.Control) != 0)
            return;

        DependencyObject? source = e.OriginalSource as DependencyObject;
        if ((modifiers & ModifierKeys.Shift) != 0 && TryScrollAncestors(viewer, source, e.Delta, horizontal: true))
        {
            e.Handled = true;
            return;
        }
        e.Handled = TryScrollAncestors(viewer, source, e.Delta, horizontal: false);
    }

    private static bool TryScrollAncestors(ScrollViewer viewer, DependencyObject? source, int delta, bool horizontal)
    {
        for (DependencyObject? node = viewer; node != null; node = GetParent(node))
        {
            if (node is ScrollViewer candidate && TryScroll(candidate, source, delta, horizontal))
                return true;
        }
        return false;
    }

    private static bool TryScroll(ScrollViewer viewer, DependencyObject? source, int delta, bool horizontal)
    {
        ScrollBarVisibility visibility = horizontal ? viewer.HorizontalScrollBarVisibility : viewer.VerticalScrollBarVisibility;
        double maximum = horizontal ? viewer.ScrollableWidth : viewer.ScrollableHeight;
        if (visibility == ScrollBarVisibility.Disabled || maximum <= 0)
            return false;

        double actual = horizontal ? viewer.HorizontalOffset : viewer.VerticalOffset;
        IScrollInfo? scrollInfo = viewer.CanContentScroll ? FindContentScrollInfo(viewer, source) : null;
        bool byItem = ScrollsByItem(scrollInfo, horizontal);
        double units = byItem ? GetItemStep(viewer, horizontal) : PixelsPerNotch;
        double movement = -(double)delta / Mouse.MouseWheelDeltaForOneLine * units;

        WheelOffsets offsets = Offsets.GetValue(viewer, static _ => new WheelOffsets());
        WheelAxis axis = horizontal ? offsets.Horizontal : offsets.Vertical;
        if (!axis.TryMove(scrollInfo, byItem, actual, maximum, movement, out double? target))
            return false;

        if (target is double offset)
        {
            if (horizontal)
                viewer.ScrollToHorizontalOffset(offset);
            else
                viewer.ScrollToVerticalOffset(offset);
        }
        return true;
    }

    private static IScrollInfo? FindContentScrollInfo(ScrollViewer viewer, DependencyObject? source)
    {
        for (DependencyObject? node = source; node != null && node != viewer; node = GetParent(node))
        {
            if (node is IScrollInfo info && ReferenceEquals(info.ScrollOwner, viewer))
                return info;
        }

        object? content = viewer.Content;
        if (viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) is ScrollContentPresenter presenter)
            content = presenter.Content;
        if (content is ItemsPresenter items && VisualTreeHelper.GetChildrenCount(items) > 0)
            content = VisualTreeHelper.GetChild(items, 0);
        return content is IScrollInfo candidate && ReferenceEquals(candidate.ScrollOwner, viewer) ? candidate : null;
    }

    private static bool ScrollsByItem(IScrollInfo? info, bool horizontal)
    {
        if (info is Wpf.Ui.Controls.VirtualizingPanelBase)
            return false;

        Orientation direction = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        if (info is StackPanel stack)
            return stack.Orientation == direction;
        if (info is VirtualizingStackPanel virtualizingStack && virtualizingStack.Orientation != direction)
            return false;
        return info is VirtualizingPanel panel
            && VirtualizingPanel.GetScrollUnit(ItemsControl.GetItemsOwner(panel) ?? (DependencyObject)panel) == ScrollUnit.Item;
    }

    private static double GetItemStep(ScrollViewer viewer, bool horizontal)
    {
        int lines = SystemParameters.WheelScrollLines;
        double items = lines < 0 ? (horizontal ? viewer.ViewportWidth : viewer.ViewportHeight) : lines;
        return Math.Max(1, items);
    }

    private static DependencyObject? GetParent(DependencyObject element) =>
        element is Visual or Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    private sealed class WheelOffsets
    {
        public readonly WheelAxis Horizontal = new();

        public readonly WheelAxis Vertical = new();
    }

    private sealed class WheelAxis
    {
        private IScrollInfo? _scrollInfo;

        private bool _byItem;

        private double _actual = double.NaN;

        private double _target;

        private double _partialItem;

        public bool TryMove(IScrollInfo? scrollInfo, bool byItem, double actual, double maximum, double movement, out double? target)
        {
            target = null;
            if (_actual != actual || _byItem != byItem || !ReferenceEquals(_scrollInfo, scrollInfo))
            {
                if (_target != actual || _byItem != byItem || !ReferenceEquals(_scrollInfo, scrollInfo))
                    _partialItem = 0;
                _actual = actual;
                _byItem = byItem;
                _scrollInfo = scrollInfo;
                _target = actual;
            }

            _target = Math.Clamp(_target, 0, maximum);
            if (movement < 0 ? _target <= 0 : _target >= maximum)
            {
                _partialItem = 0;
                return false;
            }

            if (byItem)
            {
                double total = _partialItem + movement;
                movement = Math.Truncate(total);
                _partialItem = total - movement;
            }

            double offset = Math.Clamp(_target + movement, 0, maximum);
            if (offset != _target)
            {
                _target = offset;
                target = offset;
            }
            return true;
        }
    }
}
