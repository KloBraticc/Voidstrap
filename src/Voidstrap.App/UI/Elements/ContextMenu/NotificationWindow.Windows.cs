using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.Extensions;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;

namespace Voidstrap.UI.Elements.Overlay;

public partial class NotificationWindow
{
    private IDisposable? _notificationTracker;
    private bool _presenting;
    private bool _dismissRequested;
    private Voidstrap.UI.NotificationKind _kind;
    private IntPtr _notificationHandle;
    private NotificationAppearance? _appearance;
    private bool _hovered;
    private bool _dismissHot;
    private bool _buttonWasDown;
    private bool _hoverLogged;
    private bool _hoverSeen;
    private bool _leaveLogged;
    private System.Windows.Threading.DispatcherTimer? _hoverTimer;
    private Voidstrap.UI.NativeSlide? _nativeSlide;

    // The game's area (or the screen's work area) the notification is placed in, in screen pixels
    private Int32Rect _area;
    private static long _focusReturnedTicks;
    private static int _movingCount;
    private bool _moving;
    private const int GameReturnMs = 30000;
    private const int GameCheckMs = 500;

    private static readonly List<NotificationWindow> Presenting = new();

    internal bool PinTopRight { get; init; }

    internal static bool AnyMoving => Volatile.Read(ref _movingCount) > 0;

    private void SetMoving(bool moving)
    {
        if (_moving == moving)
            return;
        _moving = moving;
        Interlocked.Add(ref _movingCount, moving ? 1 : -1);
    }

    private int _placeLogs;
    private double _lastPlaceLeft = double.NaN;
    private double _lastPlaceTop = double.NaN;

    private async Task PresentWindowsNotificationAsync(NotificationItem item)
    {
        if (_notificationTracker == null)
        {
            _notificationTracker = RobloxWindowTracker.Acquire();
            DismissButton.MouseLeftButtonDown += OnDismissNotification;
            MouseMove += OnNotificationMouse;
            MouseLeave += OnNotificationMouse;
            _hoverTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(Voidstrap.Utility.Platform.UsesLinuxHost ? 500 : 40),
            };
            _hoverTimer.Tick += OnHoverTick;
            if (PortableOverlay.Active)
                SizeChanged += OnNotificationSizeChanged;
        }

