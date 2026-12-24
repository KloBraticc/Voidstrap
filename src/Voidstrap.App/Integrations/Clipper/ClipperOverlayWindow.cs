using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.Clipper;

internal sealed partial class ClipperOverlayWindow : Window
{
    private const int ExtendedStyle = -20;

    private const int PassiveStyles = 0x20 | 0x80 | 0x08000000;

    private const uint ExcludeFromCapture = 0x11;

    private readonly FrameworkElement _picture;

    private readonly RobloxOverlayAnchor _anchor;

    private readonly int _cornerRadius;

    private IntPtr _game;

    public ClipperOverlayWindow(
        string title,
        FrameworkElement picture,
        RobloxOverlayPlacement placement,
        Func<RobloxWindowRect, double, double, int, int, (int Left, int Top)>? position = null,
        int cornerRadius = 0
    )
    {
        _picture = picture;
        _cornerRadius = cornerRadius;
        Title = title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Content = picture;
        Fit();

        bool windows = Utility.Platform.IsWindows;
        if (windows)
            new WindowInteropHelper(this).EnsureHandle();
        else
            PortableOverlay.Prepare(this);
        _anchor = new RobloxOverlayAnchor(this, false, placement, false, position, windows ? CapturedArea : null);
        if (windows)
        {
            _anchor.Refresh();
            return;
        }
        LinuxOverlaySurface.MakeClickThrough(this, cornerRadius);
        PortableOverlay.MarkPassive(this);
        Show();
    }

    public void Refresh()
    {
        Fit();
        _anchor.Refresh();
        LinuxOverlaySurface.ApplyRoundedShape(this, _cornerRadius);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (!Utility.Platform.IsWindows)
            return;
        IntPtr window = new WindowInteropHelper(this).Handle;
        _ = SetWindowLongW(window, ExtendedStyle, GetWindowLongW(window, ExtendedStyle) | PassiveStyles);
        SetWindowDisplayAffinity(window, ExcludeFromCapture);
    }

    protected override void OnClosed(EventArgs e)
    {
        _anchor.Dispose();
        base.OnClosed(e);
    }

    private void Fit()
    {
        _picture.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = Math.Ceiling(_picture.DesiredSize.Width);
        double height = Math.Ceiling(_picture.DesiredSize.Height);
        if (Width != width)
            Width = width;
        if (Height != height)
            Height = height;
    }

    private RobloxWindowRect CapturedArea(RobloxWindowRect game)
    {
        if (game is { Valid: true, Hwnd: not 0 })
            _game = game.Hwnd;
        return OverlayDisplay.MonitorArea(_game);
    }

    [LibraryImport("user32.dll")]
    private static partial int GetWindowLongW(IntPtr window, int index);

    [LibraryImport("user32.dll")]
    private static partial int SetWindowLongW(IntPtr window, int index, int value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
