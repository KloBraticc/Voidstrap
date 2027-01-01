using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
#if CROSSPLAT
using System.Windows.Media.ProGPU;
#endif
using System.Windows.Threading;
using Voidstrap.Platform.Linux;
using Voidstrap.Platform.MacOS;
using Voidstrap.Utility;

namespace Voidstrap.UI;

internal sealed class PortableMenuWindow : Window
{
    private static readonly Duration OpenFadeDuration = new(TimeSpan.FromMilliseconds(120));
    private static readonly Duration OpenSlideDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly CubicEase OpenEase = CreateEase();
    private const long MacOpenSettleMilliseconds = 350;

    private readonly FrameworkElement _anchor;
    private nint _x11Popup = 0;
    private bool _opening;
    private bool _dismissing;
    private bool _macReactivated;
    private long _openedAt;

    public PortableMenuWindow(Window owner, FrameworkElement anchor, FrameworkElement content, double width, double maxHeight)
    {
        _anchor = anchor;
        Owner = owner;
        DataContext = owner.DataContext;
        FontFamily = owner.FontFamily;
        FlowDirection = owner.FlowDirection;
        UseLayoutRounding = owner.UseLayoutRounding;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        SizeToContent = SizeToContent.Height;
        Width = width;

#if CROSSPLAT
        if (ProGpuWpfDiagnostics.TryGetWindowingCapabilities(owner, out var capabilities) && !capabilities.SupportsGlobalPosition)
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        else
#endif
        {
            Matrix fromDevice = PresentationSource.FromVisual(anchor)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            Point anchorOrigin = anchor.PointToScreen(new Point());
            Point topLeft = fromDevice.Transform(anchorOrigin);
            Point bottomRight = fromDevice.Transform(anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight)));

            const double gap = 4;
            Left = bottomRight.X - width;
            Top = bottomRight.Y + gap;
            Rect workArea = GetWorkArea(owner, anchorOrigin, fromDevice);
            if (workArea.Contains(topLeft))
            {
                Width = Math.Min(width, workArea.Width);
                Left = Math.Clamp(bottomRight.X - Width, workArea.Left, workArea.Right - Width);
                double below = workArea.Bottom - Top;
                if (below < Math.Min(maxHeight, 140) && topLeft.Y - workArea.Top > below)
                {
                    maxHeight = Math.Min(maxHeight, topLeft.Y - workArea.Top - gap);
                    content.MaxHeight = Math.Max(1, maxHeight);
                    content.Measure(new Size(Width, content.MaxHeight));
                    Top = topLeft.Y - gap - content.DesiredSize.Height;
                }
                else
                {
                    maxHeight = Math.Min(maxHeight, below);
                }
            }
        }

        MaxHeight = content.MaxHeight = Math.Max(1, maxHeight);
        Content = content;
        LinuxOverlayCutout.Attach(this);
    }

#if CROSSPLAT
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        PrepareNativeHost();
    }

    private void PrepareNativeHost()
    {
        if (LinuxWindowReveal.InitializeHidden is not { } initialize
            || !ProGpuWpfDiagnostics.TryGetWindowHost(this, out var host)
            || host is null
            || !ProGpuWpfDiagnostics.TryGetWindowHost(Owner, out var ownerHost)
            || ownerHost?.SilkWindow is not { } ownerWindow
            || ownerWindow.Native is not { } native
            || (native.X11 == null && native.Cocoa == null))
        {
            return;
        }

        try
        {
            initialize.Invoke(host, null);
            if (host.SilkWindow is not { } popupWindow)
                return;

            if (popupWindow.Native?.X11 is { } x11
                && ownerHost.PlatformServices.WindowDecorations.TryConfigurePopupOwner(ownerWindow, popupWindow))
            {
                _x11Popup = (nint)x11.Window;
            }
            else if (OperatingSystem.IsMacOS() && popupWindow.Native?.Cocoa is { } cocoa)
            {
                MacOSWindow.DisableAnimation(cocoa);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("PortableMenuWindow", "Could not prepare the native popup: " + ex.GetBaseException().Message);
        }
    }
#endif

    internal void ShowMenu()
    {
        _opening = true;
        try
        {
            Show();
            if (_x11Popup != 0)
            {
                LinuxWindowInterop.TryFocusWindow(_x11Popup);
                (Content as FrameworkElement)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            }
            else if (OperatingSystem.IsMacOS() && !_dismissing && IsVisible && !IsActive)
                Activate();
        }
        finally
        {
            _opening = false;
            _openedAt = Environment.TickCount64;
        }

        if (!SystemParameters.ClientAreaAnimation || Content is not FrameworkElement content)
            return;

        TranslateTransform slide = content.RenderTransform as TranslateTransform ?? new TranslateTransform();
        if (!ReferenceEquals(content.RenderTransform, slide))
            content.RenderTransform = slide;

        Wpf.Ui.Animations.RenderReady.Hold(this, OpenSlideDuration.TimeSpan);
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, OpenFadeDuration) { EasingFunction = OpenEase });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, OpenSlideDuration) { EasingFunction = OpenEase });
    }

    private static CubicEase CreateEase()
    {
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    internal void Dismiss(bool restoreFocus)
    {
        if (_dismissing)
            return;
        _dismissing = true;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => CloseMenu(restoreFocus)));
        else
            CloseMenu(restoreFocus);
    }

    private void CloseMenu(bool restoreFocus)
    {
        Window owner = Owner;
        Close();
        if (restoreFocus)
        {
            if (_x11Popup != 0)
                owner.Activate();
            _anchor.Focus();
        }
    }

    private static Rect GetWorkArea(Window owner, Point anchorOrigin, Matrix fromDevice)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost
            && LinuxWindowInterop.TryGetMonitorWorkAreaAt(
                (int)anchorOrigin.X, (int)anchorOrigin.Y, out int left, out int top, out int width, out int height)
            && width > 0 && height > 0)
        {
            return new Rect(fromDevice.Transform(new Point(left, top)), fromDevice.Transform(new Point(left + width, top + height)));
        }

        if (OperatingSystem.IsMacOS())
        {
            nint native = MacWindowMode.ResolveNativeWindow(owner);
            if (native != 0)
            {
                var workArea = MacOSWindow.GetWorkArea(native);
                double screenHeight = MacOSWindow.PrimaryScreenHeight();
                if (workArea.Width > 0 && workArea.Height > 0 && screenHeight > 0)
                    return new Rect(workArea.X, screenHeight - workArea.Y - workArea.Height, workArea.Width, workArea.Height);
            }
        }

        return ScreenMetrics.WorkArea;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss(restoreFocus: true);
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _dismissing = true;
        base.OnClosed(e);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (_dismissing || _opening)
            return;
        if (OperatingSystem.IsMacOS() && Environment.TickCount64 - _openedAt < MacOpenSettleMilliseconds)
        {
            if (!_macReactivated && IsVisible && Owner?.IsActive == true)
            {
                _macReactivated = true;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ReactivateAfterOpen));
            }
            return;
        }
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CloseIfInactive));
    }

    private void ReactivateAfterOpen()
    {
        if (_dismissing || !IsVisible || IsActive)
            return;
        Activate();
    }

    private void CloseIfInactive()
    {
        if (_dismissing || _opening || !IsVisible || IsActive)
            return;
        if (OperatingSystem.IsMacOS() && Environment.TickCount64 - _openedAt < MacOpenSettleMilliseconds)
            return;
        if (!(Owner?.IsActive == true && _anchor.IsMouseOver))
            Close();
    }
}