        using CancellationTokenSource presentation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.SafeToken(), item.Token);
        CancellationToken token = presentation.Token;
        try
        {
            if (!await WaitForGameAsync(token))
            {
                App.Logger.WriteLine("NotificationWindow", "Notification skipped because Roblox stayed in the background");
                return;
            }
            RobloxWindowRect bounds = RobloxWindowTracker.Current;
            _dismissRequested = false;
            _presenting = true;
            SetMoving(true);
            _placeLogs = 0;
            SetImage(item.Image);
            SetText(item.Text, item.Flag);
            NotificationAppearance appearance = Voidstrap.UI.NotificationStyle.Current;
            if (PinTopRight)
            {
                appearance = appearance.Copy();
                appearance.Horizontal = 100;
                appearance.Vertical = 0;
            }
            _appearance = appearance;
            _kind = item.Kind;
            lock (Presenting)
                Presenting.Add(this);
            NotificationRoot.BeginAnimation(OpacityProperty, null);
            RootTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            UseCornerLayout(appearance, item.Kind);
            NotificationRoot.Opacity = 0;
            RootTranslate.X = 0;
            ProgressScale.ScaleX = 1;
            DismissButton.Visibility = Visibility.Visible;
            _hovered = false;
            _dismissHot = false;
            _hoverLogged = false;
            _hoverSeen = false;
            _leaveLogged = false;
            _buttonWasDown = IsLeftButtonDown();
            DismissButton.Background = Brushes.Transparent;
            SetDismissVisible(false, false);
            Show();
            _notificationHandle = PortableOverlay.Active ? PortableOverlay.Handle(this) : new WindowInteropHelper(this).Handle;
            if (bounds.Foreground)
                ReturnFocusToRoblox();
            OverlayDiagnostics.RegisterOverlayHandle(_notificationHandle);
            RobloxWindowTracker.Changed += OnNotificationBoundsChanged;
            UpdateLayout();
            Size travel = new(Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
            int intro = Voidstrap.UI.NotificationStyle.Length(appearance, true);
            // Sliding moves the window itself, nothing inside it is redrawn while it moves
            bool nativeIntro = intro > 0 && appearance.Intro == NotificationMotion.Slide && Voidstrap.UI.NativeSlide.Supported;
            if (nativeIntro)
            {
                Voidstrap.UI.NotificationStyle.Stop(NotificationRoot, RootTranslate, RootScale);
                NotificationRoot.Opacity = 1;
                RootTranslate.X = RootTranslate.Y = 0;
                RootScale.ScaleX = RootScale.ScaleY = 1;
                PlaceWindowsNotification(bounds);
                if (!SlideWindow(appearance, true, intro))
                    nativeIntro = false;
            }
            if (!nativeIntro)
            {
                Voidstrap.UI.NotificationStyle.PrepareIntro(NotificationRoot, RootTranslate, RootScale, appearance, travel);
                PlaceWindowsNotification(bounds);
                // Enters the way the notification settings say
                BeginCachedAnimation();
                Voidstrap.UI.NotificationStyle.Play(NotificationRoot, RootTranslate, RootScale, appearance, travel, true);
            }
            if (intro > 0)
                await Task.Delay(intro, token);
            SetMoving(false);
            EndCachedAnimation();
            _nativeSlide?.Stop(true);
            PlaceWindowsNotification(RobloxWindowTracker.Current);
            if (bounds.Foreground)
                ReturnFocusToRoblox();
            _hoverTimer?.Start();
            double remaining = appearance.SafeSecondsOnScreen;
            Stopwatch clock = Stopwatch.StartNew();
            double previous = clock.Elapsed.TotalSeconds;
            while (!_dismissRequested && remaining > 0)
            {
                await Task.Delay(Voidstrap.Utility.Platform.UsesLinuxHost ? 500 : 100, token);
                double now = clock.Elapsed.TotalSeconds;
                if (!_hovered || !(_appearance ?? appearance).PauseWhileHovered)
                    remaining -= now - previous;
                previous = now;
            }
            if (PortableOverlay.Active)
                App.Logger.WriteLine(
                    "NotificationWindow",
                    _dismissRequested
                        ? $"Notification dismissed after {clock.Elapsed.TotalSeconds:0.0}s"
                        : $"Notification expired after {clock.Elapsed.TotalSeconds:0.0}s"
                );
            // Fades out while easing back down below the edge
            SetMoving(true);
            _hoverTimer?.Stop();
            DismissButton.BeginAnimation(OpacityProperty, null);
            DismissButton.Opacity = 0;
            DismissButton.IsHitTestVisible = false;
            appearance = _appearance ?? appearance;
            int outro = Voidstrap.UI.NotificationStyle.Length(appearance, false);
            if (
                !(
                    outro > 0
                    && appearance.Outro == NotificationMotion.Slide
                    && Voidstrap.UI.NativeSlide.Supported
                    && SlideWindow(appearance, false, outro)
                )
            )
            {
                BeginCachedAnimation();
                Voidstrap.UI.NotificationStyle.Play(
                    NotificationRoot,
                    RootTranslate,
                    RootScale,
                    appearance,
                    new Size(Math.Max(1, ActualWidth), Math.Max(1, ActualHeight)),
                    false
                );
            }
            if (outro > 0)
                await Task.Delay(outro, token);
        }
        catch (OperationCanceledException)
        {
            if (PortableOverlay.Active)
                App.Logger.WriteLine(
                    "NotificationWindow",
                    item.Token.IsCancellationRequested ? "Notification cancelled because its session ended" : "Notification cancelled"
                );
        }
        finally
        {
            SetMoving(false);
            RobloxWindowTracker.Changed -= OnNotificationBoundsChanged;
            lock (Presenting)
                Presenting.Remove(this);
            _presenting = false;
            _hoverTimer?.Stop();
            if (!_closed)
            {
                EndCachedAnimation();
                Hide();
                _nativeSlide?.Stop(true);
                NotificationRoot.BeginAnimation(OpacityProperty, null);
                RootTranslate.BeginAnimation(TranslateTransform.XProperty, null);
                RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                RootScale.ScaleX = RootScale.ScaleY = 1;
                NotificationRoot.Opacity = 0;
                SetImage(null);
                NotificationTitle.Text = string.Empty;
                NotificationText.Inlines.Clear();
            }
        }
    }

    private static async Task<bool> WaitForGameAsync(CancellationToken token)
    {
        if (!OverlayHub.InGame)
            return true;
        long until = Environment.TickCount64 + GameReturnMs;
        while (RobloxWindowTracker.Current is not { Valid: true, Foreground: true })
        {
            if (!OverlayHub.InGame || Environment.TickCount64 >= until)
                return false;
            await Task.Delay(GameCheckMs, token);
        }
        return true;
    }

    // Applied on every notification so changes in the notification settings show on the next one
    internal static void RefreshPresenting()
    {
        NotificationWindow[] windows;
        lock (Presenting)
            windows = Presenting.ToArray();
        foreach (NotificationWindow window in windows)
            window.ApplyLiveAppearance();
    }

    private void ApplyLiveAppearance()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ApplyLiveAppearance));
            return;
        }
        if (_closed || !_presenting || _dismissRequested || _nativeSlide?.IsRunning == true)
            return;
        NotificationAppearance appearance = Voidstrap.UI.NotificationStyle.Current;
        if (PinTopRight)
        {
            appearance = appearance.Copy();
            appearance.Horizontal = 100;
            appearance.Vertical = 0;
        }
        _appearance = appearance;
        UseCornerLayout(appearance, _kind);
        UpdateLayout();
        PlaceWindowsNotification(RobloxWindowTracker.Current);
    }

    internal void ReplaceNotification(string title, string message, System.Windows.Media.Imaging.BitmapSource? image, Voidstrap.UI.NotificationKind kind)
    {
        if (_closed)
            return;
        _queue.Clear();
        if (_presenting)
            _dismissRequested = true;
        ShowNotification(title, message, image, 5.0, null, string.Empty, default, kind);
    }

    private void UseCornerLayout(NotificationAppearance appearance, Voidstrap.UI.NotificationKind kind)
    {
        // The whole card fades as one with its shadow, the window itself clips it at the screen edge
        NotificationBorder.BeginAnimation(OpacityProperty, null);
        NotificationBorder.Opacity = 1;
        NotificationRoot.Margin = Voidstrap.UI.NotificationStyle.ShadowMargins(appearance);
        NotificationRoot.ClipToBounds = false;
        NotificationBorder.Effect = null;
        NotificationBorder.CornerRadius = Voidstrap.UI.NotificationStyle.Corners(appearance);
        Voidstrap.UI.NotificationStyle.FillShadow(CardShadow, NotificationBorder.CornerRadius, appearance);
        NotificationBorder.BorderThickness = Voidstrap.UI.NotificationStyle.Borders(appearance);
        NotificationBorder.Background = Voidstrap.UI.NotificationStyle.Background(this, appearance);
        // Laid out at the normal width and scaled as a whole, so everything keeps its proportions
        NotificationBorder.Width = appearance.SafeCardWidth;
        double scale = appearance.SafeScale;
        NotificationBorder.LayoutTransform = Math.Abs(scale - 1) < 0.001 ? Transform.Identity : new ScaleTransform(scale, scale);
        double text = appearance.SafeTextScale;
        NotificationHeaderText.FontSize = 11 * text;
        NotificationStatus.FontSize = 12 * text;
        NotificationTitle.FontSize = 14 * text;
        NotificationText.FontSize = 12 * text;
        NotificationText.MaxHeight = 64 * text;
        bool header =
            kind != Voidstrap.UI.NotificationKind.General && appearance.ShowsHeader(kind == Voidstrap.UI.NotificationKind.Friends);
        NotificationHeader.Visibility = header ? Visibility.Visible : Visibility.Collapsed;
        Width = appearance.SafeWidth + NotificationRoot.Margin.Left + NotificationRoot.Margin.Right;
        SizeToContent = SizeToContent.Height;
    }

    // While the card only moves and fades, it is rendered once into a bitmap at the screen's scale
    // and that bitmap is composited each frame instead of laying out and drawing the text again
    private void BeginCachedAnimation()
    {
        if (PortableOverlay.Active)
            return;
        // Cached on the root so the card and its shadow are drawn once, the blur is not redone every frame
        if (NotificationRoot.CacheMode is BitmapCache)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        NotificationRoot.CacheMode = new BitmapCache(Math.Max(dpi.DpiScaleX, dpi.DpiScaleY)) { SnapsToDevicePixels = true };
    }

    private void EndCachedAnimation() => NotificationRoot.CacheMode = null;

    // Roblox can keep the mouse to itself, so hover and the close click are read from the real cursor
    // position while a notification is up instead of relying only on mouse messages reaching this window
    private void OnHoverTick(object? sender, EventArgs e)
    {
        if (_closed || !_presenting || _dismissRequested || !IsVisible)
            return;
        if (PortableOverlay.Active)
        {
            UpdatePortableHover();
            return;
        }
        IntPtr handle = _notificationHandle;
        if (handle == IntPtr.Zero || !GetCursorPos(out NativePoint cursor) || !GetWindowRect(handle, out NativeRect window))
            return;
        // The window also holds the shadow, so only the card's own rectangle inside it counts as hovering
        DpiScale hoverDpi = PortableOverlay.Scale(this);
        Thickness shadow = NotificationRoot.Margin;
        bool insideRect =
            cursor.X >= window.Left + shadow.Left * hoverDpi.DpiScaleX
            && cursor.X < window.Right - shadow.Right * hoverDpi.DpiScaleX
            && cursor.Y >= window.Top + shadow.Top * hoverDpi.DpiScaleY
            && cursor.Y < window.Bottom - shadow.Bottom * hoverDpi.DpiScaleY;
        bool hovered = IsMouseOver || insideRect;
        if (!_hoverLogged)
        {
            _hoverLogged = true;
            CursorInfo info = new() { Size = System.Runtime.InteropServices.Marshal.SizeOf<CursorInfo>() };
            bool showing = GetCursorInfo(ref info) && (info.Flags & 1) != 0;
            IntPtr under = GetAncestor(WindowFromPoint(cursor), 2);
            App.Logger.WriteLine(
                "NotificationWindow",
                $"Hover tracking started, notification at {window.Left},{window.Top} to {window.Right},{window.Bottom}, cursor at {cursor.X},{cursor.Y}, cursor {(showing ? "visible" : "hidden by the game")}, window under cursor is {(under == handle ? "the notification" : "another window")}"
            );
        }
        if (hovered != _hovered)
        {
            _hovered = hovered;
            SetDismissVisible(hovered && (_appearance?.CloseButtonOnHover ?? true), true);
            // Logged once each way per notification, moving in and out would otherwise fill the log
            if (hovered ? !_hoverSeen : !_leaveLogged)
            {
                if (hovered)
                    _hoverSeen = true;
                else
                    _leaveLogged = true;
                App.Logger.WriteLine(
                    "NotificationWindow",
                    hovered
                        ? $"Pointer entered the notification at {cursor.X},{cursor.Y}, showing the close button"
                        : "Pointer left the notification, hiding the close button"
                );
            }
        }
        bool hot = hovered && (_appearance?.CloseButtonOnHover ?? true) && DismissContains(window, cursor);
        if (hot != _dismissHot)
        {
            _dismissHot = hot;
            if (hot)
                DismissButton.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            else
                DismissButton.Background = Brushes.Transparent;
        }
        bool down = IsLeftButtonDown();
        if (hot && down && !_buttonWasDown)
            _dismissRequested = true;
        _buttonWasDown = down;
    }

    // The close button's bounds are taken relative to this window and offset by the native window rectangle,
    // so they line up with the cursor whatever the DPI or how the window was moved
    private bool DismissContains(NativeRect window, NativePoint cursor)
    {
        if (DismissButton.ActualWidth <= 0 || DismissButton.ActualHeight <= 0)
            return false;
        try
        {
            Rect bounds = DismissButton
                .TransformToAncestor(this)
                .TransformBounds(new Rect(0, 0, DismissButton.ActualWidth, DismissButton.ActualHeight));
            DpiScale dpi = PortableOverlay.Scale(this);
            // A few pixels of slack make the small icon easy to hit
            double slack = 4;
            double left = window.Left + (bounds.Left - slack) * dpi.DpiScaleX;
            double top = window.Top + (bounds.Top - slack) * dpi.DpiScaleY;
            double right = window.Left + (bounds.Right + slack) * dpi.DpiScaleX;
            double bottom = window.Top + (bounds.Bottom + slack) * dpi.DpiScaleY;
            return cursor.X >= left && cursor.X < right && cursor.Y >= top && cursor.Y < bottom;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void UpdatePortableHover()
    {
        bool hover = IsMouseOver;
        bool down = false;
        bool hot = DismissButton.IsMouseOver;
        Point? pointer = null;
        if (
            Voidstrap.Utility.Platform.UsesLinuxHost
            && Voidstrap.Platform.Linux.LinuxWindowInterop.TryGetPointerPosition(out int x, out int y, out down)
        )
            pointer = new Point(x - Left, y - Top);
        else if (Voidstrap.Utility.Platform.IsMacOS && Voidstrap.Platform.MacOS.MacOSOverlayWindow.IsWindow(_notificationHandle))
        {
            Voidstrap.Platform.MacOS.MacOSWindow.Rect frame = Voidstrap.Platform.MacOS.MacOSWindow.GetFrame(_notificationHandle);
            (double mouseX, double mouseY) = Voidstrap.Platform.MacOS.MacOSWindow.MouseLocation();
            down = Voidstrap.Platform.MacOS.MacOSWebView.IsLeftMouseDown();
            pointer = new Point(mouseX - frame.X, frame.Y + frame.Height - mouseY);
        }
        if (pointer is Point point)
        {
            Thickness shadow = NotificationRoot.Margin;
            hover =
                point.X >= shadow.Left
                && point.Y >= shadow.Top
                && point.X < ActualWidth - shadow.Right
                && point.Y < ActualHeight - shadow.Bottom;
            Rect close = DismissButton
                .TransformToAncestor(this)
                .TransformBounds(new Rect(0, 0, DismissButton.ActualWidth, DismissButton.ActualHeight));
            hot = hover && close.Contains(point);
            if (!_hoverLogged)
            {
                _hoverLogged = true;
                App.Logger.WriteLine(
                    "NotificationWindow",
                    $"Hover tracking started, pointer at {point.X:0},{point.Y:0} inside a {ActualWidth:0}x{ActualHeight:0} notification"
                );
            }
        }
        else if (!_hoverLogged)
        {
            _hoverLogged = true;
            App.Logger.WriteLine("NotificationWindow", "Hover tracking has no native pointer position for this notification");
        }
        if (_hovered != hover)
        {
            _hovered = hover;
            SetDismissVisible(hover && (_appearance?.CloseButtonOnHover ?? true), true);
            if (hover ? !_hoverSeen : !_leaveLogged)
            {
                if (hover)
                    _hoverSeen = true;
                else
                    _leaveLogged = true;
                App.Logger.WriteLine(
                    "NotificationWindow",
                    hover
                        ? "Pointer entered the notification, showing the close button"
                        : "Pointer left the notification, hiding the close button"
                );
            }
        }
        if (hot && down && !_buttonWasDown && (_appearance?.CloseButtonOnHover ?? true))
        {
            _dismissRequested = true;
            ReturnFocusToRoblox();
        }
        _buttonWasDown = down;
    }

    private static void ReturnFocusToRoblox()
    {
        if (!Voidstrap.Utility.Platform.IsMacOS)
            return;
        int roblox = RobloxWindowTracker.MacProcessId;
        if (roblox > 0 && Voidstrap.Platform.MacOS.MacOSApplication.IsActive())
        {
            Interlocked.Exchange(ref _focusReturnedTicks, Environment.TickCount64);
            bool returned = Voidstrap.Platform.MacOS.MacOSOverlayWindow.ActivateProcess(roblox);
            App.Logger.Write(
                returned ? LogSeverity.Info : LogSeverity.Warning,
                "NotificationWindow",
                returned
                    ? "Returned focus to Roblox after the notification took it"
                    : "Could not return focus to Roblox after the notification took it"
            );
        }
    }

    private static bool IsReturningFocus()
    {
        if (!Voidstrap.Utility.Platform.IsMacOS)
            return false;
        return Environment.TickCount64 - Interlocked.Read(ref _focusReturnedTicks) < 1000
            || Voidstrap.Platform.MacOS.MacOSApplication.IsActive();
    }

    private void OnNotificationMouse(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_closed && _presenting)
            OnHoverTick(null, EventArgs.Empty);
    }

    private static bool IsLeftButtonDown() =>
        Voidstrap.Utility.Platform.IsWindows
            ? (GetAsyncKeyState(0x01) & 0x8000) != 0
            : Voidstrap.Utility.Platform.IsMacOS && Voidstrap.Platform.MacOS.MacOSWebView.IsLeftMouseDown();

    private void SetDismissVisible(bool visible, bool animate)
    {
        DismissButton.IsHitTestVisible = visible;
        DismissButton.BeginAnimation(OpacityProperty, null);
        if (!animate || !SystemParameters.ClientAreaAnimation)
        {
            DismissButton.Opacity = visible ? 1 : 0;
            return;
        }
        DoubleAnimation fade = new(visible ? 1 : 0, new Duration(TimeSpan.FromMilliseconds(140)))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Timeline.SetDesiredFrameRate(fade, AnimationFrameRate);
        DismissButton.BeginAnimation(OpacityProperty, fade);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out NativePoint point);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Cursor;
        public NativePoint Position;
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial IntPtr WindowFromPoint(NativePoint point);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetCursorInfo(ref CursorInfo info);

    private void OnDismissNotification(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _dismissRequested = true;
        e.Handled = true;
    }

    private void OnNotificationBoundsChanged(object? sender, RobloxWindowRect bounds)
    {
        if (_closed || !_presenting || Dispatcher.HasShutdownStarted)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnNotificationBoundsChanged(sender, bounds)));
            return;
        }
        if (!bounds.Valid || (!bounds.Foreground && !IsReturningFocus()))
        {
            if (_presenting && !_dismissRequested && PortableOverlay.Active)
                App.Logger.WriteLine(
                    "NotificationWindow",
                    bounds.Valid ? "Notification hidden because Roblox lost focus" : "Notification hidden because the Roblox window is gone"
                );
            _dismissRequested = true;
            Hide();
            return;
        }
        // Mid slide the window is where the slide put it, it is placed again once it has arrived
        if (_nativeSlide?.IsRunning == true)
            return;
        PlaceWindowsNotification(bounds);
    }

    private void OnNotificationSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_closed || !_presenting || _nativeSlide?.IsRunning == true || !e.HeightChanged)
            return;
        PlaceWindowsNotification(RobloxWindowTracker.Current);
    }

    // Slides the window in from, or out to, the edge nearest to it, clipped to the game so it comes out of the edge
    private bool SlideWindow(NotificationAppearance appearance, bool intro, int milliseconds)
    {
        _nativeSlide ??= new Voidstrap.UI.NativeSlide(this);
        if (_nativeSlide.CurrentPosition() is not Point home || _area.Width <= 0 || _area.Height <= 0)
            return false;
        DpiScale dpi = PortableOverlay.Scale(this);
        double width = Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        double height = Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        Vector direction = Voidstrap.UI.NotificationStyle.SlideDirection(appearance);
        Point away =
            direction.Y > 0 ? new Point(home.X, _area.Y + _area.Height)
            : direction.Y < 0 ? new Point(home.X, _area.Y - height)
            : direction.X > 0 ? new Point(_area.X + _area.Width, home.Y)
            : new Point(_area.X - width, home.Y);
        return intro
            ? _nativeSlide.Start(away, home, _area, TimeSpan.FromMilliseconds(milliseconds), true, null)
            : _nativeSlide.Start(home, away, _area, TimeSpan.FromMilliseconds(milliseconds), false, null);
    }

    private void PlaceWindowsNotification(RobloxWindowRect bounds)
    {
        IntPtr handle = PortableOverlay.Active ? PortableOverlay.Handle(this) : new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int width = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
        int right;
        int bottom;
        int areaLeft;
        int areaTop;
        if (bounds.Valid)
        {
            // Bottom right corner of the game's client area, touching both edges
            areaLeft = bounds.Left;
            areaTop = bounds.Top;
            right = bounds.Left + bounds.Width;
            bottom = bounds.Top + bounds.Height;
        }
        else
        {
            Rect work = SystemParameters.WorkArea;
            areaLeft = (int)Math.Round(work.Left * dpi.DpiScaleX);
            areaTop = (int)Math.Round(work.Top * dpi.DpiScaleY);
            right = (int)Math.Round(work.Right * dpi.DpiScaleX);
            bottom = (int)Math.Round(work.Bottom * dpi.DpiScaleY);
        }
        _area = new Int32Rect(areaLeft, areaTop, Math.Max(0, right - areaLeft), Math.Max(0, bottom - areaTop));
        NotificationAppearance appearance = _appearance ?? Voidstrap.UI.NotificationStyle.Current;
        double gap = appearance.SafeEdgeSpacing * dpi.DpiScaleX;
        // Placed by the card, then the window is pushed out by the shadow room around it
        Thickness shadow = NotificationRoot.Margin;
        int shadowLeft = (int)Math.Round(shadow.Left * dpi.DpiScaleX);
        int shadowTop = (int)Math.Round(shadow.Top * dpi.DpiScaleY);
        int cardWidth = width - shadowLeft - (int)Math.Round(shadow.Right * dpi.DpiScaleX);
        int cardHeight = height - shadowTop - (int)Math.Round(shadow.Bottom * dpi.DpiScaleY);
        Point spot = Voidstrap.UI.NotificationStyle.Place(appearance, right - areaLeft, bottom - areaTop, cardWidth, cardHeight, gap);
        int left = Math.Max(areaLeft, areaLeft + (int)Math.Round(spot.X));
        int top = Math.Max(areaTop, areaTop + (int)Math.Round(spot.Y));
        if (PinTopRight)
            top = BelowOtherNotifications(handle, left, top, cardWidth, cardHeight, (int)Math.Round(gap));
        if (PortableOverlay.Active)
        {
            double placeLeft = Math.Clamp(left - shadowLeft, areaLeft, Math.Max(areaLeft, right - width));
            double placeTop = Math.Clamp(top - shadowTop, areaTop, Math.Max(areaTop, bottom - height));
            if (_placeLogs < 12 && (placeLeft != _lastPlaceLeft || placeTop != _lastPlaceTop))
            {
                _placeLogs++;
                App.Logger.WriteLine(
                    "NotificationWindow",
                    $"Placed at {placeLeft:0},{placeTop:0} size {width}x{height} in area {areaLeft},{areaTop} {right - areaLeft}x{bottom - areaTop}"
                );
            }
            _lastPlaceLeft = placeLeft;
            _lastPlaceTop = placeTop;
            PortableOverlay.Place(this, placeLeft, placeTop, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
            return;
        }
        Interop.SetWindowPos(
            handle,
            IntPtr.Zero,
            left - shadowLeft,
            top - shadowTop,
            0,
            0,
            Interop.SWP_NOSIZE | Interop.SWP_NOZORDER | Interop.SWP_NOACTIVATE
        );
    }

    private int BelowOtherNotifications(IntPtr self, int left, int top, int cardWidth, int cardHeight, int gap)
    {
        NotificationWindow[] others;
        lock (Presenting)
            others = Presenting.Where(window => !ReferenceEquals(window, this)).ToArray();
        bool moved = true;
        int guard = 0;
        while (moved && guard++ < 8)
        {
            moved = false;
            foreach (NotificationWindow other in others)
            {
                IntPtr handle = other._notificationHandle;
                if (handle == IntPtr.Zero || handle == self || !GetWindowRect(handle, out NativeRect rect))
                    continue;
                Thickness shadow = other.NotificationRoot.Margin;
                DpiScale dpi = PortableOverlay.Scale(other);
                int otherLeft = rect.Left + (int)Math.Round(shadow.Left * dpi.DpiScaleX);
                int otherTop = rect.Top + (int)Math.Round(shadow.Top * dpi.DpiScaleY);
                int otherRight = rect.Right - (int)Math.Round(shadow.Right * dpi.DpiScaleX);
                int otherBottom = rect.Bottom - (int)Math.Round(shadow.Bottom * dpi.DpiScaleY);
                bool overlaps = left < otherRight && left + cardWidth > otherLeft && top < otherBottom && top + cardHeight > otherTop;
                if (!overlaps)
                    continue;
                top = otherBottom + gap;
                moved = true;
            }
        }
        return top;
    }

    private void ReleaseWindowsPresentation()
    {
        _nativeSlide?.Stop(true);
        _presenting = false;
        _dismissRequested = true;
        DismissButton.MouseLeftButtonDown -= OnDismissNotification;
        MouseMove -= OnNotificationMouse;
        MouseLeave -= OnNotificationMouse;
        SizeChanged -= OnNotificationSizeChanged;
        if (_hoverTimer != null)
        {
            _hoverTimer.Stop();
            _hoverTimer.Tick -= OnHoverTick;
            _hoverTimer = null;
        }
        _notificationTracker?.Dispose();
        _notificationTracker = null;
        OverlayDiagnostics.UnregisterOverlayHandle(_notificationHandle);
        _notificationHandle = IntPtr.Zero;
    }
}
