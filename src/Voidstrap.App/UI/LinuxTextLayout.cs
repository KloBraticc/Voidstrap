using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using System.Windows.Threading;

namespace Voidstrap.UI;

// Wrapping happens inside the patched text engine on Linux.
// This only looks after single line text that is wider than the space it was given.
internal static class LinuxTextLayout
{
    private const string LogIdent = "LinuxTextLayout";

    private const double Tolerance = 1.0;

    private const double SmallestWidth = 24.0;

    private const double HeadingSize = 20.0;

    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(120);

    private static readonly ConditionalWeakTable<TextBlock, State> Blocks = new();

    private static readonly ConditionalWeakTable<Window, object> Windows = new();

    private static readonly Stack<DependencyObject> Pending = new();

    private static DispatcherTimer? _timer;

    private enum Fit
    {
        Natural,
        Wrapped,
        Trimmed,
    }

    private sealed class State
    {
        public Fit Fit;

        public double NaturalWidth;

        public string Text = string.Empty;

        public double FontSize;

        public double OriginalMaxWidth;

        public bool OwnsMaxWidth;

        public bool WrapDoesNotFit;
    }

    public static bool Active { get; private set; }

    public static void Install()
    {
        if (Active || !Voidstrap.Utility.Platform.UsesLinuxHost)
            return;

        FieldInfo? wrapLines = typeof(TextFormatter).GetField("VoidstrapWrapLines", BindingFlags.Public | BindingFlags.Static);
        if (wrapLines is null)
        {
            App.Logger.WriteLine(LogIdent, "The text engine cannot wrap lines, keeping the older text guard");
            return;
        }

        wrapLines.SetValue(null, true);
        Active = true;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
        App.Logger.WriteLine(LogIdent, "The text engine wraps lines itself");
    }

    public static void Refresh(TextBlock block)
    {
        LinuxInlineText.PrepareLinks(block);
        LinuxInlineText.Sanitize(block);
    }

    private static void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || !Windows.TryAdd(window, window))
            return;
        window.LayoutUpdated += OnLayoutUpdated;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => FitWindow(window)));
    }

    private static void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SettleDelay };
            _timer.Tick += OnSettled;
        }
        if (!_timer.IsEnabled)
            _timer.Start();
    }

    private static void OnSettled(object? sender, EventArgs e)
    {
        if (Wpf.Ui.Animations.RenderReady.IsLayoutMotionActive)
            return;
        _timer!.Stop();
        foreach (KeyValuePair<Window, object> entry in Windows)
        {
            if (entry.Key.IsVisible)
                FitWindow(entry.Key);
        }
    }

    // Text blocks do not raise Loaded on Linux, so new ones are found by walking what is on screen.
    private static void FitWindow(Window window)
    {
        Pending.Push(window);
        while (Pending.TryPop(out DependencyObject? current))
        {
            if (current is UIElement { IsVisible: false })
                continue;
            if (current is TextBlock block)
                FitSafely(block);
            else if (current is Wpf.Ui.Controls.UiPage page)
                KeepPageWidth(page);
            for (int index = VisualTreeHelper.GetChildrenCount(current) - 1; index >= 0; index--)
                Pending.Push(VisualTreeHelper.GetChild(current, index));
        }
    }

    private static void KeepPageWidth(Wpf.Ui.Controls.UiPage page)
    {
        if (page.Template?.FindName("PART_ScrollViewer", page) is ScrollViewer viewer && viewer.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
            viewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }

    private static void FitSafely(TextBlock block)
    {
        try
        {
            if (!Blocks.TryGetValue(block, out State? state))
            {
                state = new State();
                Blocks.Add(block, state);
                Refresh(block);
            }
            FitBlock(block, state);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LogIdent, "Text could not be fitted: " + ex.Message);
        }
    }

    private static void FitBlock(TextBlock block, State state)
    {
        if (state.Fit != Fit.Natural)
        {
            bool changed = !string.Equals(block.Text, state.Text, StringComparison.Ordinal) || Math.Abs(block.FontSize - state.FontSize) > 0.01;
            if (changed || state.NaturalWidth <= AvailableWidth(block) + Tolerance)
            {
                Restore(block, state);
                state.WrapDoesNotFit = false;
            }
            else if (state.Fit == Fit.Wrapped && IsCutOffBelow(block))
            {
                Restore(block, state);
                state.WrapDoesNotFit = true;
            }
            return;
        }

        if (block.TextWrapping != TextWrapping.NoWrap || block.TextTrimming != TextTrimming.None || block.ActualWidth <= SmallestWidth || LinuxTextGuard.GetPreserveCompactLayout(block))
            return;

        double available = AvailableWidth(block);
        if (block.ActualWidth <= available + Tolerance || available < SmallestWidth)
            return;

        state.NaturalWidth = block.ActualWidth;
        state.Text = block.Text;
        state.FontSize = block.FontSize;
        if (state.WrapDoesNotFit || StaysOnOneLine(block))
        {
            state.Fit = Fit.Trimmed;
            block.SetCurrentValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        }
        else
        {
            state.Fit = Fit.Wrapped;
            block.SetCurrentValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        }

        if (OverflowingRow(block) is not null)
        {
            state.OriginalMaxWidth = block.MaxWidth;
            state.OwnsMaxWidth = true;
            block.SetCurrentValue(FrameworkElement.MaxWidthProperty, Math.Min(block.MaxWidth, available));
        }
    }

    private static void Restore(TextBlock block, State state)
    {
        if (state.Fit == Fit.Wrapped)
            block.SetCurrentValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        else
            block.SetCurrentValue(TextBlock.TextTrimmingProperty, TextTrimming.None);
        if (state.OwnsMaxWidth)
            block.SetCurrentValue(FrameworkElement.MaxWidthProperty, state.OriginalMaxWidth);
        state.OwnsMaxWidth = false;
        state.Fit = Fit.Natural;
    }

    private static double AvailableWidth(TextBlock block)
    {
        if (ParentRow(block) is not { } row)
            return SlotWidth(block);

        double others = 0.0;
        foreach (UIElement child in row.Children)
        {
            if (!ReferenceEquals(child, block))
                others += child.DesiredSize.Width;
        }
        return SlotWidth(row) - others - block.Margin.Left - block.Margin.Right;
    }

    private static StackPanel? OverflowingRow(TextBlock block)
    {
        return ParentRow(block) is { } row && row.ActualWidth > SlotWidth(row) + Tolerance ? row : null;
    }

    private static StackPanel? ParentRow(TextBlock block)
    {
        return VisualTreeHelper.GetParent(block) is StackPanel { Orientation: Orientation.Horizontal } row ? row : null;
    }

    private static double SlotWidth(FrameworkElement element)
    {
        double width = LayoutInformation.GetLayoutSlot(element).Width - element.Margin.Left - element.Margin.Right;
        if (double.IsFinite(element.Width))
            width = Math.Min(width, element.Width);
        return Math.Min(width, element.MaxWidth);
    }

    private static bool IsCutOffBelow(TextBlock block)
    {
        double height = LayoutInformation.GetLayoutSlot(block).Height - block.Margin.Top - block.Margin.Bottom;
        return block.ActualHeight > height + Tolerance;
    }

    private static bool StaysOnOneLine(TextBlock block)
    {
        return block.FontSize >= HeadingSize || double.IsFinite(block.Height) || LinuxTextGuard.IsInsideCompactControl(block);
    }
}
