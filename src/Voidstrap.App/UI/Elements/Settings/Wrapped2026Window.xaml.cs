using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;

namespace Voidstrap.UI.Elements.Settings;

public partial class Wrapped2026Window : Window
{
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopmost = new(-1);

    private static readonly SolidColorBrush TextPrimaryBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TextSecondaryBrush = CreateFrozenBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TextMutedBrush = CreateFrozenBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush InkBrush = CreateFrozenBrush(Color.FromRgb(0x0B, 0x07, 0x16));
    private static readonly SolidColorBrush GlassBrush = CreateFrozenBrush(Color.FromArgb(0x17, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush GlassStrongBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush GlassBorderBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush TrackBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    private sealed record Palette(Color BaseA, Color BaseB, Color BlobA, Color BlobB, Color BlobC, Color Accent);

    private sealed record SlideEntry(string Key, Func<FrameworkElement> Builder);

    private static readonly Palette DefaultPalette = new(Hex(0x0B0620), Hex(0x1A0B3D), Hex(0x7C3AED), Hex(0x2563EB), Hex(0xDB2777), Hex(0xC4B5FD));

    private static readonly Dictionary<string, Palette> Palettes = new()
    {
        ["welcome"] = DefaultPalette,
        ["empty_year"] = new(Hex(0x0E0E14), Hex(0x1C1C28), Hex(0x64748B), Hex(0x6366F1), Hex(0x334155), Hex(0xCBD5E1)),
        ["hero"] = new(Hex(0x1A0514), Hex(0x3B0A2A), Hex(0xF43F5E), Hex(0xF97316), Hex(0xA21CAF), Hex(0xFDA4AF)),
        ["experiences"] = new(Hex(0x031A1F), Hex(0x06323A), Hex(0x14B8A6), Hex(0x0EA5E9), Hex(0x6366F1), Hex(0x5EEAD4)),
        ["account_age"] = new(Hex(0x1A1203), Hex(0x3A2606), Hex(0xF59E0B), Hex(0xEF4444), Hex(0xEAB308), Hex(0xFCD34D)),
        ["badge"] = new(Hex(0x140F02), Hex(0x2E2205), Hex(0xEAB308), Hex(0xF59E0B), Hex(0x84CC16), Hex(0xFDE68A)),
        ["friends_intro"] = new(Hex(0x12061A), Hex(0x24082E), Hex(0xC026D3), Hex(0x7C3AED), Hex(0xEC4899), Hex(0xF0ABFC)),
        ["squad"] = new(Hex(0x1A0610), Hex(0x3A0B22), Hex(0xEC4899), Hex(0xF43F5E), Hex(0x8B5CF6), Hex(0xF9A8D4)),
        ["sidekick"] = new(Hex(0x1A0A05), Hex(0x3A160A), Hex(0xFB923C), Hex(0xF43F5E), Hex(0xFACC15), Hex(0xFDBA74)),
        ["identity"] = new(Hex(0x031420), Hex(0x062A40), Hex(0x06B6D4), Hex(0x3B82F6), Hex(0x22C55E), Hex(0x67E8F9)),
        ["summary"] = new(Hex(0x0B0620), Hex(0x1A0B3D), Hex(0x8B5CF6), Hex(0xEC4899), Hex(0x06B6D4), Hex(0xDDD6FE)),
    };

    private readonly Window? _ownerWindow;
    private readonly List<SlideEntry> _slides = new();
    private readonly List<Storyboard> _slideStoryboards = new();
    private readonly List<(TextBlock Target, long Goal, string Suffix)> _countTargets = new();
    private readonly List<Border> _progressSegments = new();
    private readonly List<Button> _slideButtons = new();
    private readonly DispatcherTimer _countTimer;
    private readonly bool _reducedMotion = LinuxUiPerformance.ReducedMotion;
    private Storyboard? _ambientStoryboard;
    private Storyboard? _loadingStoryboard;
    private SolidColorBrush _accentBrush = CreateFrozenBrush(DefaultPalette.Accent);
    private System.Drawing.Rectangle _pixelBounds;
    private IntPtr _hwnd;
    private CancellationTokenSource? _loadCts;
    private RobloxWrappedData? _data;
    private int _currentSlideIndex;
    private long _countStartTicks;
    private long _countPausedAtTicks;
    private bool _countPaused;
    private bool _closingAnimated;
    private bool _disposed;

    public bool IsClosing => _closingAnimated;

    public Wrapped2026Window(Window? ownerWindow)
    {
        _ownerWindow = ownerWindow;
        InitializeComponent();

        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            LinuxWindowMode.Attach(this);
        if (Voidstrap.Utility.Platform.IsMacOS)
            ShowInTaskbar = true;

        _countTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _countTimer.Tick += OnCountTimerTick;

        Title = string.Format(Strings.Ui_Wrapped_Title, App.WrappedYear);
        LoadingYearText.Text = string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear);
        FallbackBadgeText.Text = string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear);
        TopBarYearText.Text = string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear);
        LoadingStatusText.Text = string.Format(Strings.Ui_Wrapped_Loading, App.WrappedYear);

        ApplyInitialMonitorBounds(ownerWindow);

