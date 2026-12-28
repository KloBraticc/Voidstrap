using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Core;
using Voidstrap.UI.Elements.Controls;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class SettingFinder
{
    private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    public static async Task<bool> ShowAsync(FrameworkElement page, SettingsCatalogEntry setting, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        PageElements elements;
        FrameworkElement? target;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            elements = new PageElements(page);
            target = elements.Find(setting);
            FrameworkElement? container = target ?? setting.Containers.Reverse().Select(elements.FindText).FirstOrDefault(static element => element != null);
            if (container != null)
                elements.Reveal(container);
            await page.Dispatcher.InvokeAsync(page.UpdateLayout, DispatcherPriority.Loaded, token);
            if (target is { IsVisible: true })
                break;
            if (Stopwatch.GetElapsedTime(started) > SearchTime)
            {
                target = target != null ? elements.NearestVisible(target) : container;
                break;
            }
            await Task.Delay(RetryDelay, token);
        }
        if (target is not { IsVisible: true })
            return false;
        ScrollToCenter(target);
        target.UpdateLayout();
        SettingHighlight.Show(target);
        FocusFirstControl(target);
        return true;
    }

    private static void ScrollToCenter(FrameworkElement target)
    {
        target.BringIntoView();
        target.UpdateLayout();
        ScrollViewer? viewer = null;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(target); parent != null && viewer == null; parent = VisualTreeHelper.GetParent(parent))
            viewer = parent as ScrollViewer is { ScrollableHeight: > 0 } found ? found : null;
        if (viewer == null)
            return;
        double top = target.TransformToAncestor(viewer).Transform(new Point()).Y;
        double wanted = viewer.VerticalOffset + top - Math.Max(0, (viewer.ViewportHeight - target.ActualHeight) / 2);
        viewer.ScrollToVerticalOffset(Math.Clamp(wanted, 0, viewer.ScrollableHeight));
    }

    private static void FocusFirstControl(FrameworkElement target)
    {
        if (FindControl(target) is { } control)
            Keyboard.Focus(control);
    }

    private static Control? FindControl(DependencyObject element)
    {
        if (element is Control { Focusable: true, IsEnabled: true, IsVisible: true } control and not OptionControl)
            return control;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            if (FindControl(VisualTreeHelper.GetChild(element, index)) is { } found)
                return found;
        }
        return null;
    }
}