        if ((Voidstrap.Utility.Platform.IsWindows || Voidstrap.Utility.Platform.IsMacOS) && ownerWindow != null)
            Owner = ownerWindow;
        else if (!Voidstrap.Utility.Platform.IsWindows)
            LinuxDialogOwnership.Adopt(this);

        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            bool signInAvailable = Voidstrap.Utility.Platform.IsMacOS
                || (Voidstrap.Utility.Platform.UsesLinuxHost
                    && (LinuxRuntimeChoice.PlayerUsesRosemary || LinuxRuntimeChoice.PlayerUsesMocktail));
            FallbackSignInButton.Visibility = signInAvailable ? Visibility.Visible : Visibility.Collapsed;
        }

        SlideViewport.MouseLeftButtonUp += OnSlideViewportMouseUp;
        SourceInitialized += OnWindowSourceInitialized;
        DpiChanged += OnWindowDpiChanged;
        Loaded += OnWindowLoaded;
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += OnWindowClosed;
    }

    [LibraryImport("user32.dll", EntryPoint = "SetWindowPos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private static Color Hex(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private void ApplyInitialMonitorBounds(Window? owner)
    {
        IntPtr ownerHwnd = IntPtr.Zero;
        if (Voidstrap.Utility.Platform.IsWindows && owner != null)
            ownerHwnd = new WindowInteropHelper(owner).Handle;

        if (Voidstrap.Utility.Platform.IsWindows)
        {
            System.Windows.Forms.Screen? screen = ownerHwnd != IntPtr.Zero
                ? System.Windows.Forms.Screen.FromHandle(ownerHwnd)
                : System.Windows.Forms.Screen.PrimaryScreen;
            _pixelBounds = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1280, 800);
        }
        else
        {
            nint macOwner = Voidstrap.Utility.Platform.IsMacOS && owner != null ? MacWindowMode.ResolveNativeWindow(owner) : 0;
            if (macOwner != 0)
            {
                Voidstrap.Platform.MacOS.MacOSWindow.Rect macWork = Voidstrap.Platform.MacOS.MacOSWindow.GetWorkArea(macOwner);
                _pixelBounds = new System.Drawing.Rectangle(
                    (int)Math.Round(macWork.X),
                    (int)Math.Round(Voidstrap.Platform.MacOS.MacOSWindow.PrimaryScreenHeight() - macWork.Y - macWork.Height),
                    Math.Max(640, (int)Math.Round(macWork.Width)),
                    Math.Max(480, (int)Math.Round(macWork.Height))
                );
            }
            else
            {
                Rect work = SystemParameters.WorkArea;
                _pixelBounds = new System.Drawing.Rectangle(
                    (int)Math.Round(work.Left),
                    (int)Math.Round(work.Top),
                    Math.Max(640, (int)Math.Round(work.Width)),
                    Math.Max(480, (int)Math.Round(work.Height))
                );
            }
        }

        DpiScale dpi = owner != null ? PortableOverlay.Scale(owner) : new DpiScale(1, 1);
        double scaleX = Voidstrap.Utility.Platform.IsWindows && dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = Voidstrap.Utility.Platform.IsWindows && dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        Left = _pixelBounds.Left / scaleX;
        Top = _pixelBounds.Top / scaleY;
        Width = Math.Max(640, _pixelBounds.Width / scaleX);
        Height = Math.Max(480, _pixelBounds.Height / scaleY);
    }

    private void PositionOverTaskbar()
    {
        if (!Voidstrap.Utility.Platform.IsWindows || _hwnd == IntPtr.Zero || _pixelBounds.Width <= 0 || _pixelBounds.Height <= 0)
            return;
        SetWindowPos(_hwnd, HwndTopmost, _pixelBounds.Left, _pixelBounds.Top, _pixelBounds.Width, _pixelBounds.Height, SwpShowWindow);
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e)
    {
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Topmost = true;
            PositionOverTaskbar();
        }
        else if (Voidstrap.Utility.Platform.IsMacOS)
        {
            Topmost = true;
            nint native = MacWindowMode.ResolveNativeWindow(this);
            if (native != 0)
                Voidstrap.Platform.MacOS.MacOSWindow.SetFrame(native, Voidstrap.Platform.MacOS.MacOSWindow.GetWorkArea(native), false);
        }
    }

    private void OnWindowDpiChanged(object sender, DpiChangedEventArgs e)
    {
        if (_closingAnimated || _disposed)
            return;

        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            Rect work = SystemParameters.WorkArea;
            Width = Math.Max(640, work.Width);
            Height = Math.Max(480, work.Height);
            return;
        }

        double scaleX = e.NewDpi.DpiScaleX > 0 ? e.NewDpi.DpiScaleX : 1.0;
        double scaleY = e.NewDpi.DpiScaleY > 0 ? e.NewDpi.DpiScaleY : 1.0;
        Width = Math.Max(640, _pixelBounds.Width / scaleX);
        Height = Math.Max(480, _pixelBounds.Height / scaleY);
        PositionOverTaskbar();
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !LinuxWindowMode.IsFullscreen(this))
            LinuxWindowMode.ToggleFullscreen(this);

        if (!_reducedMotion)
        {
            StartAmbientMotion();
            if (!IsActive)
                _ambientStoryboard?.Pause(this);
        }
        AnimateDouble(RootViewport, OpacityProperty, 0, 1, _reducedMotion ? 120 : 420, new CubicEase { EasingMode = EasingMode.EaseOut });
        _ = LoadWrappedAsync(null);
        Focus();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_closingAnimated || _disposed)
            return;

        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = true;

        _ambientStoryboard?.Resume(this);
        _loadingStoryboard?.Resume(this);

        if (_countPaused)
        {
            _countPaused = false;
            _countStartTicks += Math.Max(0, Environment.TickCount64 - _countPausedAtTicks);
            _countTimer.Start();
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = false;

        _ambientStoryboard?.Pause(this);
        _loadingStoryboard?.Pause(this);
        if (_countTimer.IsEnabled)
        {
            _countTimer.Stop();
            _countPaused = true;
            _countPausedAtTicks = Environment.TickCount64;
        }
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Handled)
            return;

        if (e.Key == Key.Escape)
        {
            if (QuickLookupBar.Visibility == Visibility.Visible)
            {
                QuickLookupBar.Visibility = Visibility.Collapsed;
                Focus();
            }
            else
                BeginClose();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            return;
        if (Keyboard.FocusedElement is ButtonBase && (e.Key == Key.Space || e.Key == Key.Enter))
            return;
        if (SlideViewport.Visibility != Visibility.Visible)
            return;

        if (e.Key is Key.Right or Key.Space or Key.Enter or Key.PageDown)
        {
            AdvanceSlide();
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Back or Key.PageUp)
        {
            RetreatSlide();
            e.Handled = true;
        }
        else if (e.Key == Key.Home)
        {
            ShowSlide(0, -1);
            e.Handled = true;
        }
    }

    private void OnSlideViewportMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_slides.Count == 0 || e.OriginalSource is not DependencyObject source)
            return;
        for (DependencyObject? node = source; node != null && node != SlideViewport; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ButtonBase or System.Windows.Controls.TextBox)
                return;
        }
        Point p = e.GetPosition(SlideViewport);
        if (p.X < SlideViewport.ActualWidth * 0.3)
            RetreatSlide();
        else
            AdvanceSlide();
        e.Handled = true;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _disposed = true;

        SlideViewport.MouseLeftButtonUp -= OnSlideViewportMouseUp;
        SourceInitialized -= OnWindowSourceInitialized;
        DpiChanged -= OnWindowDpiChanged;
        Loaded -= OnWindowLoaded;
        Activated -= OnWindowActivated;
        Deactivated -= OnWindowDeactivated;
        PreviewKeyDown -= OnWindowPreviewKeyDown;
        Closed -= OnWindowClosed;

        StopCountTimer();
        _countTimer.Tick -= OnCountTimerTick;
        StopLoadingPulse();
        _ambientStoryboard?.Stop(this);
        _ambientStoryboard = null;
        ClearStoryboards();
        ClearProgress();
        ClearSlideButtons();
        _countTargets.Clear();
        _slides.Clear();

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }

        SlideHost.Content = null;
        SlideHostOut.Content = null;
    }

    private void StartAmbientMotion()
    {
        Storyboard sb = new() { RepeatBehavior = RepeatBehavior.Forever };
        AddDrift(sb, BlobATranslate, TranslateTransform.XProperty, -420, -260, 19);
        AddDrift(sb, BlobATranslate, TranslateTransform.YProperty, -260, -120, 23);
        AddDrift(sb, BlobAScale, ScaleTransform.ScaleXProperty, 1.0, 1.18, 17);
        AddDrift(sb, BlobAScale, ScaleTransform.ScaleYProperty, 1.0, 1.18, 17);
        AddDrift(sb, BlobBTranslate, TranslateTransform.XProperty, 460, 300, 21);
        AddDrift(sb, BlobBTranslate, TranslateTransform.YProperty, 240, 360, 18);
        AddDrift(sb, BlobBScale, ScaleTransform.ScaleXProperty, 1.1, 0.92, 20);
        AddDrift(sb, BlobBScale, ScaleTransform.ScaleYProperty, 1.1, 0.92, 20);
        AddDrift(sb, BlobCTranslate, TranslateTransform.XProperty, 180, -60, 25);
        AddDrift(sb, BlobCTranslate, TranslateTransform.YProperty, -320, -180, 16);
        sb.Begin(this, true);
        _ambientStoryboard = sb;
    }

    private static void AddDrift(Storyboard sb, DependencyObject target, DependencyProperty property, double from, double to, double seconds)
    {
        DoubleAnimation anim = new(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, new PropertyPath(property));
        sb.Children.Add(anim);
    }

    private void StartLoadingPulse()
    {
        StopLoadingPulse();
        if (_reducedMotion)
            return;
        Storyboard sb = new() { RepeatBehavior = RepeatBehavior.Forever };
        foreach (DependencyProperty prop in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            DoubleAnimation pulse = new(0.86, 1.18, TimeSpan.FromMilliseconds(1100))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            Storyboard.SetTarget(pulse, LoadingHaloScale);
            Storyboard.SetTargetProperty(pulse, new PropertyPath(prop));
            sb.Children.Add(pulse);
        }
        DoubleAnimation glow = new(0.35, 0.9, TimeSpan.FromMilliseconds(1100))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(glow, LoadingHalo);
        Storyboard.SetTargetProperty(glow, new PropertyPath(OpacityProperty));
        sb.Children.Add(glow);
        sb.Begin(this, true);
        if (!IsActive)
            sb.Pause(this);
        _loadingStoryboard = sb;
    }

    private void StopLoadingPulse()
    {
        _loadingStoryboard?.Stop(this);
        _loadingStoryboard = null;
    }

    private void ApplyPalette(Palette palette, int durationMs)
    {
        _accentBrush = CreateFrozenBrush(palette.Accent);
        AnimateStop(BaseStopA, palette.BaseA, durationMs);
        AnimateStop(BaseStopB, palette.BaseB, durationMs);
        AnimateStop(BlobAStop, palette.BlobA, durationMs);
        AnimateStop(BlobAEdge, Color.FromArgb(0, palette.BlobA.R, palette.BlobA.G, palette.BlobA.B), durationMs);
        AnimateStop(BlobBStop, palette.BlobB, durationMs);
        AnimateStop(BlobBEdge, Color.FromArgb(0, palette.BlobB.R, palette.BlobB.G, palette.BlobB.B), durationMs);
        AnimateStop(BlobCStop, palette.BlobC, durationMs);
        AnimateStop(BlobCEdge, Color.FromArgb(0, palette.BlobC.R, palette.BlobC.G, palette.BlobC.B), durationMs);
    }

    private void AnimateStop(GradientStop stop, Color to, int durationMs)
    {
        if (_reducedMotion || durationMs <= 0)
        {
            stop.BeginAnimation(GradientStop.ColorProperty, null);
            stop.Color = to;
            return;
        }
        ColorAnimation anim = new(to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        stop.BeginAnimation(GradientStop.ColorProperty, anim);
    }

    private async Task LoadWrappedAsync(string? explicitUserInput, bool forceRefresh = false)
    {
        const string LOG_IDENT = "Wrapped2026Window::LoadWrappedAsync";

        if (_closingAnimated || _disposed)
            return;

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
        }
        _loadCts = new CancellationTokenSource();
        CancellationToken token = _loadCts.Token;

        try
        {
            ResetSlideView();
            ApplyPalette(DefaultPalette, 600);
            SetViewState(loading: true, fallback: false);
            LoadingStatusText.Text = string.Format(Strings.Ui_Wrapped_Loading, App.WrappedYear);

            RobloxWrappedData result = await Task.Run(
                () => RobloxWrappedService.LoadAsync(explicitUserInput, token, forceRefresh),
                token
            ).ConfigureAwait(true);

            if (token.IsCancellationRequested || _disposed || _closingAnimated)
                return;

            _data = result;

            if (result.Status != WrappedLoadStatus.Ready)
            {
                FallbackTitle.Text = result.Status == WrappedLoadStatus.NeedsAccount
                    ? (Voidstrap.Utility.Platform.IsWindows ? Strings.Ui_Wrapped_ConnectTitle : Strings.Ui_Wrapped_LookupTitle)
                    : Strings.Ui_Wrapped_ProfileUnavailable;
                FallbackMessage.Text = result.StatusMessage;
                SetViewState(loading: false, fallback: true);
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusFallback));
                return;
            }

            string activeUserLabel = "@" + result.Username;
            ActiveUserPill.Content = activeUserLabel;
            AutomationProperties.SetName(ActiveUserPill, activeUserLabel);
            ActiveUserPill.Visibility = Visibility.Visible;
            QuickLookupBar.Visibility = Visibility.Collapsed;

            BuildSlideDeck(result);
            SetViewState(loading: false, fallback: false);
            ShowSlide(0, 0);
            Focus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            if (!_disposed && !token.IsCancellationRequested && !_closingAnimated)
            {
                FallbackTitle.Text = Strings.Ui_Wrapped_LoadFailedTitle;
                FallbackMessage.Text = Strings.Ui_Wrapped_LoadFailedMessage;
                SetViewState(loading: false, fallback: true);
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FocusFallback));
            }
        }
    }

    private void SetViewState(bool loading, bool fallback)
    {
        LoadingView.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        FallbackView.Visibility = fallback ? Visibility.Visible : Visibility.Collapsed;
        SlideViewport.Visibility = !loading && !fallback ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.IsEnabled = !loading;

        if (loading)
            StartLoadingPulse();
        else
            StopLoadingPulse();

        if (loading || fallback)
        {
            ActiveUserPill.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(ActiveUserPill, string.Empty);
            PrevButton.Visibility = Visibility.Hidden;
            NextButton.Visibility = Visibility.Hidden;
            NavHintText.Visibility = Visibility.Hidden;
            ClearProgress();
        }

        if (fallback)
            Reveal(FallbackView, 0, 24, 520);
    }

    private void FocusFallback()
    {
        if (FallbackView.IsVisible)
            FallbackLookupBox.Focus();
    }

    private void ResetSlideView()
    {
        StopCountTimer();
        ClearStoryboards();
        ClearSlideButtons();
        ClearProgress();
        _countTargets.Clear();
        _slides.Clear();
        _currentSlideIndex = 0;
        ResetTransitionState();
        SlideHost.Content = null;
        SlideHostOut.Content = null;
    }

    private void ResetTransitionState()
    {
        SlideHost.BeginAnimation(OpacityProperty, null);
        SlideScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        SlideScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        SlideHostOut.BeginAnimation(OpacityProperty, null);
        SlideOutScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        SlideOutScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        SlideOutTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SlideHost.Opacity = 1;
        SlideScale.ScaleX = SlideScale.ScaleY = 1;
        SlideTranslate.X = SlideTranslate.Y = 0;
        SlideHostOut.Opacity = 0;
        SlideOutScale.ScaleX = SlideOutScale.ScaleY = 1;
        SlideOutTranslate.X = 0;
    }

    private static bool HasYearData(RobloxWrappedData data) =>
        data.TotalHours2026 > 0
        || data.TotalSessions2026 > 0
        || data.Badges2026Count > 0
        || data.Purchases2026Count > 0
        || data.TopExperiences.Count > 0
        || data.Squad.Count > 0;

    private void BuildSlideDeck(RobloxWrappedData data)
    {
        _slides.Clear();
        _slides.Add(new SlideEntry("welcome", () => BuildWelcomeSlide(data)));

        if (!HasYearData(data))
        {
            _slides.Add(new SlideEntry("empty_year", BuildEmptyYearSlide));
            RebuildProgress();
            return;
        }

        if (data.HeroKind != WrappedHeroKind.None)
            _slides.Add(new SlideEntry("hero", () => BuildHeroStatSlide(data)));
        if (data.TopExperiences.Count > 0)
            _slides.Add(new SlideEntry("experiences", () => BuildExperiencesSlide(data)));
        if (data.AccountCreated.HasValue && data.HeroKind != WrappedHeroKind.AccountAge)
            _slides.Add(new SlideEntry("account_age", () => BuildAccountAgeSlide(data)));
        if (data.RarestBadge2026 != null)
            _slides.Add(new SlideEntry("badge", () => BuildRarestBadgeSlide(data)));
        if (data.Squad.Count > 0)
            _slides.Add(new SlideEntry("friends_intro", BuildFriendsIntroSlide));
        if (data.Squad.Count >= 2)
            _slides.Add(new SlideEntry("squad", () => BuildSquadSlide(data)));
        if (data.Sidekick != null)
            _slides.Add(new SlideEntry("sidekick", () => BuildSidekickSlide(data)));
        if (data.GroupCount > 0 || !string.IsNullOrEmpty(data.AvatarFullUrl))
            _slides.Add(new SlideEntry("identity", () => BuildIdentityAndGroupsSlide(data)));
        _slides.Add(new SlideEntry("summary", () => BuildSummarySlide(data)));

        RebuildProgress();
    }

    private void RebuildProgress()
    {
        ClearProgress();
        for (int i = 0; i < _slides.Count; i++)
        {
            Border fill = new()
            {
                Background = TextPrimaryBrush,
                CornerRadius = new CornerRadius(2),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = new ScaleTransform(0, 1),
            };
            Border track = new()
            {
                Height = 4,
                Margin = new Thickness(3, 0, 3, 0),
                CornerRadius = new CornerRadius(2),
                Background = TrackBrush,
                Child = fill,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Border hit = new()
            {
                Background = Brushes.Transparent,
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = i,
                Child = track,
            };
            hit.MouseLeftButtonUp += OnProgressSegmentClick;
            _progressSegments.Add(hit);
            ProgressPanel.Children.Add(hit);
        }
    }

    private void ClearProgress()
    {
        foreach (Border segment in _progressSegments)
            segment.MouseLeftButtonUp -= OnProgressSegmentClick;
        _progressSegments.Clear();
        ProgressPanel.Children.Clear();
    }

    private void OnProgressSegmentClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: int target } && target != _currentSlideIndex)
            ShowSlide(target, target > _currentSlideIndex ? 1 : -1);
        e.Handled = true;
    }

    private void UpdateProgress()
    {
        for (int i = 0; i < _progressSegments.Count; i++)
        {
            if (_progressSegments[i].Child is not Border { Child: Border { RenderTransform: ScaleTransform scale } })
                continue;
            double target = i <= _currentSlideIndex ? 1 : 0;
            if (i == _currentSlideIndex && !_reducedMotion)
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            else
            {
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                scale.ScaleX = target;
            }
        }
    }

    private void UpdateNavigationChrome()
    {
        bool isLast = _currentSlideIndex >= _slides.Count - 1;
        PrevButton.Visibility = _currentSlideIndex > 0 ? Visibility.Visible : Visibility.Hidden;
        NextButton.Visibility = _slides.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        NavHintText.Visibility = _currentSlideIndex == 0 && _slides.Count > 1 ? Visibility.Visible : Visibility.Hidden;
        NextButtonIcon.Symbol = isLast ? SymbolRegular.Checkmark24 : SymbolRegular.ChevronRight24;
        string nextLabel = isLast ? Strings.Common_Close : Strings.Ui_Wrapped_NextTooltip;
        NextButton.ToolTip = nextLabel;
        AutomationProperties.SetName(NextButton, nextLabel);
        UpdateProgress();
    }

    private void ShowSlide(int index, int direction)
    {
        const string LOG_IDENT = "Wrapped2026Window::ShowSlide";

        if (_slides.Count == 0)
            return;
        index = Math.Clamp(index, 0, _slides.Count - 1);
        _currentSlideIndex = index;

        StopCountTimer();
        ClearStoryboards();
        ClearSlideButtons();
        _countTargets.Clear();

        SlideEntry entry = _slides[index];
        ApplyPalette(Palettes.TryGetValue(entry.Key, out Palette? palette) ? palette : DefaultPalette, 900);
        UpdateNavigationChrome();

        FrameworkElement content;
        try
        {
            content = entry.Builder();
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            _countTargets.Clear();
            content = CreateText(Strings.Ui_Wrapped_LoadFailedMessage, 22, FontWeights.SemiBold, TextSecondaryBrush, 560);
            content.HorizontalAlignment = HorizontalAlignment.Center;
            content.VerticalAlignment = VerticalAlignment.Center;
        }

        object? previous = SlideHost.Content;
        ResetTransitionState();
        SlideHost.Content = content;

        if (!_reducedMotion)
        {
            if (previous != null && direction != 0)
            {
                SlideHost.Content = null;
                SlideHostOut.Content = previous;
                SlideHost.Content = content;
                SlideHostOut.Opacity = 1;
                IEasingFunction outEase = new CubicEase { EasingMode = EasingMode.EaseIn };
                DoubleAnimation fadeOut = new(1, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = outEase };
                fadeOut.Completed += OnSlideOutCompleted;
                SlideHostOut.BeginAnimation(OpacityProperty, fadeOut);
                AnimateDouble(SlideOutScale, ScaleTransform.ScaleXProperty, 1, 0.94, 240, outEase);
                AnimateDouble(SlideOutScale, ScaleTransform.ScaleYProperty, 1, 0.94, 240, outEase);
                AnimateDouble(SlideOutTranslate, TranslateTransform.XProperty, 0, -direction * 70, 240, outEase);
            }

            IEasingFunction inEase = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
            int delay = previous != null && direction != 0 ? 120 : 0;
            double startScale = direction == 0 ? 0.92 : 1.05;
            SlideHost.Opacity = 0;
            SlideScale.ScaleX = SlideScale.ScaleY = startScale;
            SlideTranslate.X = direction * 90;
            AnimateDouble(SlideHost, OpacityProperty, 0, 1, 520, inEase, delay);
            AnimateDouble(SlideScale, ScaleTransform.ScaleXProperty, startScale, 1, 720, inEase, delay);
            AnimateDouble(SlideScale, ScaleTransform.ScaleYProperty, startScale, 1, 720, inEase, delay);
            AnimateDouble(SlideTranslate, TranslateTransform.XProperty, direction * 90, 0, 720, inEase, delay);
        }

        if (_countTargets.Count == 0)
            return;

        if (_reducedMotion)
        {
            foreach ((TextBlock target, long goal, string suffix) in _countTargets)
                target.Text = goal.ToString("N0", CultureInfo.CurrentCulture) + suffix;
            _countTargets.Clear();
            return;
        }

        _countStartTicks = Environment.TickCount64 + 260;
        if (IsActive)
            _countTimer.Start();
        else
        {
            _countPaused = true;
            _countPausedAtTicks = Environment.TickCount64;
        }
    }

    private void OnSlideOutCompleted(object? sender, EventArgs e)
    {
        if (!_disposed && SlideHostOut.Opacity <= 0.01)
            SlideHostOut.Content = null;
    }

    private void AdvanceSlide()
    {
        if (_currentSlideIndex < _slides.Count - 1)
            ShowSlide(_currentSlideIndex + 1, 1);
        else
            BeginClose();
    }

    private void RetreatSlide()
    {
        if (_currentSlideIndex > 0)
            ShowSlide(_currentSlideIndex - 1, -1);
    }

    private FrameworkElement BuildEmptyYearSlide()
    {
        string[] lines =
        {
            string.Format(Strings.Ui_Wrapped_EmptyJoke1, App.WrappedYear),
            string.Format(Strings.Ui_Wrapped_EmptyJoke2, App.WrappedYear),
            string.Format(Strings.Ui_Wrapped_EmptyJoke3, App.WrappedYear),
            Strings.Ui_Wrapped_EmptyJoke4,
            string.Format(Strings.Ui_Wrapped_EmptyJoke5, App.WrappedYear),
            Strings.Ui_Wrapped_EmptyJoke6,
            string.Format(Strings.Ui_Wrapped_EmptyJoke7, App.WrappedYear),
            Strings.Ui_Wrapped_EmptyJoke8,
            Strings.Ui_Wrapped_EmptyJoke9,
            Strings.Ui_Wrapped_EmptyJoke10,
        };
        string subline = Random.Shared.Next(2) == 0
            ? string.Format(Strings.Ui_Wrapped_EmptyHint1, App.WrappedYear)
            : string.Format(Strings.Ui_Wrapped_EmptyHint2, App.WrappedYear);

        StackPanel root = CreateCenteredStack(680);
        root.Children.Add(Staggered(CreateIcon(SymbolRegular.Sparkle24, 64, _accentBrush, new Thickness(0, 0, 0, 22)), 0));
        root.Children.Add(Staggered(CreateEyebrowText(string.Format(Strings.Ui_Wrapped_ShortBrand, App.WrappedYear)), 1));
        root.Children.Add(Staggered(CreateDisplayText(lines[Random.Shared.Next(lines.Length)], 40, 660), 2));
        root.Children.Add(Staggered(CreateBody(subline, 18, 560, new Thickness(0, 16, 0, 0)), 3));
        return root;
    }

    private FrameworkElement BuildWelcomeSlide(RobloxWrappedData data)
    {
        StackPanel root = CreateCenteredStack(760);

        Grid avatar = new() { Width = 188, Height = 188, Margin = new Thickness(0, 0, 0, 28), HorizontalAlignment = HorizontalAlignment.Center };
        Ellipse halo = new()
        {
            Fill = new RadialGradientBrush(Color.FromArgb(0x80, _accentBrush.Color.R, _accentBrush.Color.G, _accentBrush.Color.B), Color.FromArgb(0, _accentBrush.Color.R, _accentBrush.Color.G, _accentBrush.Color.B)),
            Margin = new Thickness(-40),
            IsHitTestVisible = false,
        };
        avatar.Children.Add(halo);
        PulseForever(halo, 0.55, 1.0, 2400);
        avatar.Children.Add(CreateAvatarRing(data.HeadshotUrl, 188, SymbolRegular.Person24));
        root.Children.Add(Staggered(avatar, 0, 0.8));

        root.Children.Add(Staggered(CreateEyebrowText(string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear)), 1));

        StackPanel nameRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        TextBlock name = CreateDisplayText(data.DisplayLabel, 64, 700);
        name.TextWrapping = TextWrapping.NoWrap;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        nameRow.Children.Add(name);
        if (data.Verified)
            nameRow.Children.Add(CreateIcon(SymbolRegular.CheckmarkCircle24, 30, _accentBrush, new Thickness(12, 8, 0, 0)));
        root.Children.Add(Staggered(nameRow, 2));

        root.Children.Add(Staggered(CreateBody("@" + data.Username, 20, 700, new Thickness(0, 6, 0, 24)), 3));

        WrapPanel chips = new() { HorizontalAlignment = HorizontalAlignment.Center };
        if (data.AccountCreated.HasValue)
            chips.Children.Add(CreateChip(SymbolRegular.CalendarLtr24, string.Format(Strings.Ui_Wrapped_JoinedYear, data.AccountCreated.Value.ToLocalTime())));
        if (data.FriendsCount > 0)
            chips.Children.Add(CreateChip(SymbolRegular.People24, string.Format(Strings.Ui_Wrapped_FriendsCount, data.FriendsCount)));
        if (data.FollowersCount > 0)
            chips.Children.Add(CreateChip(SymbolRegular.Heart24, string.Format(Strings.Ui_Wrapped_FollowersCount, data.FollowersCount)));
        if (data.Premium)
            chips.Children.Add(CreateChip(SymbolRegular.Star24, Strings.Ui_Wrapped_Premium));
        if (chips.Children.Count > 0)
            root.Children.Add(Staggered(chips, 4));

        root.Children.Add(Staggered(CreateBody(Strings.Ui_Wrapped_PoweredBy, 14, 700, new Thickness(0, 26, 0, 0), TextMutedBrush), 5));
        return root;
    }

    private FrameworkElement BuildHeroStatSlide(RobloxWrappedData data)
    {
        string label;
        string subtitle;
        string tag;
        string footnote = string.Empty;
        switch (data.HeroKind)
        {
            case WrappedHeroKind.Badges:
            {
                int games = Math.Max(1, data.DistinctBadgeGames2026);
                label = string.Format(Strings.Ui_Wrapped_HeroBadgesLabel, App.WrappedYear);
                subtitle = data.PeakBadgeMonth2026 is >= 1 and <= 12
                    ? string.Format(Strings.Ui_Wrapped_HeroBadgesPeak, MonthName(data.PeakBadgeMonth2026), data.PeakBadgeMonthCount, games)
                    : string.Format(Strings.Ui_Wrapped_HeroBadgesSub, games, App.WrappedYear);
                tag = data.PeakBadgeMonth2026 is >= 1 and <= 12
                    ? MonthName(data.PeakBadgeMonth2026).ToUpper(CultureInfo.CurrentCulture)
                    : string.Format(Strings.Ui_Wrapped_HeroBadgesTag, App.WrappedYear);
                break;
            }
            case WrappedHeroKind.Hours:
                label = string.Format(Strings.Ui_Wrapped_HeroHoursLabel, App.WrappedYear);
                subtitle = string.Format(Strings.Ui_Wrapped_HeroHoursSub, data.TotalSessions2026, data.DaysPlayed2026, App.WrappedYear);
                tag = data.BestStreakDays2026 > 1
                    ? string.Format(Strings.Ui_Wrapped_HeroStreakTag, data.BestStreakDays2026)
                    : string.Format(Strings.Ui_Wrapped_HeroPlaytimeTag, App.WrappedYear);
                footnote = Strings.Ui_Wrapped_TrackedLocally;
                break;
            default:
                label = Strings.Ui_Wrapped_HeroAccountLabel;
                subtitle = data.AccountCreated.HasValue
                    ? string.Format(Strings.Ui_Wrapped_HeroAccountSub, data.AccountCreated.Value.ToLocalTime().ToString("D", CultureInfo.CurrentCulture), App.WrappedYear)
                    : string.Empty;
                tag = YearsTag(data.YearsOnRoblox);
                break;
        }

        StackPanel root = CreateCenteredStack(760);
        root.Children.Add(Staggered(CreateEyebrowText(label), 0));

        TextBlock bigNumber = new()
        {
            Text = "0",
            FontSize = 176,
            FontWeight = FontWeights.Black,
            Foreground = _accentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -10, 0, -6),
        };
        RegisterCountUp(bigNumber, data.HeroStatValue, data.HeroStatPlus ? "+" : string.Empty);
        root.Children.Add(Staggered(bigNumber, 1, 0.7));

        Border pill = CreatePill(tag);
        pill.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Margin = new Thickness(0, 8, 0, 18);
        root.Children.Add(Staggered(pill, 2));

        if (subtitle.Length > 0)
            root.Children.Add(Staggered(CreateBody(subtitle, 20, 560), 3));
        if (footnote.Length > 0)
            root.Children.Add(Staggered(CreateBody(footnote, 13, 560, new Thickness(0, 14, 0, 0), TextMutedBrush), 4));
        return root;
    }

    private FrameworkElement BuildExperiencesSlide(RobloxWrappedData data)
    {
        Grid grid = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(560) });

        StackPanel left = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock eyebrow = CreateEyebrowText(Strings.Ui_Wrapped_FavoriteTag);
        eyebrow.HorizontalAlignment = HorizontalAlignment.Left;
        left.Children.Add(Staggered(eyebrow, 0));
        TextBlock title = CreateDisplayText(Strings.Ui_Wrapped_Experiences, 56, 380);
        title.TextAlignment = TextAlignment.Left;
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.Foreground = _accentBrush;
        left.Children.Add(Staggered(title, 1));
        TextBlock sub = CreateBody(string.Format(Strings.Ui_Wrapped_ExperiencesSubtitle, App.WrappedYear), 18, 380, new Thickness(0, 12, 0, 0));
        sub.TextAlignment = TextAlignment.Left;
        sub.HorizontalAlignment = HorizontalAlignment.Left;
        left.Children.Add(Staggered(sub, 2));
        if (data.TopGenre.Length > 0)
        {
            Border genre = CreateChip(SymbolRegular.Games24, string.Format(Strings.Ui_Wrapped_TopGenre, data.TopGenre));
            genre.HorizontalAlignment = HorizontalAlignment.Left;
            genre.Margin = new Thickness(0, 22, 0, 0);
            left.Children.Add(Staggered(genre, 3));
        }
        grid.Children.Add(left);

        StackPanel right = new() { VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < data.TopExperiences.Count && i < 3; i++)
        {
            Border card = BuildExperienceCard(data.TopExperiences[i], i + 1);
            card.Margin = new Thickness(0, 0, 0, i < 2 ? 16 : 0);
            right.Children.Add(Staggered(card, i + 1, 1.0, 70));
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        return grid;
    }

    private static (string Primary, string Detail) DescribeExperience(WrappedExperience exp)
    {
        List<string> parts = new();
        if (exp.CreatorName.Length > 0)
            parts.Add(string.Format(Strings.Ui_Wrapped_ByCreator, exp.CreatorName));

        string primary;
        if (exp.Badges2026 > 0)
        {
            primary = string.Format(exp.Badges2026 == 1 ? Strings.Ui_Wrapped_BadgeOne : Strings.Ui_Wrapped_Badges, exp.Badges2026);
            if (exp.Sessions2026 > 0)
                parts.Add(string.Format(exp.Sessions2026 == 1 ? Strings.Ui_Wrapped_SessionOne : Strings.Ui_Wrapped_Sessions, exp.Sessions2026));
        }
        else if (exp.Sessions2026 > 0)
            primary = string.Format(exp.Sessions2026 == 1 ? Strings.Ui_Wrapped_SessionOne : Strings.Ui_Wrapped_Sessions, exp.Sessions2026);
        else
            primary = Strings.Ui_Wrapped_Played;

        if (exp.LikePercent >= 0)
            parts.Add(string.Format(Strings.Ui_Wrapped_LikedPercent, exp.LikePercent));
        return (primary, string.Join(" · ", parts));
    }

    private Border BuildExperienceCard(WrappedExperience exp, int rank)
    {
        bool first = rank == 1;
        (string primary, string detail) = DescribeExperience(exp);

        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        layout.Children.Add(new TextBlock
        {
            Text = rank.ToString(CultureInfo.CurrentCulture),
            FontSize = first ? 52 : 42,
            FontWeight = FontWeights.Black,
            Foreground = first ? _accentBrush : TextMutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });

        Border iconHost = new()
        {
            Width = first ? 92 : 76,
            Height = first ? 92 : 76,
            CornerRadius = new CornerRadius(18),
            Background = GlassStrongBrush,
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 18, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (exp.IconUrl.Length > 0)
        {
            Image icon = new() { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            DynamicRenderSystem.SetLazyImageSource(icon, exp.IconUrl);
            iconHost.Child = icon;
            iconHost.Clip = new RectangleGeometry(new Rect(0, 0, iconHost.Width, iconHost.Height), 18, 18);
        }
        else
            iconHost.Child = CreateIcon(SymbolRegular.Games24, 30, _accentBrush, new Thickness(0));
        Grid.SetColumn(iconHost, 1);
        layout.Children.Add(iconHost);

        StackPanel text = new() { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = exp.Name,
            FontSize = first ? 24 : 20,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = primary,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = _accentBrush,
            Margin = new Thickness(0, 4, 0, 0),
        });
        if (detail.Length > 0)
        {
            text.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 13,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0),
            });
        }
        Grid.SetColumn(text, 2);
        layout.Children.Add(text);

        return CreateGlassCard(layout, new Thickness(20, 16, 20, 16), first);
    }

    private FrameworkElement BuildAccountAgeSlide(RobloxWrappedData data)
    {
        DateTimeOffset created = data.AccountCreated!.Value;
        long days = Math.Max(1, (long)(DateTimeOffset.UtcNow - created).TotalDays);

        StackPanel root = CreateCenteredStack(720);
        root.Children.Add(Staggered(CreateEyebrowText(Strings.Ui_Wrapped_RobloxJourney), 0));

        TextBlock count = new()
        {
            Text = "0",
            FontSize = 150,
            FontWeight = FontWeights.Black,
            Foreground = _accentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -8, 0, -4),
        };
        RegisterCountUp(count, days, string.Empty);
        root.Children.Add(Staggered(count, 1, 0.7));
        root.Children.Add(Staggered(CreateEyebrowText(days == 1 ? Strings.Ui_Wrapped_DayOnRoblox : Strings.Ui_Wrapped_DaysOnRoblox), 2));

        Border pill = CreatePill(YearsTag(data.YearsOnRoblox));
        pill.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Margin = new Thickness(0, 18, 0, 18);
        root.Children.Add(Staggered(pill, 3));

        root.Children.Add(Staggered(CreateDisplayText(string.Format(Strings.Ui_Wrapped_JoinedDate, created.ToLocalTime()), 28, 700), 4));
        return root;
    }

    private static string YearsTag(int years) =>
        years <= 0 ? Strings.Ui_Wrapped_HeroNewTag
        : years == 1 ? string.Format(Strings.Ui_Wrapped_HeroYearTag, years)
        : string.Format(Strings.Ui_Wrapped_HeroYearsTagLong, years);

    private static string MonthName(int month) =>
        CultureInfo.CurrentUICulture.DateTimeFormat.GetMonthName(month);

    private static string FormatWinRate(double percent)
    {
        if (percent < 0.01)
            return (0.01).ToString("<0.##", CultureInfo.CurrentCulture) + "%";
        if (percent < 1)
            return percent.ToString("0.###", CultureInfo.CurrentCulture) + "%";
        if (percent < 10)
            return percent.ToString("0.##", CultureInfo.CurrentCulture) + "%";
        return percent.ToString("0.#", CultureInfo.CurrentCulture) + "%";
    }

    private FrameworkElement BuildRarestBadgeSlide(RobloxWrappedData data)
    {
        WrappedBadge badge = data.RarestBadge2026!;
        StackPanel root = CreateCenteredStack(720);
        root.Children.Add(Staggered(CreateEyebrowText(string.Format(Strings.Ui_Wrapped_RarestTrophy, App.WrappedYear)), 0));

        Grid medal = new() { Width = 200, Height = 200, Margin = new Thickness(0, 8, 0, 26), HorizontalAlignment = HorizontalAlignment.Center };
        Ellipse glow = new()
        {
            Margin = new Thickness(-60),
            Fill = new RadialGradientBrush(Color.FromArgb(0x99, _accentBrush.Color.R, _accentBrush.Color.G, _accentBrush.Color.B), Color.FromArgb(0, _accentBrush.Color.R, _accentBrush.Color.G, _accentBrush.Color.B)),
            IsHitTestVisible = false,
        };
        medal.Children.Add(glow);
        PulseForever(glow, 0.5, 1.0, 1800);
        medal.Children.Add(CreateAvatarRing(badge.IconUrl, 200, SymbolRegular.Ribbon24));
        root.Children.Add(Staggered(medal, 1, 0.6));

        bool winRateKnown = badge.WinRateKnown;
        string rarity = winRateKnown
            ? string.Format(Strings.Ui_Wrapped_WinRate, FormatWinRate(badge.WinRatePercent))
            : string.Format(Strings.Ui_Wrapped_Awarded, badge.AwardedCount);
        Border pill = CreatePill(rarity);
        pill.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Margin = new Thickness(0, 0, 0, 16);
        root.Children.Add(Staggered(pill, 2));

        root.Children.Add(Staggered(CreateDisplayText(badge.Name, 42, 700), 3));

        string gameLine = badge.GameName.Length > 0
            ? string.Format(Strings.Ui_Wrapped_UnlockedInGame, badge.GameName, badge.AwardedUtc.ToLocalTime())
            : string.Format(Strings.Ui_Wrapped_UnlockedOn, badge.AwardedUtc.ToLocalTime());
        root.Children.Add(Staggered(CreateBody(gameLine, 17, 640, new Thickness(0, 10, 0, 0)), 4));

        if (badge.Description.Length > 0)
        {
            TextBlock desc = CreateBody(badge.Description, 14, 560, new Thickness(0, 12, 0, 0), TextMutedBrush);
            desc.MaxHeight = 60;
            desc.TextTrimming = TextTrimming.CharacterEllipsis;
            root.Children.Add(Staggered(desc, 5));
        }
        return root;
    }

    private FrameworkElement BuildFriendsIntroSlide()
    {
        StackPanel root = CreateCenteredStack(760);
        root.Children.Add(Staggered(CreateIcon(SymbolRegular.Chat24, 56, _accentBrush, new Thickness(0, 0, 0, 24)), 0, 0.6));
        root.Children.Add(Staggered(CreateDisplayText(string.Format(Strings.Ui_Wrapped_FriendsIntroChats, App.WrappedYear), 46, 740), 1, 1.0, 160));
        return root;
    }

    private FrameworkElement BuildSquadSlide(RobloxWrappedData data)
    {
        StackPanel root = CreateCenteredStack(1000);
        root.Children.Add(Staggered(CreateEyebrowText(Strings.Ui_Wrapped_YourRoblox), 0));
        TextBlock title = CreateDisplayText(Strings.Ui_Wrapped_Squad, 72, 900);
        title.Foreground = _accentBrush;
        root.Children.Add(Staggered(title, 1));
        root.Children.Add(Staggered(CreateBody(Strings.Ui_Wrapped_SquadSubtitle, 18, 620, new Thickness(0, 8, 0, 34)), 2));

        StackPanel row = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        for (int i = 0; i < data.Squad.Count && i < 3; i++)
        {
            FrameworkElement card = BuildFriendCard(data.Squad[i], i == 0);
            card.Margin = new Thickness(14, i == 0 ? 0 : 26, 14, 0);
            row.Children.Add(Staggered(card, 3 + i, 0.85));
            FloatForever(card, 8 + i * 2, 2600 + i * 400, i * 350);
        }
        root.Children.Add(row);
        return root;
    }

    private FrameworkElement BuildFriendCard(WrappedFriend friend, bool highlight)
    {
        StackPanel stack = new() { Width = 196 };
        stack.Children.Add(CreateAvatarRing(friend.HeadshotUrl, 132, SymbolRegular.Person24));
        stack.Children.Add(new TextBlock
        {
            Text = friend.Label,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 14, 0, 2),
        });
        stack.Children.Add(new TextBlock
        {
            Text = "@" + friend.Username,
            FontSize = 13,
            Foreground = TextMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        string stat = FriendChatStat(friend);
        if (stat.Length > 0)
        {
            Border chip = CreateChip(SymbolRegular.Chat24, stat);
            chip.HorizontalAlignment = HorizontalAlignment.Center;
            chip.Margin = new Thickness(0, 12, 0, 0);
            stack.Children.Add(chip);
        }
        return CreateGlassCard(stack, new Thickness(18, 22, 18, 20), highlight);
    }

    private static string FriendChatStat(WrappedFriend friend)
    {
        if (friend.ChatMessages > 0)
        {
            string plus = friend.ChatMessagesCapped ? "+" : string.Empty;
            return string.Format(friend.ChatMessages == 1 ? Strings.Ui_Wrapped_MessageCount : Strings.Ui_Wrapped_MessagesCount, friend.ChatMessages, plus);
        }
        if (friend.ChatConversations > 0)
            return string.Format(friend.ChatConversations == 1 ? Strings.Ui_Wrapped_ChatCount : Strings.Ui_Wrapped_ChatsCount, friend.ChatConversations);
        return string.Empty;
    }

    private FrameworkElement BuildSidekickSlide(RobloxWrappedData data)
    {
        WrappedFriend sidekick = data.Sidekick!;
        StackPanel root = CreateCenteredStack(900);
        root.Children.Add(Staggered(CreateEyebrowText(Strings.Ui_Wrapped_YourRoblox), 0));
        TextBlock title = CreateDisplayText(Strings.Ui_Wrapped_Sidekick, 72, 880);
        title.Foreground = _accentBrush;
        root.Children.Add(Staggered(title, 1));

        Grid pair = new() { Width = 520, Height = 200, Margin = new Thickness(0, 26, 0, 22), HorizontalAlignment = HorizontalAlignment.Center };
        Line link = new()
        {
            X1 = 130,
            Y1 = 100,
            X2 = 390,
            Y2 = 100,
            Stroke = _accentBrush,
            StrokeThickness = 3,
            StrokeDashArray = new DoubleCollection { 2, 2.5 },
            StrokeDashCap = PenLineCap.Round,
            Opacity = 0.85,
        };
        pair.Children.Add(link);
        if (!_reducedMotion)
        {
            ScaleTransform linkScale = new(0, 1, 260, 100);
            link.RenderTransform = linkScale;
            Storyboard draw = new() { BeginTime = TimeSpan.FromMilliseconds(420) };
            DoubleAnimation grow = new(0, 1, TimeSpan.FromMilliseconds(700)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(grow, linkScale);
            Storyboard.SetTargetProperty(grow, new PropertyPath(ScaleTransform.ScaleXProperty));
            draw.Children.Add(grow);
            draw.Begin();
            _slideStoryboards.Add(draw);
        }

        FrameworkElement self = CreateAvatarRing(data.HeadshotUrl, 170, SymbolRegular.Person24);
        self.HorizontalAlignment = HorizontalAlignment.Left;
        pair.Children.Add(Staggered(self, 2, 0.8));
        FrameworkElement friend = CreateAvatarRing(sidekick.HeadshotUrl, 170, SymbolRegular.Person24);
        friend.HorizontalAlignment = HorizontalAlignment.Right;
        pair.Children.Add(Staggered(friend, 3, 0.8));
        Border heart = new()
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = _accentBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = CreateIcon(SymbolRegular.Heart24, 24, InkBrush, new Thickness(0)),
        };
        pair.Children.Add(Staggered(heart, 5, 0.3));
        root.Children.Add(pair);

        root.Children.Add(Staggered(CreateDisplayText(sidekick.Label, 36, 760), 4));
        string sub = sidekick.Nickname.Length > 0 ? "@" + sidekick.Username + " · " + sidekick.Nickname : "@" + sidekick.Username;
        root.Children.Add(Staggered(CreateBody(sub, 16, 760, new Thickness(0, 4, 0, 0), TextMutedBrush), 5));
        root.Children.Add(Staggered(CreateBody(Strings.Ui_Wrapped_SidekickSubtitle, 18, 620, new Thickness(0, 14, 0, 0)), 6));

        string stat = FriendChatStat(sidekick);
        if (stat.Length > 0)
        {
            Border chip = CreateChip(SymbolRegular.Chat24, stat);
            chip.HorizontalAlignment = HorizontalAlignment.Center;
            chip.Margin = new Thickness(0, 18, 0, 0);
            root.Children.Add(Staggered(chip, 7));
        }
        return root;
    }

    private FrameworkElement BuildIdentityAndGroupsSlide(RobloxWrappedData data)
    {
        bool hasAvatar = !string.IsNullOrEmpty(data.AvatarFullUrl);
        bool hasGroups = data.GroupCount > 0;

        StackPanel row = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (hasAvatar)
        {
            Border avatarCard = BuildAvatarCard(data);
            avatarCard.Width = 440;
            row.Children.Add(Staggered(avatarCard, 0, 0.92));
        }
        if (hasGroups)
        {
            Border groupCard = BuildGroupsCard(data);
            groupCard.Width = 440;
            groupCard.Margin = new Thickness(hasAvatar ? 32 : 0, 0, 0, 0);
            row.Children.Add(Staggered(groupCard, 1, 0.92));
        }
        return row;
    }

    private Border BuildAvatarCard(RobloxWrappedData data)
    {
        StackPanel stack = new();
        TextBlock eyebrow = CreateEyebrowText(Strings.Ui_Wrapped_AvatarStyle);
        eyebrow.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(eyebrow);

        Image avatar = new()
        {
            Height = 280,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10),
        };
        RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
        DynamicRenderSystem.SetLazyImageSource(avatar, data.AvatarFullUrl);
        stack.Children.Add(avatar);
        FloatForever(avatar, 6, 3000, 0);

        string rigLabel = string.IsNullOrEmpty(data.AvatarRigType) ? Strings.Ui_Wrapped_RobloxAvatar : string.Format(Strings.Ui_Wrapped_Rig, data.AvatarRigType);
        stack.Children.Add(new TextBlock
        {
            Text = rigLabel,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        WrapPanel chips = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        if (data.EquippedAssetsCount > 0)
            chips.Children.Add(CreateChip(SymbolRegular.Person24, string.Format(Strings.Ui_Wrapped_EquippedItems, data.EquippedAssetsCount)));
        if (data.SavedOutfitsCount > 0)
            chips.Children.Add(CreateChip(SymbolRegular.Star24, string.Format(Strings.Ui_Wrapped_SavedOutfits, data.SavedOutfitsCount)));
        if (data.Purchases2026Count > 0)
            chips.Children.Add(CreateChip(SymbolRegular.Sparkle24, string.Format(Strings.Ui_Wrapped_CollectedIn, data.Purchases2026Count, data.Purchases2026Capped ? "+" : string.Empty, App.WrappedYear)));
        if (chips.Children.Count > 0)
            stack.Children.Add(chips);

        return CreateGlassCard(stack, new Thickness(28), false);
    }

    private Border BuildGroupsCard(RobloxWrappedData data)
    {
        StackPanel stack = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock eyebrow = CreateEyebrowText(Strings.Ui_Wrapped_Communities);
        eyebrow.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(eyebrow);

        TextBlock count = new()
        {
            Text = "0",
            FontSize = 96,
            FontWeight = FontWeights.Black,
            Foreground = _accentBrush,
            Margin = new Thickness(0, 4, 0, -4),
        };
        RegisterCountUp(count, data.GroupCount, string.Empty);
        stack.Children.Add(count);
        stack.Children.Add(new TextBlock
        {
            Text = data.GroupCount == 1 ? Strings.Ui_Wrapped_RobloxGroupJoined : Strings.Ui_Wrapped_RobloxGroupsJoined,
            FontSize = 17,
            Foreground = TextSecondaryBrush,
            Margin = new Thickness(0, 0, 0, 24),
        });

        if (data.FeaturedGroup is { } group)
        {
            Grid g = new();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Border emblem = new()
            {
                Width = 68,
                Height = 68,
                CornerRadius = new CornerRadius(16),
                Background = GlassStrongBrush,
                Margin = new Thickness(0, 0, 16, 0),
                Clip = new RectangleGeometry(new Rect(0, 0, 68, 68), 16, 16),
            };
            if (group.IconUrl.Length > 0)
            {
                Image img = new() { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                DynamicRenderSystem.SetLazyImageSource(img, group.IconUrl);
                emblem.Child = img;
            }
            else
                emblem.Child = CreateIcon(SymbolRegular.PeopleCommunity24, 28, _accentBrush, new Thickness(0));
            g.Children.Add(emblem);

            StackPanel info = new() { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = group.IsPrimary ? Strings.Ui_Wrapped_PrimaryGroup : Strings.Ui_Wrapped_TopGroup,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = _accentBrush,
            });
            info.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 2),
            });
            info.Children.Add(new TextBlock
            {
                Text = group.RoleName.Length > 0
                    ? string.Format(Strings.Ui_Wrapped_GroupMembers, group.RoleName, group.MemberCount)
                    : string.Format(Strings.Ui_Wrapped_GroupMembersOnly, group.MemberCount),
                FontSize = 13,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            stack.Children.Add(CreateGlassCard(g, new Thickness(14), true));
        }

        return CreateGlassCard(stack, new Thickness(28), false);
    }

    private FrameworkElement BuildSummarySlide(RobloxWrappedData data)
    {
        StackPanel stack = new();

        Grid header = new();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement avatar = CreateAvatarRing(data.HeadshotUrl, 72, SymbolRegular.Person24);
        avatar.Margin = new Thickness(0, 0, 18, 0);
        header.Children.Add(avatar);

        StackPanel names = new() { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock
        {
            Text = data.DisplayLabel,
            FontSize = 28,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        names.Children.Add(new TextBlock
        {
            Text = "@" + data.Username + (data.AccountCreated.HasValue ? " · " + string.Format(Strings.Ui_Wrapped_SinceYear, data.AccountCreated.Value.ToLocalTime()) : string.Empty),
            FontSize = 14,
            Foreground = TextMutedBrush,
        });
        Grid.SetColumn(names, 1);
        header.Children.Add(names);

        Border yearPill = CreatePill(string.Format(Strings.Ui_Wrapped_ShortBrand, App.WrappedYear));
        yearPill.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(yearPill, 2);
        header.Children.Add(yearPill);
        stack.Children.Add(Staggered(header, 0));

        System.Windows.Controls.Primitives.UniformGrid bento = new() { Columns = 2, Margin = new Thickness(0, 24, 0, 24) };
        List<(string Label, string Value, string Detail)> tiles = new();

        if (data.HeroKind == WrappedHeroKind.Badges)
            tiles.Add((string.Format(Strings.Ui_Wrapped_HeroBadgesLabel, App.WrappedYear), FormatCount(data.Badges2026Count, data.Badges2026Capped), data.PeakBadgeMonth2026 is >= 1 and <= 12 ? MonthName(data.PeakBadgeMonth2026) : string.Empty));
        if (data.TotalHours2026 >= 1)
            tiles.Add((string.Format(Strings.Ui_Wrapped_HeroHoursLabel, App.WrappedYear), FormatCount((long)Math.Floor(data.TotalHours2026), false), Strings.Ui_Wrapped_TrackedLocally));
        if (data.TopExperiences.Count > 0)
            tiles.Add((Strings.Ui_Wrapped_TopExperience, data.TopExperiences[0].Name, DescribeExperience(data.TopExperiences[0]).Primary));
        if (data.Sidekick != null)
            tiles.Add((Strings.Ui_Wrapped_RobloxSidekick, data.Sidekick.Label, "@" + data.Sidekick.Username));
        if (data.RarestBadge2026 != null)
            tiles.Add((string.Format(Strings.Ui_Wrapped_RarestBadge, App.WrappedYear), data.RarestBadge2026.Name, data.RarestBadge2026.WinRateKnown ? string.Format(Strings.Ui_Wrapped_WinRateLower, FormatWinRate(data.RarestBadge2026.WinRatePercent)) : data.RarestBadge2026.GameName));
        if (data.GroupCount > 0)
            tiles.Add((Strings.Ui_Wrapped_Communities, string.Format(Strings.Ui_Wrapped_GroupsCount, data.GroupCount), data.FeaturedGroup?.Name ?? Strings.Ui_Wrapped_RobloxCommunities));
        if (data.AccountCreated.HasValue)
            tiles.Add((Strings.Ui_Wrapped_RobloxJourney, YearsTag(data.YearsOnRoblox), string.Format(Strings.Ui_Wrapped_JoinedDate, data.AccountCreated.Value.ToLocalTime())));
        tiles.Add((Strings.Ui_Wrapped_FriendsFollowers, data.FriendsCount.ToString("N0", CultureInfo.CurrentCulture), string.Format(Strings.Ui_Wrapped_Followers, data.FollowersCount)));

        int tileCount = Math.Min(4, tiles.Count) & ~1;
        if (tileCount == 0)
            tileCount = Math.Min(tiles.Count, 2);
        for (int i = 0; i < tileCount; i++)
        {
            Border tile = BuildSummaryTile(tiles[i].Label, tiles[i].Value, tiles[i].Detail);
            tile.Margin = new Thickness(i % 2 == 0 ? 0 : 8, 0, i % 2 == 0 ? 8 : 0, i < tileCount - 2 ? 16 : 0);
            bento.Children.Add(Staggered(tile, 1 + i, 0.95, 60));
        }
        stack.Children.Add(bento);

        StackPanel footer = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(CreateFooterButton(SymbolRegular.ArrowRepeatAll24, Strings.Ui_Wrapped_Replay, "WrappedSecondaryButtonStyle", Replay_Click));
        if (data.UserId > 0)
            footer.Children.Add(CreateFooterButton(SymbolRegular.Share24, Strings.Ui_Wrapped_Share, "WrappedSecondaryButtonStyle", Share_Click));
        footer.Children.Add(CreateFooterButton(null, Strings.Common_Close, "WrappedActionButtonStyle", Close_Click));
        stack.Children.Add(Staggered(footer, 6));

        Border card = CreateGlassCard(stack, new Thickness(36, 32, 36, 32), false);
        card.Width = 860;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        return card;
    }

    private static string FormatCount(long value, bool plus) =>
        value.ToString("N0", CultureInfo.CurrentCulture) + (plus ? "+" : string.Empty);

    private Button CreateFooterButton(SymbolRegular? icon, string text, string styleKey, RoutedEventHandler handler)
    {
        Button button = new()
        {
            Style = (Style)FindResource(styleKey),
            Margin = new Thickness(10, 0, 0, 0),
        };
        AutomationProperties.SetName(button, text);
        if (icon is { } symbol)
        {
            StackPanel content = new() { Orientation = Orientation.Horizontal };
            content.Children.Add(CreateIcon(symbol, 16, TextPrimaryBrush, new Thickness(0, 0, 8, 0)));
            content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            button.Content = content;
        }
        else
            button.Content = text;
        button.Click += handler;
        _slideButtons.Add(button);
        return button;
    }

    private void ClearSlideButtons()
    {
        foreach (Button button in _slideButtons)
        {
            button.Click -= Replay_Click;
            button.Click -= Share_Click;
            button.Click -= Close_Click;
        }
        _slideButtons.Clear();
    }

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "Wrapped2026Window::Share_Click";

        if (_data == null || _data.UserId <= 0)
            return;

        Dictionary<string, object> payload = new()
        {
            ["b"] = _data.Badges2026Count,
        };
        if (_data.TopExperiences.Count > 0)
        {
            WrappedExperience topExp = _data.TopExperiences[0];
            payload["g"] = topExp.Name;
            if (topExp.UniverseId > 0)
                payload["gi"] = topExp.UniverseId;
        }
        if (_data.RarestBadge2026 != null)
            payload["r"] = _data.RarestBadge2026.Name;

        string json = System.Text.Json.JsonSerializer.Serialize(payload);
        string token = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        string url = $"https://voidstrapp.pages.dev/wrapped/{App.WrappedYear}/{_data.UserId}?d={token}";
        if (!ClipboardService.SetText(url))
        {
            App.Logger?.WriteLine(LOG_IDENT, "The share link could not be copied to the clipboard");
            ShowTopmostMessage(Strings.Ui_Mcp_CopyFailed, MessageBoxImage.Warning);
            return;
        }

        ShowTopmostMessage(Strings.Ui_Wrapped_ShareCopied, MessageBoxImage.Information);
    }

    private Border BuildSummaryTile(string label, string value, string detail)
    {
        StackPanel stack = new();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = _accentBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 6, 0, 2),
        });
        if (detail.Length > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 13,
                Foreground = TextMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        return CreateGlassCard(stack, new Thickness(18, 16, 18, 16), true);
    }

    private static StackPanel CreateCenteredStack(double maxWidth) => new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        MaxWidth = maxWidth,
    };

    private static SymbolIcon CreateIcon(SymbolRegular symbol, double size, Brush brush, Thickness margin) => new()
    {
        Symbol = symbol,
        FontSize = size,
        Foreground = brush,
        Margin = margin,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock CreateText(string text, double size, FontWeight weight, Brush brush, double maxWidth) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        Foreground = brush,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        MaxWidth = maxWidth,
    };

    private static TextBlock CreateDisplayText(string text, double size, double maxWidth)
    {
        TextBlock block = CreateText(text, size, FontWeights.Black, TextPrimaryBrush, maxWidth);
        block.LineHeight = size * 1.08;
        block.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        return block;
    }

    private static TextBlock CreateBody(string text, double size, double maxWidth, Thickness? margin = null, Brush? brush = null)
    {
        TextBlock block = CreateText(text, size, FontWeights.Normal, brush ?? TextSecondaryBrush, maxWidth);
        block.LineHeight = size * 1.45;
        block.Margin = margin ?? new Thickness(0);
        return block;
    }

    private TextBlock CreateEyebrowText(string text)
    {
        TextBlock block = CreateText(text, 14, FontWeights.Bold, _accentBrush, 900);
        block.Margin = new Thickness(0, 0, 0, 10);
        return block;
    }

    private Border CreatePill(string text) => new()
    {
        Padding = new Thickness(16, 6, 16, 6),
        CornerRadius = new CornerRadius(18),
        Background = _accentBrush,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = InkBrush,
        },
    };

    private Border CreateChip(SymbolRegular icon, string text)
    {
        StackPanel content = new() { Orientation = Orientation.Horizontal };
        content.Children.Add(CreateIcon(icon, 14, _accentBrush, new Thickness(0, 0, 8, 0)));
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            Margin = new Thickness(5),
            Padding = new Thickness(14, 7, 14, 7),
            CornerRadius = new CornerRadius(18),
            Background = GlassBrush,
            BorderBrush = GlassBorderBrush,
            BorderThickness = new Thickness(1),
            Child = content,
        };
    }

    private Border CreateGlassCard(UIElement child, Thickness padding, bool highlight) => new()
    {
        Padding = padding,
        CornerRadius = new CornerRadius(24),
        Background = highlight ? GlassStrongBrush : GlassBrush,
        BorderBrush = highlight ? _accentBrush : GlassBorderBrush,
        BorderThickness = new Thickness(highlight ? 1.5 : 1),
        Child = child,
    };

    private FrameworkElement CreateAvatarRing(string url, double diameter, SymbolRegular fallback)
    {
        double inner = diameter - 10;
        double radius = inner / 2;
        Grid image = new()
        {
            Width = inner,
            Height = inner,
            Clip = new EllipseGeometry(new Point(radius, radius), radius, radius),
            Background = GlassStrongBrush,
        };
        image.Children.Add(CreateIcon(fallback, Math.Max(22, inner * 0.4), _accentBrush, new Thickness(0)));
        if (!string.IsNullOrEmpty(url))
        {
            Image img = new() { Width = inner, Height = inner, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DynamicRenderSystem.SetLazyImageSource(img, url);
            image.Children.Add(img);
        }

        Color accent = _accentBrush.Color;
        LinearGradientBrush ring = new(accent, Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 45);
        ring.Freeze();
        return new Border
        {
            Width = diameter,
            Height = diameter,
            CornerRadius = new CornerRadius(diameter / 2),
            BorderBrush = ring,
            BorderThickness = new Thickness(4),
            Padding = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = image,
        };
    }

    private UIElement Staggered(UIElement element, int order, double fromScale = 1.0, int stepMs = 90)
    {
        if (_reducedMotion)
            return element;
        Reveal(element, 160 + order * stepMs, fromScale < 1.0 ? 0 : 28, 620, fromScale);
        return element;
    }

    private void Reveal(UIElement element, int delayMs, double offsetY, int durationMs, double fromScale = 1.0)
    {
        if (_reducedMotion)
        {
            element.Opacity = 1;
            return;
        }

        TranslateTransform translate = new(0, offsetY);
        ScaleTransform scale = new(fromScale, fromScale);
        TransformGroup group = new();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = group;
        element.Opacity = 0;

        IEasingFunction ease = fromScale < 1.0
            ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
            : new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        Storyboard sb = new() { BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        AddAnimation(sb, element, OpacityProperty, 0, 1, durationMs * 0.7, new CubicEase { EasingMode = EasingMode.EaseOut });
        if (Math.Abs(offsetY) > 0.1)
            AddAnimation(sb, translate, TranslateTransform.YProperty, offsetY, 0, durationMs, ease);
        if (fromScale < 1.0)
        {
            AddAnimation(sb, scale, ScaleTransform.ScaleXProperty, fromScale, 1, durationMs, ease);
            AddAnimation(sb, scale, ScaleTransform.ScaleYProperty, fromScale, 1, durationMs, ease);
        }
        sb.Begin();
        _slideStoryboards.Add(sb);
    }

    private void FloatForever(FrameworkElement element, double distance, int periodMs, int delayMs)
    {
        if (_reducedMotion)
            return;
        TranslateTransform bob = new();
        if (element.RenderTransform is TransformGroup group)
            group.Children.Add(bob);
        else
        {
            TransformGroup g = new();
            if (element.RenderTransform is Transform t && t != Transform.Identity)
                g.Children.Add(t);
            g.Children.Add(bob);
            element.RenderTransform = g;
        }
        Storyboard sb = new() { BeginTime = TimeSpan.FromMilliseconds(900 + delayMs) };
        DoubleAnimation anim = new(0, -distance, TimeSpan.FromMilliseconds(periodMs))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(anim, bob);
        Storyboard.SetTargetProperty(anim, new PropertyPath(TranslateTransform.YProperty));
        sb.Children.Add(anim);
        sb.Begin();
        _slideStoryboards.Add(sb);
    }

    private void PulseForever(UIElement element, double from, double to, int periodMs)
    {
        if (_reducedMotion)
        {
            element.Opacity = to;
            return;
        }
        Storyboard sb = new();
        DoubleAnimation anim = new(from, to, TimeSpan.FromMilliseconds(periodMs))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(anim, element);
        Storyboard.SetTargetProperty(anim, new PropertyPath(OpacityProperty));
        sb.Children.Add(anim);
        sb.Begin();
        _slideStoryboards.Add(sb);
    }

    private static void AddAnimation(Storyboard sb, DependencyObject target, DependencyProperty property, double from, double to, double durationMs, IEasingFunction ease)
    {
        DoubleAnimation anim = new(from, to, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, new PropertyPath(property));
        sb.Children.Add(anim);
    }

    private static void AnimateDouble(IAnimatable target, DependencyProperty property, double from, double to, int durationMs, IEasingFunction ease, int delayMs = 0)
    {
        DoubleAnimation anim = new(from, to, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = ease,
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            FillBehavior = FillBehavior.HoldEnd,
        };
        target.BeginAnimation(property, anim);
    }

    private void RegisterCountUp(TextBlock target, long goal, string suffix)
    {
        _countTargets.Add((target, Math.Max(0, goal), suffix));
    }

    private void OnCountTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        double elapsed = Math.Max(0, Environment.TickCount64 - _countStartTicks);
        double progress = Math.Clamp(elapsed / 1400.0, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - progress, 4.0);

        foreach ((TextBlock target, long goal, string suffix) in _countTargets)
        {
            long current = progress >= 1.0 ? goal : (long)Math.Round(goal * eased);
            target.Text = current.ToString("N0", CultureInfo.CurrentCulture) + (progress >= 1.0 ? suffix : string.Empty);
        }

        if (progress >= 1.0)
            StopCountTimer();
    }

    private void StopCountTimer()
    {
        if (_countTimer.IsEnabled)
            _countTimer.Stop();
        _countPaused = false;
    }

    private void ClearStoryboards()
    {
        foreach (Storyboard sb in _slideStoryboards)
            sb.Stop();
        _slideStoryboards.Clear();
    }

    private void BeginClose()
    {
        if (_closingAnimated || _disposed)
            return;
        _closingAnimated = true;

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }

        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = false;

        DoubleAnimation fade = new(RootViewport.Opacity, 0.0, TimeSpan.FromMilliseconds(_reducedMotion ? 80 : 220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        fade.Completed += OnCloseFadeCompleted;
        RootViewport.BeginAnimation(OpacityProperty, fade);
    }

    private void OnCloseFadeCompleted(object? sender, EventArgs e)
    {
        if (!_disposed)
            Close();
    }

    private void ShowTopmostMessage(string message, MessageBoxImage icon)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = false;
        Frontend.ShowMessageBox(message, icon);
        if (!Voidstrap.Utility.Platform.UsesLinuxHost && !_closingAnimated && !_disposed)
            Topmost = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => BeginClose();

    private void Prev_Click(object sender, RoutedEventArgs e) => RetreatSlide();

    private void Next_Click(object sender, RoutedEventArgs e) => AdvanceSlide();

    private void Replay_Click(object sender, RoutedEventArgs e) => ShowSlide(0, -1);

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        string? lookup = _data is { IsLookupProfile: true, Username.Length: > 0 } ? _data.Username : null;
        _ = LoadWrappedAsync(lookup, forceRefresh: true);
    }

    private void ToggleLookupBar_Click(object sender, RoutedEventArgs e)
    {
        if (QuickLookupBar.Visibility == Visibility.Visible)
        {
            QuickLookupBar.Visibility = Visibility.Collapsed;
            Focus();
            return;
        }
        QuickLookupBar.Visibility = Visibility.Visible;
        Reveal(QuickLookupBar, 0, -10, 320);
        QuickLookupBox.Focus();
        QuickLookupBox.SelectAll();
    }

    private void SubmitLookup(System.Windows.Controls.TextBox box)
    {
        string text = box.Text.Trim();
        if (text.Length > 0)
            _ = LoadWrappedAsync(text);
    }

    private void QuickLookup_Click(object sender, RoutedEventArgs e) => SubmitLookup(QuickLookupBox);

    private void QuickLookupBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        SubmitLookup(QuickLookupBox);
        e.Handled = true;
    }

    private void FallbackLookup_Click(object sender, RoutedEventArgs e) => SubmitLookup(FallbackLookupBox);

    private void LookupBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        SubmitLookup(FallbackLookupBox);
        e.Handled = true;
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
#if !CROSSPLAT
        const string LOG_IDENT = "Wrapped2026Window::SignIn_Click";
        try
        {
            if (Voidstrap.Utility.Platform.IsWindows)
                Topmost = false;
            string? cookie = Voidstrap.UI.Elements.Overlay.RobloxSignInWindow.Prompt(false);
            if (Voidstrap.Utility.Platform.IsWindows && !_closingAnimated && !_disposed)
            {
                Topmost = true;
                PositionOverTaskbar();
            }
            if (!string.IsNullOrEmpty(cookie))
            {
                await SavedAccounts.AddFromCookieAsync(cookie, CancellationToken.None).ConfigureAwait(true);
                RobloxCookie.InvalidateCache();
                if (!_disposed)
                    _ = LoadWrappedAsync(null);
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            if (!_closingAnimated && !_disposed)
                ShowTopmostMessage(Strings.Ui_Wrapped_LoadFailedMessage, MessageBoxImage.Warning);
        }
#else
        if (_ownerWindow is MainWindow mainWindow)
        {
            mainWindow.Show();
            mainWindow.Activate();
            mainWindow.OpenView("accounts");
            BeginClose();
        }
        await Task.CompletedTask;
#endif
    }
}
