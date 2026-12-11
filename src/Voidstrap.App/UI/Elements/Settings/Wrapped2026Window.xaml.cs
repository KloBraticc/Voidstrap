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

    private static readonly Color CyanColor = Color.FromRgb(0xC0, 0x74, 0xFF);
    private static readonly Color CyanSoftColor = Color.FromRgb(0xE3, 0xCC, 0xFF);
    private static readonly Color CyanMutedColor = Color.FromRgb(0xA7, 0x88, 0xD1);
    private static readonly Color TextPrimaryColor = Color.FromRgb(0xF7, 0xF0, 0xFF);
    private static readonly Color DarkInkColor = Color.FromRgb(0x14, 0x05, 0x26);
    private static readonly Color CardBgColor = Color.FromArgb(0xE6, 0x10, 0x06, 0x20);
    private static readonly Color CardHighlightBgColor = Color.FromArgb(0xF0, 0x18, 0x0B, 0x30);
    private static readonly Color BorderSubtleColor = Color.FromArgb(0x59, 0xB5, 0x6A, 0xFF);
    private static readonly Color BorderBrightColor = Color.FromArgb(0xB8, 0xCE, 0x93, 0xFF);

    private static readonly SolidColorBrush CyanBrush = CreateFrozenBrush(CyanColor);
    private static readonly SolidColorBrush CyanSoftBrush = CreateFrozenBrush(CyanSoftColor);
    private static readonly SolidColorBrush CyanMutedBrush = CreateFrozenBrush(CyanMutedColor);
    private static readonly SolidColorBrush TextPrimaryBrush = CreateFrozenBrush(TextPrimaryColor);
    private static readonly SolidColorBrush DarkInkBrush = CreateFrozenBrush(DarkInkColor);
    private static readonly SolidColorBrush CardBgBrush = CreateFrozenBrush(CardBgColor);
    private static readonly SolidColorBrush CardHighlightBgBrush = CreateFrozenBrush(CardHighlightBgColor);
    private static readonly SolidColorBrush BorderSubtleBrush = CreateFrozenBrush(BorderSubtleColor);
    private static readonly SolidColorBrush BorderBrightBrush = CreateFrozenBrush(BorderBrightColor);
    private static readonly SolidColorBrush DotActiveBrush = CreateFrozenBrush(Color.FromArgb(0xE8, 0xC0, 0x74, 0xFF));
    private static readonly SolidColorBrush DotIdleBrush = CreateFrozenBrush(Color.FromArgb(0x4D, 0xB5, 0x6A, 0xFF));
    private static readonly SolidColorBrush RingNodeDimBrush = CreateFrozenBrush(Color.FromArgb(0x55, 0xA8, 0x55, 0xF7));
    private static readonly SolidColorBrush RingNodeBrightBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0xD8, 0xA8, 0xFF));
    private static readonly Geometry StarSparkleGeometry = CreateFrozenStarGeometry();

    private sealed record SlideEntry(string Key, SymbolRegular Icon, Func<FrameworkElement> Builder, double RingOpacity);

    private sealed class RingNodeState
    {
        public required Rectangle Element { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Offset { get; init; }
        public required double CenterX { get; init; }
        public required double CenterY { get; init; }
        public required double UnitX { get; init; }
        public required double UnitY { get; init; }
        public required bool Major { get; init; }
        public required double Phase { get; init; }
        public double HoverAmount { get; set; }
        public bool IsHoverLit { get; set; }
    }

    private sealed class SquadOrbState
    {
        public required FrameworkElement Element { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required double BaseAngle { get; init; }
        public required double BobPhase { get; init; }
        public bool IsHovered { get; set; }
        public double HoverAmount { get; set; }
        public bool IsHoverLit { get; set; }
    }

    private sealed class StarState
    {
        public required FrameworkElement Element { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required RotateTransform Rotate { get; init; }
        public required TranslateTransform Translate { get; init; }
        public required double X { get; set; }
        public required double Y { get; set; }
        public required double Vx { get; set; }
        public required double Vy { get; set; }
        public required double BaseVx { get; init; }
        public required double BaseVy { get; init; }
        public required double Size { get; init; }
        public required double TwinklePhase { get; init; }
        public required double TwinkleSpeed { get; init; }
        public required double SpinSpeed { get; init; }
        public required double BaseOpacity { get; init; }
        public double Angle { get; set; }
        public double HoverScale { get; set; }
    }

    private sealed class HackerStreamState
    {
        public required TranslateTransform Translate { get; init; }
        public required double Speed { get; init; }
        public required double StreamHeight { get; init; }
        public double Y { get; set; }
    }

    private sealed class GridPopCellState
    {
        public required Border Element { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required TranslateTransform Translate { get; init; }
        public int Col { get; set; }
        public int Row { get; set; }
        public double Intensity { get; set; }
        public double TargetIntensity { get; set; }
        public bool Active { get; set; }
    }

    private readonly Window? _ownerWindow;
    private readonly List<SlideEntry> _slides = new();
    private readonly List<Storyboard> _ambientStoryboards = new();
    private readonly List<Storyboard> _slideStoryboards = new();
    private readonly List<(TextBlock Target, long Goal, string Suffix)> _countTargets = new();
    private readonly List<RingNodeState> _ringNodes = new();
    private readonly List<SquadOrbState> _squadOrbs = new();
    private readonly List<StarState> _stars = new();
    private readonly List<HackerStreamState> _hackerStreams = new();
    private readonly List<GridPopCellState> _gridPopCells = new();
    private readonly Random _hackerRng = new(App.WrappedYear + 101);
    private readonly DispatcherTimer _countTimer;
    private readonly DispatcherTimer _ringNodeTimer;
    private readonly DispatcherTimer _squadOrbitTimer;
    private readonly DispatcherTimer _nextDelayTimer;
    private System.Drawing.Rectangle _pixelBounds;
    private IntPtr _hwnd;
    private CancellationTokenSource? _loadCts;
    private RobloxWrappedData? _data;
    private Button? _summaryReplayButton;
    private Button? _summaryShareButton;
    private Button? _summaryDoneButton;
    private StarState? _grabbedStar;
    private Point _ringPointerLocal;
    private Point _starPointerPos;
    private Point _lastStarPointerPos;
    private bool _ringPointerActive;
    private bool _starPointerActive;
    private bool _nextDelayed;
    private bool _countPaused;
    private bool _ambientPaused;
    private long _countPausedAtTicks;
    private double _pointerVx;
    private double _pointerVy;
    private double _lastGridShiftX;
    private double _lastGridShiftY;
    private int _currentSlideIndex;
    private long _countStartTicks;
    private long _ringAnimStartTicks;
    private long _lastStarTick;
    private long _lastHackerTick;
    private long _lastPointerMoveTick;
    private long _lastMouseSampleTick;
    private long _squadOrbitStartTicks;
    private readonly bool _reducedMotion = LinuxUiPerformance.ReducedMotion;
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
            Interval = _reducedMotion ? TimeSpan.FromMilliseconds(33) : TimeSpan.FromMilliseconds(16),
        };
        _countTimer.Tick += OnCountTimerTick;

        _ringNodeTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _ringNodeTimer.Tick += OnRingNodeTimerTick;

        _squadOrbitTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        _squadOrbitTimer.Tick += OnSquadOrbitTimerTick;

        _nextDelayTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1600),
        };
        _nextDelayTimer.Tick += OnNextDelayTimerTick;

        string yearText = App.WrappedYear.ToString(CultureInfo.InvariantCulture);
        Title = string.Format(Strings.Ui_Wrapped_Title, App.WrappedYear);
        LoadingYearText.Text = yearText;
        FallbackBadgeText.Text = string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear);
        TopBarYearText.Text = yearText;
        LoadingStatusText.Text = string.Format(Strings.Ui_Wrapped_Loading, App.WrappedYear);

        ApplyInitialMonitorBounds(ownerWindow);
        BuildCyberGridBackground();
        BuildCyberGridPopPool();
        BuildHalftoneBackground();
        BuildHackerStreams();
        BuildDotRing();
        BuildStarField();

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

        RootViewport.MouseMove += OnViewportMouseMove;
        RootViewport.MouseLeave += OnViewportMouseLeave;
        RootViewport.MouseLeftButtonDown += OnViewportMouseLeftButtonDown;
        RootViewport.MouseLeftButtonUp += OnViewportMouseLeftButtonUp;
        RootViewport.LostMouseCapture += OnViewportLostMouseCapture;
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

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry CreateFrozenStarGeometry()
    {
        Geometry geometry = Geometry.Parse("M 12,0 Q 12,12 24,12 Q 12,12 12,24 Q 12,12 0,12 Q 12,12 12,0 Z");
        if (geometry.CanFreeze)
            geometry.Freeze();
        return geometry;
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

        if (_reducedMotion)
        {
            _ambientPaused = true;
            AnimateOpacity(RootViewport, 0.0, 1.0, TimeSpan.FromMilliseconds(120));
        }
        else
        {
            StartAmbientRingAnimations();
            _ambientPaused = false;
            if (!IsActive)
                PauseAmbientAnimations();
            AnimateOpacity(RootViewport, 0.0, 1.0, TimeSpan.FromMilliseconds(240));
        }
        _ = LoadWrappedAsync(null);
        Focus();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_closingAnimated || _disposed)
            return;

        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = true;

        long now = Environment.TickCount64;
        _lastStarTick = now;
        _lastHackerTick = now;

        if (!_reducedMotion && IsLoaded && (_ringNodes.Count > 0 || _stars.Count > 0 || _hackerStreams.Count > 0))
            _ringNodeTimer.Start();

        if (!_reducedMotion && _squadOrbs.Count > 0)
            _squadOrbitTimer.Start();

        ResumeAmbientAnimations();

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

        _ringPointerActive = false;
        _starPointerActive = false;
        ReleaseGrabbedStar();
        PauseAmbientAnimations();
        _ringNodeTimer.Stop();
        _squadOrbitTimer.Stop();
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
                e.Handled = true;
                return;
            }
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

        if (e.Key is Key.Right or Key.Space or Key.Enter)
        {
            AdvanceSlide();
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Back)
        {
            RetreatSlide();
            e.Handled = true;
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _disposed = true;

        ReleaseGrabbedStar();
        RootViewport.MouseMove -= OnViewportMouseMove;
        RootViewport.MouseLeave -= OnViewportMouseLeave;
        RootViewport.MouseLeftButtonDown -= OnViewportMouseLeftButtonDown;
        RootViewport.MouseLeftButtonUp -= OnViewportMouseLeftButtonUp;
        RootViewport.LostMouseCapture -= OnViewportLostMouseCapture;
        SourceInitialized -= OnWindowSourceInitialized;
        DpiChanged -= OnWindowDpiChanged;
        Loaded -= OnWindowLoaded;
        Activated -= OnWindowActivated;
        Deactivated -= OnWindowDeactivated;
        PreviewKeyDown -= OnWindowPreviewKeyDown;
        Closed -= OnWindowClosed;

        StopCountTimer();
        StopSquadOrbit();
        _nextDelayTimer.Stop();
        _ringNodeTimer.Stop();
        _countTimer.Tick -= OnCountTimerTick;
        _ringNodeTimer.Tick -= OnRingNodeTimerTick;
        _squadOrbitTimer.Tick -= OnSquadOrbitTimerTick;
        _nextDelayTimer.Tick -= OnNextDelayTimerTick;
        _grabbedStar = null;
        _gridPopCells.Clear();
        _hackerStreams.Clear();
        _stars.Clear();
        _ringNodes.Clear();
        SlideHost.BeginAnimation(OpacityProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        RootViewport.BeginAnimation(OpacityProperty, null);
        RingBackdropLayer.BeginAnimation(OpacityProperty, null);
        ClearStoryboards(_slideStoryboards);
        ClearStoryboards(_ambientStoryboards);
        ClearSlideDots();
        ClearSummaryButtons();
        _countTargets.Clear();
        _slides.Clear();
        _countPaused = false;

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }

        SlideHost.Content = null;
        HalftoneOverlay.Fill = null;
        CyberGridOverlay.Fill = null;
        CyberGridPopCanvas.Children.Clear();
        HackerBgCanvas.Children.Clear();
        StarFieldCanvas.Children.Clear();
        DotRingCanvas.Children.Clear();
    }

    private void BuildCyberGridBackground()
    {
        DrawingGroup group = new();
        Pen linePen = new(CreateFrozenBrush(Color.FromArgb(0x1E, 0xA8, 0x55, 0xF7)), 1.0);
        linePen.Freeze();
        group.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new Point(0, 0), new Point(44, 0))));
        group.Children.Add(new GeometryDrawing(null, linePen, new LineGeometry(new Point(0, 0), new Point(0, 44))));
        group.Children.Add(new GeometryDrawing(
            CreateFrozenBrush(Color.FromArgb(0x4A, 0xD8, 0xA8, 0xFF)),
            null,
            new RectangleGeometry(new Rect(0, 0, 2.2, 2.2))
        ));
        DrawingBrush brush = new(group)
        {
            Viewport = new Rect(0, 0, 44, 44),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile,
        };
        brush.Freeze();
        CyberGridOverlay.Fill = brush;
    }

    private void BuildCyberGridPopPool()
    {
        _gridPopCells.Clear();
        CyberGridPopCanvas.Children.Clear();

        Brush cellBg = CreateFrozenBrush(Color.FromArgb(0x36, 0xA8, 0x55, 0xF7));
        Brush cellBorder = CreateFrozenBrush(Color.FromArgb(0xCC, 0xDF, 0xB8, 0xFF));

        const int poolSize = 40;
        for (int i = 0; i < poolSize; i++)
        {
            ScaleTransform scale = new(1, 1);
            TranslateTransform translate = new();
            TransformGroup transform = new();
            transform.Children.Add(scale);
            transform.Children.Add(translate);
            Border border = new()
            {
                Width = 44,
                Height = 44,
                Background = cellBg,
                BorderBrush = cellBorder,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(2),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = transform,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            CyberGridPopCanvas.Children.Add(border);
            _gridPopCells.Add(new GridPopCellState
            {
                Element = border,
                Scale = scale,
                Translate = translate,
            });
        }
    }

    private void BuildHackerStreams()
    {
        _hackerStreams.Clear();
        HackerBgCanvas.Children.Clear();

        const string glyphPool = "01ABCDEF79XV#$%*+<>:=";
        double width = !double.IsNaN(Width) && Width > 0 ? Width : 1440.0;
        double height = !double.IsNaN(Height) && Height > 0 ? Height : 900.0;

        Brush streamBrush = CreateFrozenBrush(Color.FromArgb(0x9A, 0xC0, 0x74, 0xFF));
        System.Windows.Media.FontFamily mono = AppFont.MonoFamily;

        const int columns = 18;
        double stepX = width / columns;
        for (int i = 0; i < columns; i++)
        {
            int glyphCount = 10 + (i % 5) * 2;
            char[] glyphs = new char[glyphCount];
            for (int g = 0; g < glyphCount; g++)
                glyphs[g] = glyphPool[_hackerRng.Next(glyphPool.Length)];

            double fontSize = 11.5 + (i % 3) * 1.5;
            double lineHeight = fontSize + 3.0;
            double streamHeight = glyphCount * lineHeight;
            double x = i * stepX + (_hackerRng.NextDouble() - 0.5) * (stepX * 0.45);
            double y = _hackerRng.NextDouble() * (height + streamHeight) - streamHeight;
            double speed = 52.0 + _hackerRng.NextDouble() * 88.0;
            TranslateTransform translate = new(x, y);

            TextBlock tb = new()
            {
                Text = FormatHackerColumn(glyphs),
                FontFamily = mono,
                FontSize = fontSize,
                LineHeight = lineHeight,
                FontWeight = FontWeights.SemiBold,
                Foreground = streamBrush,
                Opacity = 0.16 + (i % 4) * 0.06,
                RenderTransform = translate,
                IsHitTestVisible = false,
            };

            HackerBgCanvas.Children.Add(tb);

            _hackerStreams.Add(new HackerStreamState
            {
                Translate = translate,
                Y = y,
                Speed = speed,
                StreamHeight = streamHeight,
            });
        }
    }

    private static string FormatHackerColumn(char[] glyphs)
    {
        return string.Join('\n', glyphs);
    }

    private void BuildHalftoneBackground()
    {
        DrawingGroup group = new();
        GeometryDrawing dot = new(
            CreateFrozenBrush(Color.FromArgb(0x4A, 0xB5, 0x6A, 0xFF)),
            null,
            new RectangleGeometry(new Rect(0, 0, 2.2, 2.2))
        );
        group.Children.Add(dot);
        DrawingBrush brush = new(group)
        {
            Viewport = new Rect(0, 0, 6, 6),
            ViewportUnits = BrushMappingMode.Absolute,
            TileMode = TileMode.Tile,
        };
        brush.Freeze();
        HalftoneOverlay.Fill = brush;
    }

    private void BuildDotRing()
    {
        _ringNodes.Clear();
        DotRingCanvas.Children.Clear();
        const int count = 72;
        const double center = 330;
        const double radius = 290;
        for (int i = 0; i < count; i++)
        {
            double angle = (Math.PI * 2.0 * i) / count;
            double unitX = Math.Cos(angle);
            double unitY = Math.Sin(angle);
            bool major = i % 3 == 0;
            double size = major ? 5.0 : 3.2;
            ScaleTransform scale = new(1, 1);
            TranslateTransform offset = new();
            TransformGroup transform = new();
            transform.Children.Add(scale);
            transform.Children.Add(offset);
            Rectangle rect = new()
            {
                Width = size,
                Height = size,
                Fill = major ? RingNodeBrightBrush : RingNodeDimBrush,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = transform,
            };
            double cx = center + unitX * radius;
            double cy = center + unitY * radius;
            Canvas.SetLeft(rect, cx - size * 0.5);
            Canvas.SetTop(rect, cy - size * 0.5);
            DotRingCanvas.Children.Add(rect);
            _ringNodes.Add(new RingNodeState
            {
                Element = rect,
                Scale = scale,
                Offset = offset,
                CenterX = cx,
                CenterY = cy,
                UnitX = unitX,
                UnitY = unitY,
                Major = major,
                Phase = angle,
            });
        }
    }

    private void BuildStarField()
    {
        _stars.Clear();
        _grabbedStar = null;
        StarFieldCanvas.Children.Clear();

        double width = !double.IsNaN(Width) && Width > 0 ? Width : 1440.0;
        double height = !double.IsNaN(Height) && Height > 0 ? Height : 900.0;
        Random rng = new(App.WrappedYear + 42);

        Brush[] palette =
        [
            TextPrimaryBrush,
            CyanSoftBrush,
            CyanBrush,
            RingNodeBrightBrush,
        ];

        RadialGradientBrush glowBrush = new()
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x90, 0xE3, 0xCC, 0xFF), 0));
        glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x36, 0xA8, 0x55, 0xF7), 0.48));
        glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0x05, 0x02, 0x0B), 1));
        glowBrush.Freeze();

        const int count = 34;
        for (int i = 0; i < count; i++)
        {
            bool hero = i % 3 == 0;
            bool mid = !hero && i % 2 == 0;
            double size = hero ? 16.0 + rng.NextDouble() * 12.0 : (mid ? 8.5 + rng.NextDouble() * 5.0 : 4.5 + rng.NextDouble() * 3.5);
            Brush starBrush = palette[i % palette.Length];

            Grid container = new()
            {
                Width = size,
                Height = size,
                RenderTransformOrigin = new Point(0.5, 0.5),
            };

            if (hero)
            {
                container.Children.Add(new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = glowBrush,
                });
            }

            container.Children.Add(new System.Windows.Shapes.Path
            {
                Data = StarSparkleGeometry,
                Stretch = Stretch.Uniform,
                Fill = starBrush,
                Margin = hero ? new Thickness(size * 0.22) : new Thickness(0),
            });

            if (hero)
            {
                double coreSize = Math.Max(2.2, size * 0.14);
                container.Children.Add(new Ellipse
                {
                    Width = coreSize,
                    Height = coreSize,
                    Fill = TextPrimaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            double x = rng.NextDouble() * width;
            double y = rng.NextDouble() * height;
            ScaleTransform scale = new(1, 1);
            RotateTransform rotate = new(rng.NextDouble() * 360.0);
            TranslateTransform translate = new(x - size * 0.5, y - size * 0.5);
            TransformGroup transform = new();
            transform.Children.Add(scale);
            transform.Children.Add(rotate);
            transform.Children.Add(translate);
            container.RenderTransform = transform;

            double baseVx = (rng.NextDouble() - 0.5) * 16.0;
            double baseVy = hero ? 38.0 + rng.NextDouble() * 36.0 : (mid ? 28.0 + rng.NextDouble() * 28.0 : 18.0 + rng.NextDouble() * 20.0);
            double baseOpacity = hero ? 0.72 + rng.NextDouble() * 0.24 : (mid ? 0.48 + rng.NextDouble() * 0.26 : 0.28 + rng.NextDouble() * 0.24);

            StarFieldCanvas.Children.Add(container);

            _stars.Add(new StarState
            {
                Element = container,
                Scale = scale,
                Rotate = rotate,
                Translate = translate,
                X = x,
                Y = y,
                Vx = baseVx,
                Vy = baseVy,
                BaseVx = baseVx,
                BaseVy = baseVy,
                Size = size,
                TwinklePhase = rng.NextDouble() * Math.PI * 2.0,
                TwinkleSpeed = 1.6 + rng.NextDouble() * 2.4,
                SpinSpeed = (rng.NextDouble() - 0.5) * 32.0,
                BaseOpacity = baseOpacity,
                Angle = rotate.Angle,
            });
        }
    }

    private void StartAmbientRingAnimations()
    {
        ClearStoryboards(_ambientStoryboards);
        long now = Environment.TickCount64;
        _ringAnimStartTicks = now;
        _lastStarTick = now;
        _lastHackerTick = now;
        if (IsActive)
            _ringNodeTimer.Start();

        double scanEndY = (!double.IsNaN(Height) && Height > 0 ? Height : 960.0) + 140.0;

        StartInfiniteMotion(DotRingRotate, RotateTransform.AngleProperty, 0, 360, 56, autoReverse: false);
        StartInfiniteMotion(DotRingScale, ScaleTransform.ScaleXProperty, 0.985, 1.022, 3.8);
        StartInfiniteMotion(DotRingScale, ScaleTransform.ScaleYProperty, 0.985, 1.022, 3.8);
        StartInfiniteMotion(BgSweepRotate, RotateTransform.AngleProperty, 0, 360, 34, autoReverse: false);
        StartInfiniteMotion(BgSweepShift, TranslateTransform.XProperty, -0.14, 0.14, 11);
        StartInfiniteMotion(BgSweepShift, TranslateTransform.YProperty, 0.12, -0.12, 14);
        StartInfiniteMotion(BgOrbATranslate, TranslateTransform.XProperty, -220, 200, 13);
        StartInfiniteMotion(BgOrbATranslate, TranslateTransform.YProperty, -130, 140, 9.5);
        StartInfiniteMotion(BgOrbBTranslate, TranslateTransform.XProperty, 230, -210, 15);
        StartInfiniteMotion(BgOrbBTranslate, TranslateTransform.YProperty, 140, -150, 11.5);
        StartInfiniteMotion(HalftoneShift, TranslateTransform.XProperty, -10, 10, 16);
        StartInfiniteMotion(HalftoneShift, TranslateTransform.YProperty, -8, 8, 19);
        StartInfiniteMotion(CyberGridShift, TranslateTransform.XProperty, 0, 44, 6.5, autoReverse: false);
        StartInfiniteMotion(CyberGridShift, TranslateTransform.YProperty, 0, 44, 6.5, autoReverse: false);
        StartInfiniteMotion(CyberScanTranslate, TranslateTransform.YProperty, -140, scanEndY, 7.2, autoReverse: false);
    }

    private void OnViewportMouseMove(object sender, MouseEventArgs e)
    {
        long now = Environment.TickCount64;
        if (_grabbedStar == null && now - _lastMouseSampleTick < 12)
            return;
        _lastMouseSampleTick = now;

        if (RingBackdropLayer.Opacity > 0.02)
        {
            _ringPointerLocal = e.GetPosition(DotRingCanvas);
            _ringPointerActive = true;
        }
        else
        {
            _ringPointerActive = false;
        }

        Point starPos = e.GetPosition(StarFieldCanvas);
        if (_starPointerActive && _lastPointerMoveTick > 0)
        {
            double dt = (now - _lastPointerMoveTick) * 0.001;
            if (dt > 0.001 && dt < 0.25)
            {
                double instVx = (starPos.X - _lastStarPointerPos.X) / dt;
                double instVy = (starPos.Y - _lastStarPointerPos.Y) / dt;
                _pointerVx += (instVx - _pointerVx) * 0.58;
                _pointerVy += (instVy - _pointerVy) * 0.58;
            }
            else if (dt >= 0.25)
            {
                _pointerVx = 0;
                _pointerVy = 0;
            }
        }

        _starPointerPos = starPos;
        _lastStarPointerPos = starPos;
        _lastPointerMoveTick = now;
        _starPointerActive = true;
    }

    private void OnViewportMouseLeave(object sender, MouseEventArgs e)
    {
        _ringPointerActive = false;
        _starPointerActive = false;
    }

    private void OnViewportMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_stars.Count == 0)
            return;

        Point pos = e.GetPosition(StarFieldCanvas);
        _starPointerPos = pos;
        _lastStarPointerPos = pos;
        _lastPointerMoveTick = Environment.TickCount64;
        _pointerVx = 0;
        _pointerVy = 0;
        _starPointerActive = true;

        StarState? nearest = null;
        double bestDistSq = 280.0 * 280.0;
        for (int i = 0; i < _stars.Count; i++)
        {
            StarState star = _stars[i];
            double dx = star.X - pos.X;
            double dy = star.Y - pos.Y;
            double distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                nearest = star;
            }
        }

        if (nearest == null)
            return;

        _grabbedStar = nearest;
        RootViewport.CaptureMouse();
        e.Handled = true;
    }

    private void OnViewportMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ReleaseGrabbedStar();
    }

    private void OnViewportLostMouseCapture(object sender, MouseEventArgs e)
    {
        ReleaseGrabbedStar();
    }

    private void ReleaseGrabbedStar()
    {
        if (_grabbedStar != null)
        {
            long ageMs = Environment.TickCount64 - _lastPointerMoveTick;
            if (ageMs < 140)
            {
                double maxSpeed = 2400.0;
                double speed = Math.Sqrt(_pointerVx * _pointerVx + _pointerVy * _pointerVy);
                if (speed > maxSpeed && speed > 0.001)
                {
                    double scale = maxSpeed / speed;
                    _grabbedStar.Vx = _pointerVx * scale;
                    _grabbedStar.Vy = _pointerVy * scale;
                }
                else
                {
                    _grabbedStar.Vx = _pointerVx;
                    _grabbedStar.Vy = _pointerVy;
                }
            }
            _grabbedStar = null;
        }

        if (RootViewport.IsMouseCaptured)
            RootViewport.ReleaseMouseCapture();
    }

    private void OnRingNodeTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        long now = Environment.TickCount64;
        double elapsed = (now - _ringAnimStartTicks) * 0.001;
        UpdateCyberGridPop();
        UpdateHackerStreams(now);
        UpdateStarField(now, elapsed);

        if (_ringNodes.Count == 0 || RingBackdropLayer.Opacity <= 0.02)
            return;

        const double hoverRadius = 96.0;

        for (int i = 0; i < _ringNodes.Count; i++)
        {
            RingNodeState node = _ringNodes[i];
            double wave = 0.5 + 0.5 * Math.Sin(elapsed * 2.5 - node.Phase * 3.0);
            double idleScale = 1.0 + (node.Major ? 0.36 : 0.28) * wave;
            double idleOpacity = (node.Major ? 0.72 : 0.44) + (node.Major ? 0.28 : 0.42) * wave;
            double radialBreath = (wave - 0.5) * (node.Major ? 4.5 : 3.0);

            double targetHover = 0.0;
            double pushX = 0.0;
            double pushY = 0.0;

            if (_ringPointerActive)
            {
                double dx = node.CenterX - _ringPointerLocal.X;
                double dy = node.CenterY - _ringPointerLocal.Y;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < hoverRadius)
                {
                    double factor = 1.0 - dist / hoverRadius;
                    targetHover = factor * factor;
                    if (dist > 0.5)
                    {
                        pushX = (dx / dist) * targetHover * 14.0;
                        pushY = (dy / dist) * targetHover * 14.0;
                    }
                }
            }

            node.HoverAmount += (targetHover - node.HoverAmount) * 0.22;
            double targetOffsetX = node.UnitX * radialBreath + pushX;
            double targetOffsetY = node.UnitY * radialBreath + pushY;
            node.Offset.X += (targetOffsetX - node.Offset.X) * 0.22;
            node.Offset.Y += (targetOffsetY - node.Offset.Y) * 0.22;

            double scale = idleScale + node.HoverAmount * 1.45;
            node.Scale.ScaleX = scale;
            node.Scale.ScaleY = scale;
            node.Element.Opacity = Math.Min(1.0, idleOpacity + node.HoverAmount * 0.55);

            bool hoverLit = node.HoverAmount > 0.18;
            if (hoverLit != node.IsHoverLit)
            {
                node.IsHoverLit = hoverLit;
                node.Element.Fill = hoverLit
                    ? TextPrimaryBrush
                    : (node.Major ? RingNodeBrightBrush : RingNodeDimBrush);
            }
        }
    }

    private void UpdateCyberGridPop()
    {
        if (_gridPopCells.Count == 0)
            return;

        const double cellSize = 44.0;
        double shiftX = CyberGridShift.X;
        double shiftY = CyberGridShift.Y;

        if (shiftX - _lastGridShiftX < -22.0)
        {
            for (int i = 0; i < _gridPopCells.Count; i++)
            {
                if (_gridPopCells[i].Active)
                    _gridPopCells[i].Col += 1;
            }
        }
        if (shiftY - _lastGridShiftY < -22.0)
        {
            for (int i = 0; i < _gridPopCells.Count; i++)
            {
                if (_gridPopCells[i].Active)
                    _gridPopCells[i].Row += 1;
            }
        }
        _lastGridShiftX = shiftX;
        _lastGridShiftY = shiftY;

        double originX = shiftX - 48.0;
        double originY = shiftY - 48.0;

        if (_starPointerActive)
        {
            double px = _starPointerPos.X;
            double py = _starPointerPos.Y;
            int centerCol = (int)Math.Floor((px - originX) / cellSize);
            int centerRow = (int)Math.Floor((py - originY) / cellSize);
            const double hoverRadius = 115.0;

            for (int dc = -2; dc <= 2; dc++)
            {
                for (int dr = -2; dr <= 2; dr++)
                {
                    int col = centerCol + dc;
                    int row = centerRow + dr;
                    double cx = originX + (col + 0.5) * cellSize;
                    double cy = originY + (row + 0.5) * cellSize;
                    double dx = cx - px;
                    double dy = cy - py;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist >= hoverRadius)
                        continue;

                    double factor = 1.0 - dist / hoverRadius;
                    double target = factor * factor;
                    if (target < 0.03)
                        continue;

                    GridPopCellState? slot = FindOrClaimGridPopCell(col, row);
                    if (slot != null && target > slot.TargetIntensity)
                        slot.TargetIntensity = target;
                }
            }
        }

        for (int i = 0; i < _gridPopCells.Count; i++)
        {
            GridPopCellState cell = _gridPopCells[i];
            if (!cell.Active && cell.TargetIntensity <= 0)
                continue;

            double rate = cell.TargetIntensity > cell.Intensity ? 0.34 : 0.14;
            cell.Intensity += (cell.TargetIntensity - cell.Intensity) * rate;
            cell.TargetIntensity = 0;

            if (cell.Intensity < 0.01)
            {
                cell.Intensity = 0;
                cell.Active = false;
                cell.Element.Visibility = Visibility.Collapsed;
                continue;
            }

            cell.Active = true;
            cell.Element.Visibility = Visibility.Visible;
            cell.Translate.X = originX + cell.Col * cellSize;
            cell.Translate.Y = originY + cell.Row * cellSize;

            double scale = 0.88 + cell.Intensity * 0.24;
            cell.Scale.ScaleX = scale;
            cell.Scale.ScaleY = scale;
            cell.Element.Opacity = cell.Intensity * 0.9;
        }
    }

    private GridPopCellState? FindOrClaimGridPopCell(int col, int row)
    {
        GridPopCellState? fallback = null;
        double lowest = double.MaxValue;

        for (int i = 0; i < _gridPopCells.Count; i++)
        {
            GridPopCellState cell = _gridPopCells[i];
            if (cell.Active && cell.Col == col && cell.Row == row)
                return cell;
            if (!cell.Active)
            {
                fallback = cell;
                break;
            }
            if (cell.Intensity < lowest)
            {
                lowest = cell.Intensity;
                fallback = cell;
            }
        }

        if (fallback != null)
        {
            fallback.Col = col;
            fallback.Row = row;
            fallback.Active = true;
        }
        return fallback;
    }

    private void UpdateHackerStreams(long now)
    {
        if (_hackerStreams.Count == 0)
            return;

        double dt = Math.Clamp((now - _lastHackerTick) * 0.001, 0.001, 0.05);
        _lastHackerTick = now;

        double height = HackerBgCanvas.ActualHeight > 0 ? HackerBgCanvas.ActualHeight : 900.0;

        for (int i = 0; i < _hackerStreams.Count; i++)
        {
            HackerStreamState stream = _hackerStreams[i];
            stream.Y += stream.Speed * dt;
            if (stream.Y > height + 24.0)
                stream.Y = -stream.StreamHeight - 16.0;

            stream.Translate.Y = stream.Y;
        }
    }

    private void UpdateStarField(long now, double elapsed)
    {
        if (_stars.Count == 0)
            return;

        double dt = Math.Clamp((now - _lastStarTick) * 0.001, 0.001, 0.05);
        _lastStarTick = now;

        if (now - _lastPointerMoveTick > 100)
        {
            _pointerVx *= 0.84;
            _pointerVy *= 0.84;
        }

        double width = StarFieldCanvas.ActualWidth > 0 ? StarFieldCanvas.ActualWidth : 1440.0;
        double height = StarFieldCanvas.ActualHeight > 0 ? StarFieldCanvas.ActualHeight : 900.0;
        double drag = Math.Pow(0.22, dt);

        for (int i = 0; i < _stars.Count; i++)
        {
            StarState star = _stars[i];
            bool grabbed = ReferenceEquals(star, _grabbedStar);
            double targetHover = 0.0;

            if (grabbed)
            {
                star.X += (_starPointerPos.X - star.X) * 0.42;
                star.Y += (_starPointerPos.Y - star.Y) * 0.42;
                star.Vx = _pointerVx;
                star.Vy = _pointerVy;
                targetHover = 1.0;
            }
            else
            {
                if (_starPointerActive)
                {
                    double dx = star.X - _starPointerPos.X;
                    double dy = star.Y - _starPointerPos.Y;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 135.0 && dist > 1.0)
                    {
                        double push = 1.0 - dist / 135.0;
                        star.Vx += ((dx / dist) * push * 260.0 + _pointerVx * push * 0.14) * dt;
                        star.Vy += ((dy / dist) * push * 260.0 + _pointerVy * push * 0.14) * dt;
                        targetHover = push;
                    }
                }

                star.Vx = star.BaseVx + (star.Vx - star.BaseVx) * drag;
                star.Vy = star.BaseVy + (star.Vy - star.BaseVy) * drag;

                star.X += star.Vx * dt;
                star.Y += star.Vy * dt;

                double speedNow = Math.Sqrt(star.Vx * star.Vx + star.Vy * star.Vy);
                if (speedNow > 180.0)
                {
                    if (star.X < 10.0)
                    {
                        star.X = 10.0;
                        star.Vx = Math.Abs(star.Vx) * 0.72;
                    }
                    else if (star.X > width - 10.0)
                    {
                        star.X = width - 10.0;
                        star.Vx = -Math.Abs(star.Vx) * 0.72;
                    }

                    if (star.Y < 10.0)
                    {
                        star.Y = 10.0;
                        star.Vy = Math.Abs(star.Vy) * 0.72;
                    }
                    else if (star.Y > height - 10.0)
                    {
                        star.Y = height - 10.0;
                        star.Vy = -Math.Abs(star.Vy) * 0.72;
                    }
                }
                else
                {
                    if (star.Y > height + 30.0)
                        star.Y = -30.0;
                    else if (star.Y < -36.0)
                        star.Y = height + 24.0;

                    if (star.X > width + 30.0)
                        star.X = -24.0;
                    else if (star.X < -30.0)
                        star.X = width + 24.0;
                }
            }

            double speed = Math.Sqrt(star.Vx * star.Vx + star.Vy * star.Vy);
            star.Angle += (star.SpinSpeed + Math.Min(420.0, speed * 0.28)) * dt;
            star.HoverScale += (targetHover - star.HoverScale) * 0.2;

            double twinkle = 0.72 + 0.28 * Math.Sin(elapsed * star.TwinkleSpeed + star.TwinklePhase);
            double speedBoost = Math.Min(0.5, speed / 900.0);
            double scale = (grabbed ? 1.82 : (1.0 + star.HoverScale * 0.58 + speedBoost)) * (0.9 + 0.14 * twinkle);

            star.Scale.ScaleX = scale;
            star.Scale.ScaleY = scale;
            star.Rotate.Angle = star.Angle;
            star.Element.Opacity = grabbed
                ? 1.0
                : Math.Min(1.0, star.BaseOpacity * twinkle + star.HoverScale * 0.42 + speedBoost);

            star.Translate.X = star.X - star.Size * 0.5;
            star.Translate.Y = star.Y - star.Size * 0.5;
        }
    }

    private void StartInfiniteMotion(
        DependencyObject target,
        DependencyProperty property,
        double from,
        double to,
        double seconds,
        bool autoReverse = true
    )
    {
        Storyboard sb = new()
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = autoReverse,
        };
        DoubleAnimation anim = new(from, to, TimeSpan.FromSeconds(seconds))
        {
            EasingFunction = autoReverse ? new SineEase { EasingMode = EasingMode.EaseInOut } : null,
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, new PropertyPath(property));
        sb.Children.Add(anim);
        Timeline.SetDesiredFrameRate(sb, 30);
        sb.Begin(this, true);
        _ambientStoryboards.Add(sb);
    }

    private void PauseAmbientAnimations()
    {
        if (_ambientPaused)
            return;
        _ambientPaused = true;
        foreach (Storyboard storyboard in _ambientStoryboards)
            storyboard.Pause(this);
    }

    private void ResumeAmbientAnimations()
    {
        if (!_ambientPaused)
            return;
        _ambientPaused = false;
        foreach (Storyboard storyboard in _ambientStoryboards)
            storyboard.Resume(this);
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
                ActiveUserPill.Visibility = Visibility.Collapsed;
                AutomationProperties.SetName(ActiveUserPill, string.Empty);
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
        {
            ActiveUserPill.Visibility = Visibility.Collapsed;
            AutomationProperties.SetName(ActiveUserPill, string.Empty);
        }
        if (loading || fallback)
        {
            PrevButton.Visibility = Visibility.Hidden;
            NextButton.Visibility = Visibility.Hidden;
            ClearSlideDots();
            AnimateOpacity(RingBackdropLayer, RingBackdropLayer.Opacity, 0.36, TimeSpan.FromMilliseconds(280));
        }
    }

    private void FocusFallback()
    {
        if (!FallbackView.IsVisible)
            return;
        FallbackLookupBox.Focus();
    }

    private void ResetSlideView()
    {
        StopCountTimer();
        _countPaused = false;
        StopSquadOrbit();
        _nextDelayTimer.Stop();
        _nextDelayed = false;
        NextButton.IsEnabled = true;
        ClearStoryboards(_slideStoryboards);
        ClearSummaryButtons();
        ClearSlideDots();
        _countTargets.Clear();
        _slides.Clear();
        _currentSlideIndex = 0;
        SlideHost.BeginAnimation(OpacityProperty, null);
        SlideHost.Opacity = 1;
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        SlideTranslate.X = 0;
        SlideTranslate.Y = 0;
        SlideHost.Content = null;
    }

    private void BuildSlideDeck(RobloxWrappedData data)
    {
        _slides.Clear();
        _slides.Add(new SlideEntry("welcome", SymbolRegular.Sparkle24, () => BuildWelcomeSlide(data), 0.56));

        if (!HasYearData(data))
        {
            _slides.Add(new SlideEntry("empty_year", SymbolRegular.Clock24, () => BuildEmptyYearSlide(data), 0.4));
            RebuildSlideDots();
            return;
        }

        _slides.Add(new SlideEntry("hero", SymbolRegular.Trophy24, () => BuildHeroStatSlide(data), 0.72));

        if (data.TopExperiences.Count > 0)
            _slides.Add(new SlideEntry("experiences", SymbolRegular.Games24, () => BuildExperiencesSlide(data), 0.24));

        if (data.AccountCreated.HasValue)
            _slides.Add(new SlideEntry("account_age", SymbolRegular.Clock24, () => BuildAccountAgeSlide(data), 0.62));

        if (data.RarestBadge2026 != null)
            _slides.Add(new SlideEntry("badge", SymbolRegular.Ribbon24, () => BuildRarestBadgeSlide(data), 0.52));

        if (data.Squad.Count > 0)
            _slides.Add(new SlideEntry("friends_intro", SymbolRegular.Heart24, BuildFriendsIntroSlide, 0.22));

        if (data.Squad.Count >= 2)
            _slides.Add(new SlideEntry("squad", SymbolRegular.People24, () => BuildSquadSlide(data), 0.24));

        if (data.Sidekick != null)
            _slides.Add(new SlideEntry("sidekick", SymbolRegular.PersonHeart24, () => BuildSidekickSlide(data), 0.22));

        if (data.GroupCount > 0 || !string.IsNullOrEmpty(data.AvatarFullUrl) || data.SavedOutfitsCount > 0)
            _slides.Add(new SlideEntry("identity", SymbolRegular.ShieldCheckmark24, () => BuildIdentityAndGroupsSlide(data), 0.26));

        _slides.Add(new SlideEntry("summary", SymbolRegular.CheckmarkCircle24, () => BuildSummarySlide(data), 0.30));

        RebuildSlideDots();
    }

    private void RebuildSlideDots()
    {
        ClearSlideDots();
        for (int i = 0; i < _slides.Count; i++)
        {
            int targetIndex = i;
            Button dot = new()
            {
                Tag = targetIndex,
                Cursor = System.Windows.Input.Cursors.Hand,
                Margin = new Thickness(5, 0, 5, 0),
                Padding = new Thickness(4, 6, 4, 6),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Template = CreateSimpleContentButtonTemplate(),
            };
            dot.Click += SlideDot_Click;
            SlideDotsPanel.Children.Add(dot);
        }
    }

    private void ClearSlideDots()
    {
        foreach (UIElement child in SlideDotsPanel.Children)
        {
            if (child is Button dot)
                dot.Click -= SlideDot_Click;
        }
        SlideDotsPanel.Children.Clear();
    }

    private void ClearSummaryButtons()
    {
        if (_summaryReplayButton != null)
        {
            _summaryReplayButton.Click -= Replay_Click;
            _summaryReplayButton = null;
        }
        if (_summaryShareButton != null)
        {
            _summaryShareButton.Click -= Share_Click;
            _summaryShareButton = null;
        }
        if (_summaryDoneButton != null)
        {
            _summaryDoneButton.Click -= Close_Click;
            _summaryDoneButton = null;
        }
    }

    private static ControlTemplate CreateSimpleContentButtonTemplate()
    {
        ControlTemplate template = new(typeof(Button));
        FrameworkElementFactory presenter = new(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        template.VisualTree = presenter;
        return template;
    }

    private void UpdateNavigationChrome()
    {
        PrevButton.Visibility = _currentSlideIndex > 0 ? Visibility.Visible : Visibility.Hidden;
        NextButton.Visibility = _slides.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        bool isLast = _currentSlideIndex >= _slides.Count - 1;
        NextButtonIcon.Symbol = isLast ? SymbolRegular.Checkmark24 : SymbolRegular.ArrowRight24;
        NextButton.ToolTip = isLast ? Strings.Common_Close : Strings.Ui_Wrapped_NextTooltip;
        AutomationProperties.SetName(NextButton, isLast ? Strings.Common_Close : Strings.Ui_Wrapped_NextTooltip);

        for (int i = 0; i < SlideDotsPanel.Children.Count && i < _slides.Count; i++)
        {
            if (SlideDotsPanel.Children[i] is not Button dot)
                continue;
            bool active = i == _currentSlideIndex;
            if (active)
            {
                dot.Content = new SymbolIcon
                {
                    Symbol = _slides[i].Icon,
                    FontSize = 14,
                    Foreground = DotActiveBrush,
                };
            }
            else
            {
                dot.Content = new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = DotIdleBrush,
                };
            }
        }
    }

    private void ShowSlide(int index, int direction)
    {
        const string LOG_IDENT = "Wrapped2026Window::ShowSlide";

        if (_slides.Count == 0)
            return;
        index = Math.Clamp(index, 0, _slides.Count - 1);
        _currentSlideIndex = index;

        StopCountTimer();
        StopSquadOrbit();
        _nextDelayTimer.Stop();
        _nextDelayed = false;
        NextButton.IsEnabled = true;
        ClearStoryboards(_slideStoryboards);
        ClearSummaryButtons();
        _countTargets.Clear();

        SlideEntry entry = _slides[index];
        bool isSlowIntro = entry.Key == "friends_intro";
        UpdateNavigationChrome();
        if (isSlowIntro)
        {
            _nextDelayed = true;
            NextButton.IsEnabled = false;
            _nextDelayTimer.Start();
        }
        if (_reducedMotion)
        {
            RingBackdropLayer.BeginAnimation(OpacityProperty, null);
            RingBackdropLayer.Opacity = entry.RingOpacity;
        }
        else
        {
            AnimateOpacity(RingBackdropLayer, RingBackdropLayer.Opacity, entry.RingOpacity, TimeSpan.FromMilliseconds(isSlowIntro ? 950 : 360));
        }

        FrameworkElement content;
        try
        {
            content = entry.Builder();
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            _countTargets.Clear();
            content = BuildSlideErrorSlide();
        }
        SlideHost.Content = content;

        if (_reducedMotion)
        {
            SlideHost.BeginAnimation(OpacityProperty, null);
            SlideHost.Opacity = 1;
            SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            SlideTranslate.X = 0;
            SlideTranslate.Y = 0;
        }
        else
        {
            CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
            TimeSpan duration = TimeSpan.FromMilliseconds(isSlowIntro ? 1150 : 320);

            SlideHost.BeginAnimation(OpacityProperty, null);
            SlideHost.Opacity = 0;
            DoubleAnimation fade = new(0, 1, duration) { EasingFunction = ease };
            SlideHost.BeginAnimation(OpacityProperty, fade);

            double startX = direction * 28.0;
            double startY = direction == 0 ? 18.0 : 8.0;
            switch (entry.Key)
            {
                case "welcome":
                    startX = 0;
                    startY = 12.0;
                    break;
                case "hero":
                    startX = 0;
                    startY = 42.0;
                    break;
                case "experiences":
                    startX = direction >= 0 ? 56.0 : -56.0;
                    startY = 0;
                    break;
                case "account_age":
                    startX = 0;
                    startY = 24.0;
                    break;
                case "badge":
                    startX = 0;
                    startY = -36.0;
                    break;
                case "friends_intro":
                    startX = 0;
                    startY = 16.0;
                    break;
                case "squad":
                    startX = 0;
                    startY = 0;
                    break;
                case "sidekick":
                    startX = -48.0;
                    startY = 18.0;
                    break;
                case "identity":
                    startX = 0;
                    startY = 36.0;
                    break;
                case "summary":
                    startX = 0;
                    startY = 0;
                    break;
            }

            SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
            SlideTranslate.X = startX;
            SlideTranslate.Y = startY;
            SlideTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, duration) { EasingFunction = ease });
            SlideTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, duration) { EasingFunction = ease });
        }

        if (_countTargets.Count > 0)
        {
            if (_reducedMotion)
            {
                foreach ((TextBlock target, long goal, string suffix) in _countTargets)
                    target.Text = goal.ToString("N0", CultureInfo.CurrentCulture) + suffix;
                _countTargets.Clear();
            }
            else
            {
                _countStartTicks = Environment.TickCount64;
                if (IsActive)
                    _countTimer.Start();
                else
                {
                    _countPaused = true;
                    _countPausedAtTicks = _countStartTicks;
                }
            }
        }
    }

    private void OnNextDelayTimerTick(object? sender, EventArgs e)
    {
        if (_disposed)
            return;
        _nextDelayTimer.Stop();
        _nextDelayed = false;
        NextButton.IsEnabled = true;
    }

    private void AdvanceSlide()
    {
        if (_nextDelayed)
            return;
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

    private static bool HasYearData(RobloxWrappedData data)
    {
        if (data.TotalHours2026 > 0 || data.TotalSessions2026 > 0)
            return true;
        if (data.Badges2026Count > 0 || data.Purchases2026Count > 0)
            return true;
        if (data.TopExperiences.Count > 0)
            return true;
        if (data.Squad.Count > 0 || data.Sidekick != null || data.FriendsCount > 0)
            return true;
        if (data.GroupCount > 0 || data.SavedOutfitsCount > 0)
            return true;
        foreach (WrappedFriend friend in data.Squad)
        {
            if (friend.ChatMessages > 0 || friend.ChatConversations > 0)
                return true;
        }
        return false;
    }

    private static FrameworkElement BuildSlideErrorSlide()
    {
        return new TextBlock
        {
            Text = Strings.Ui_Wrapped_LoadFailedMessage,
            FontSize = 20,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
        };
    }

    private FrameworkElement BuildEmptyYearSlide(RobloxWrappedData data)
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

        string headline = lines[Random.Shared.Next(lines.Length)];
        string subline = Random.Shared.Next(2) == 0
            ? string.Format(Strings.Ui_Wrapped_EmptyHint1, App.WrappedYear)
            : string.Format(Strings.Ui_Wrapped_EmptyHint2, App.WrappedYear);

        StackPanel root = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 620,
        };

        SymbolIcon icon = new()
        {
            Symbol = SymbolRegular.Sparkle24,
            FontSize = 54,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 18),
        };
        root.Children.Add(icon);

        Border tag = CreateTagPill(string.Format(Strings.Ui_Wrapped_ShortBrand, App.WrappedYear), bright: true);
        tag.HorizontalAlignment = HorizontalAlignment.Center;
        tag.Margin = new Thickness(0, 0, 0, 16);
        root.Children.Add(tag);

        root.Children.Add(new TextBlock
        {
            Text = headline,
            FontSize = 30,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 600,
            Margin = new Thickness(0, 0, 0, 14),
        });

        root.Children.Add(new TextBlock
        {
            Text = subline,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 560,
        });

        return root;
    }

    private FrameworkElement BuildWelcomeSlide(RobloxWrappedData data)
    {
        StackPanel root = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 680,
        };

        Border avatarRing = new()
        {
            Width = 148,
            Height = 148,
            CornerRadius = new CornerRadius(74),
            BorderBrush = CyanBrush,
            BorderThickness = new Thickness(2.5),
            Background = CardBgBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 22),
        };
        avatarRing.Child = CreateCircularImage(data.HeadshotUrl, 140, SymbolRegular.Person24);
        root.Children.Add(avatarRing);

        Border tag = CreateTagPill(string.Format(Strings.Ui_Wrapped_BrandWithYear, App.WrappedYear), bright: true);
        tag.HorizontalAlignment = HorizontalAlignment.Center;
        tag.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(tag);

        StackPanel nameRow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        nameRow.Children.Add(new TextBlock
        {
            Text = data.DisplayLabel,
            FontSize = 46,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 620,
        });
        if (data.Verified)
        {
            nameRow.Children.Add(new SymbolIcon
            {
                Symbol = SymbolRegular.CheckmarkCircle24,
                FontSize = 26,
                Foreground = CyanBrush,
                Margin = new Thickness(10, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        root.Children.Add(nameRow);

        root.Children.Add(new TextBlock
        {
            Text = "@" + data.Username,
            FontSize = 18,
            FontWeight = FontWeights.Medium,
            Foreground = CyanSoftBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 20),
        });

        WrapPanel chips = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (data.AccountCreated.HasValue)
            chips.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_JoinedYear, data.AccountCreated.Value.ToLocalTime())));
        if (data.FriendsCount > 0)
            chips.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_FriendsCount, data.FriendsCount)));
        if (data.FollowersCount > 0)
            chips.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_FollowersCount, data.FollowersCount)));
        if (data.Premium)
            chips.Children.Add(CreateSubtleChip(Strings.Ui_Wrapped_Premium));
        if (chips.Children.Count > 0)
            root.Children.Add(chips);

        root.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_PoweredBy,
            FontSize = 14,
            Foreground = CyanMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 20, 0, 0),
        });

        return root;
    }

    private FrameworkElement BuildHeroStatSlide(RobloxWrappedData data)
    {
        StackPanel root = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 620,
        };

        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 12),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.Trophy24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = data.HeroStatLabel,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        root.Children.Add(eyebrow);

        TextBlock bigNumber = new()
        {
            Text = "0",
            FontSize = 98,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            LineHeight = 102,
        };
        RegisterCountUp(bigNumber, data.HeroStatValue, data.HeroStatPlus ? "+" : string.Empty);
        root.Children.Add(bigNumber);

        Border badge = CreateTagPill(data.HeroStatBadgeText, bright: true);
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        badge.Margin = new Thickness(0, 12, 0, 14);
        root.Children.Add(badge);

        root.Children.Add(new TextBlock
        {
            Text = data.HeroStatSubtitle,
            FontSize = 18,
            LineHeight = 26,
            Foreground = CyanSoftBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 480,
        });

        return root;
    }

    private FrameworkElement BuildExperiencesSlide(RobloxWrappedData data)
    {
        Grid grid = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 980,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(500) });

        StackPanel left = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 4),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.Games24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_FavoriteTag,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(eyebrow);

        left.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_Experiences,
            FontSize = 44,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            Margin = new Thickness(0, 0, 0, 10),
        });
        left.Children.Add(new TextBlock
        {
            Text = string.Format(Strings.Ui_Wrapped_ExperiencesSubtitle, App.WrappedYear),
            FontSize = 17,
            LineHeight = 25,
            Foreground = CyanSoftBrush,
            TextWrapping = TextWrapping.Wrap,
        });

        if (data.TopGenre.Length > 0)
        {
            Border genreChip = CreateSubtleChip(string.Format(Strings.Ui_Wrapped_TopGenre, data.TopGenre));
            genreChip.HorizontalAlignment = HorizontalAlignment.Left;
            genreChip.Margin = new Thickness(0, 18, 0, 0);
            left.Children.Add(genreChip);
        }
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        StackPanel right = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
        };
        for (int i = 0; i < data.TopExperiences.Count && i < 3; i++)
        {
            WrappedExperience exp = data.TopExperiences[i];
            Border card = BuildExperienceCard(exp, i + 1);
            card.Margin = new Thickness(0, 0, 0, i < 2 ? 14 : 0);
            ApplyStaggerSlideIn(card, 38, 0, TimeSpan.FromMilliseconds(90 * i), TimeSpan.FromMilliseconds(380));
            right.Children.Add(card);
        }
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        return grid;
    }

    private FrameworkElement BuildAccountAgeSlide(RobloxWrappedData data)
    {
        DateTimeOffset created = data.AccountCreated!.Value;
        long daysOnRoblox = Math.Max(1, (long)(DateTimeOffset.UtcNow - created).TotalDays);

        StackPanel root = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 620,
        };

        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.Clock24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_RobloxJourney,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        root.Children.Add(eyebrow);

        TextBlock countBlock = new()
        {
            Text = "0",
            FontSize = 72,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        RegisterCountUp(countBlock, daysOnRoblox, string.Empty);
        root.Children.Add(countBlock);

        root.Children.Add(new TextBlock
        {
            Text = daysOnRoblox == 1 ? Strings.Ui_Wrapped_DayOnRoblox : Strings.Ui_Wrapped_DaysOnRoblox,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = CyanMutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 16),
        });

        root.Children.Add(new TextBlock
        {
            Text = string.Format(Strings.Ui_Wrapped_JoinedDate, created.ToLocalTime()),
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        if (data.Username.Length > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = "@" + data.Username,
                FontSize = 15,
                Foreground = CyanSoftBrush,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }

        return root;
    }

    private Border BuildExperienceCard(WrappedExperience exp, int rank)
    {
        bool first = rank == 1;
        Border card = new()
        {
            Background = first ? CardHighlightBgBrush : CardBgBrush,
            BorderBrush = first ? BorderBrightBrush : BorderSubtleBrush,
            BorderThickness = new Thickness(first ? 1.5 : 1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(18, 14, 14, 14),
        };

        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel textStack = new()
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
        };

        StackPanel rankRow = new() { Orientation = Orientation.Horizontal };
        rankRow.Children.Add(new TextBlock
        {
            Text = "#" + rank,
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            Foreground = CyanBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (exp.PrimaryMetric.Length > 0)
        {
            Border metricBadge = CreateTagPill(exp.PrimaryMetric, bright: first);
            metricBadge.Margin = new Thickness(10, 0, 0, 0);
            rankRow.Children.Add(metricBadge);
        }
        textStack.Children.Add(rankRow);

        textStack.Children.Add(new TextBlock
        {
            Text = exp.Name,
            FontSize = first ? 20 : 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 6, 0, 0),
        });

        if (exp.Subtitle.Length > 0)
        {
            textStack.Children.Add(new TextBlock
            {
                Text = exp.Subtitle,
                FontSize = 13,
                Foreground = CyanMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 3, 0, 0),
            });
        }
        Grid.SetColumn(textStack, 0);
        layout.Children.Add(textStack);

        Border iconHost = new()
        {
            Width = first ? 78 : 66,
            Height = first ? 78 : 66,
            CornerRadius = new CornerRadius(4),
            Background = CreateFrozenBrush(Color.FromArgb(0xFF, 0x16, 0x0A, 0x2B)),
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (exp.IconUrl.Length > 0)
        {
            Image icon = new() { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            DynamicRenderSystem.SetLazyImageSource(icon, exp.IconUrl);
            iconHost.Child = icon;
        }
        else
        {
            iconHost.Child = new SymbolIcon
            {
                Symbol = SymbolRegular.Games24,
                FontSize = 26,
                Foreground = CyanBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        Grid.SetColumn(iconHost, 1);
        layout.Children.Add(iconHost);

        card.Child = layout;
        return card;
    }

    private static string FormatWinRate(double percent)
    {
        if (percent <= 0)
            return "<0.01%";
        if (percent < 0.01)
            return "<0.01%";
        if (percent < 0.1)
            return percent.ToString("0.###", CultureInfo.CurrentCulture) + "%";
        if (percent < 1)
            return percent.ToString("0.###", CultureInfo.CurrentCulture) + "%";
        if (percent < 10)
            return percent.ToString("0.##", CultureInfo.CurrentCulture) + "%";
        return percent.ToString("0.#", CultureInfo.CurrentCulture) + "%";
    }

    private FrameworkElement BuildRarestBadgeSlide(RobloxWrappedData data)
    {
        WrappedBadge badge = data.RarestBadge2026!;
        StackPanel root = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 640,
        };

        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 18),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.Ribbon24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = string.Format(Strings.Ui_Wrapped_RarestTrophy, App.WrappedYear),
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        root.Children.Add(eyebrow);

        Border iconFrame = new()
        {
            Width = 148,
            Height = 148,
            CornerRadius = new CornerRadius(74),
            Background = CardHighlightBgBrush,
            BorderBrush = CyanBrush,
            BorderThickness = new Thickness(2.5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 22),
        };
        iconFrame.Child = CreateCircularImage(badge.IconUrl, 138, SymbolRegular.Ribbon24);
        root.Children.Add(iconFrame);

        string rarityText = badge.WinRateKnown
            ? string.Format(Strings.Ui_Wrapped_WinRate, FormatWinRate(badge.WinRatePercent))
            : string.Format(Strings.Ui_Wrapped_Awarded, badge.AwardedCount);
        Border rarityPill = CreateTagPill(rarityText, bright: true);
        rarityPill.HorizontalAlignment = HorizontalAlignment.Center;
        rarityPill.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(rarityPill);

        root.Children.Add(new TextBlock
        {
            Text = badge.Name,
            FontSize = 34,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        string gameLine = badge.GameName.Length > 0
            ? string.Format(Strings.Ui_Wrapped_UnlockedInGame, badge.GameName, badge.AwardedUtc.ToLocalTime())
            : string.Format(Strings.Ui_Wrapped_UnlockedOn, badge.AwardedUtc.ToLocalTime());
        root.Children.Add(new TextBlock
        {
            Text = gameLine,
            FontSize = 15.5,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        });

        if (badge.Description.Length > 0)
        {
            root.Children.Add(new TextBlock
            {
                Text = badge.Description,
                FontSize = 13.5,
                Foreground = CyanMutedBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 56,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
                MaxWidth = 520,
            });
        }

        return root;
    }

    private FrameworkElement BuildFriendsIntroSlide()
    {
        return new TextBlock
        {
            Text = Strings.Ui_Wrapped_FriendsIntro,
            FontSize = 25,
            LineHeight = 36,
            FontWeight = FontWeights.Medium,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
        };
    }

    private FrameworkElement BuildSquadSlide(RobloxWrappedData data)
    {
        Canvas stage = new()
        {
            Width = 860,
            Height = 520,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        StackPanel center = new()
        {
            Width = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.People24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_YourRoblox,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        center.Children.Add(eyebrow);

        center.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_Squad,
            FontSize = 46,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        center.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_SquadSubtitle,
            FontSize = 16,
            LineHeight = 23,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        StopSquadOrbit();

        Panel.SetZIndex(center, 1);
        Canvas.SetLeft(center, 250);
        Canvas.SetTop(center, 185);
        stage.Children.Add(center);

        int orbCount = Math.Min(data.Squad.Count, 3);
        for (int i = 0; i < orbCount; i++)
        {
            WrappedFriend friend = data.Squad[i];
            FrameworkElement orb = BuildLabeledFriendOrb(friend, 112);
            ScaleTransform scale = new(1, 1);
            orb.RenderTransformOrigin = new Point(0.5, 0.5);
            orb.RenderTransform = scale;
            Panel.SetZIndex(orb, 2);

            double baseAngle = -Math.PI * 0.5 + (Math.PI * 2.0 * i) / orbCount;
            SquadOrbState state = new()
            {
                Element = orb,
                Scale = scale,
                BaseAngle = baseAngle,
                BobPhase = i * 2.1,
            };
            orb.Tag = state;
            orb.MouseEnter += OnSquadOrbMouseEnter;
            orb.MouseLeave += OnSquadOrbMouseLeave;
            _squadOrbs.Add(state);
            stage.Children.Add(orb);

            ApplyStaggerSlideIn(orb, 0, 16, TimeSpan.FromMilliseconds(100 * i), TimeSpan.FromMilliseconds(360));
        }

        if (_squadOrbs.Count > 0)
        {
            _squadOrbitStartTicks = Environment.TickCount64;
            UpdateSquadOrbPositions(0);
            if (IsActive && !_reducedMotion)
                _squadOrbitTimer.Start();
        }

        return stage;
    }

    private void StopSquadOrbit()
    {
        _squadOrbitTimer.Stop();
        for (int i = 0; i < _squadOrbs.Count; i++)
        {
            FrameworkElement element = _squadOrbs[i].Element;
            element.MouseEnter -= OnSquadOrbMouseEnter;
            element.MouseLeave -= OnSquadOrbMouseLeave;
            element.Tag = null;
        }
        _squadOrbs.Clear();
    }

    private void OnSquadOrbMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is SquadOrbState state)
        {
            state.IsHovered = true;
            Panel.SetZIndex(element, 20);
        }
    }

    private void OnSquadOrbMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is SquadOrbState state)
        {
            state.IsHovered = false;
            Panel.SetZIndex(element, 2);
        }
    }

    private void OnSquadOrbitTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _squadOrbs.Count == 0)
            return;

        double elapsed = (Environment.TickCount64 - _squadOrbitStartTicks) * 0.001;
        UpdateSquadOrbPositions(elapsed);
    }

    private void UpdateSquadOrbPositions(double elapsed)
    {
        const double orbitCenterX = 368.0;
        const double orbitCenterY = 190.0;
        const double radiusX = 230.0;
        const double radiusY = 172.0;
        const double angularSpeed = 0.34;

        for (int i = 0; i < _squadOrbs.Count; i++)
        {
            SquadOrbState state = _squadOrbs[i];
            double angle = state.BaseAngle + elapsed * angularSpeed;
            double bobY = Math.Sin(elapsed * 2.1 + state.BobPhase) * 7.0;
            double left = orbitCenterX + Math.Cos(angle) * radiusX;
            double top = orbitCenterY + Math.Sin(angle) * radiusY + bobY;
            Canvas.SetLeft(state.Element, left);
            Canvas.SetTop(state.Element, top);

            double targetHover = state.IsHovered ? 1.0 : 0.0;
            state.HoverAmount += (targetHover - state.HoverAmount) * 0.18;
            double scale = 1.0 + state.HoverAmount * 0.14;
            state.Scale.ScaleX = scale;
            state.Scale.ScaleY = scale;
        }
    }

    private FrameworkElement BuildSidekickSlide(RobloxWrappedData data)
    {
        WrappedFriend sidekick = data.Sidekick!;
        Canvas stage = new()
        {
            Width = 860,
            Height = 520,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        Line connector = new()
        {
            X1 = 230,
            Y1 = 330,
            X2 = 640,
            Y2 = 160,
            Stroke = CyanBrush,
            StrokeThickness = 1.6,
            Opacity = 0.52,
            StrokeDashArray = new DoubleCollection { 450, 450 },
            StrokeDashOffset = 450,
        };
        stage.Children.Add(connector);

        Storyboard drawLine = new();
        DoubleAnimation dashAnim = new(450, 0, TimeSpan.FromMilliseconds(750))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(dashAnim, connector);
        Storyboard.SetTargetProperty(dashAnim, new PropertyPath(Shape.StrokeDashOffsetProperty));
        drawLine.Children.Add(dashAnim);
        drawLine.Begin();
        _slideStoryboards.Add(drawLine);

        FrameworkElement selfOrb = BuildCircleAvatarOrb(data.HeadshotUrl, 118, SymbolRegular.Person24);
        Canvas.SetLeft(selfOrb, 585);
        Canvas.SetTop(selfOrb, 102);
        stage.Children.Add(selfOrb);
        ApplyStaggerSlideIn(selfOrb, 0, -14, TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(340));

        FrameworkElement sidekickOrb = BuildLabeledFriendOrb(sidekick, 118);
        Canvas.SetLeft(sidekickOrb, 155);
        Canvas.SetTop(sidekickOrb, 282);
        stage.Children.Add(sidekickOrb);
        ApplyStaggerSlideIn(sidekickOrb, 0, 14, TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(340));

        StackPanel center = new()
        {
            Width = 370,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        StackPanel eyebrow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4),
        };
        eyebrow.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.PersonHeart24,
            FontSize = 15,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        eyebrow.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_YourRoblox,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        center.Children.Add(eyebrow);

        center.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_Sidekick,
            FontSize = 44,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        center.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_SidekickSubtitle,
            FontSize = 16.5,
            LineHeight = 24,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        StackPanel statsRow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0),
        };
        string presenceLabel = sidekick.PresenceKind switch
        {
            FriendPresenceKind.InGame => sidekick.LastLocation.Length > 0 ? string.Format(Strings.Ui_Wrapped_Playing, sidekick.LastLocation) : Strings.Ui_Wrapped_InGame,
            FriendPresenceKind.InStudio => Strings.Ui_Wrapped_InStudio,
            FriendPresenceKind.Online => Strings.Ui_Wrapped_OnlineNow,
            _ => "@" + sidekick.Username,
        };
        statsRow.Children.Add(CreateInlineStat(SymbolRegular.Person24, presenceLabel));
        if (sidekick.ChatMessages > 0)
        {
            string msgSuffix = sidekick.ChatMessages >= 100 ? "+" : string.Empty;
            string msgText = sidekick.ChatMessages == 1
                ? string.Format(Strings.Ui_Wrapped_MessageCount, sidekick.ChatMessages, msgSuffix)
                : string.Format(Strings.Ui_Wrapped_MessagesCount, sidekick.ChatMessages, msgSuffix);
            statsRow.Children.Add(CreateInlineStat(SymbolRegular.Chat24, msgText));
        }
        else if (sidekick.HasRecentChat)
        {
            int chatCount = Math.Max(1, sidekick.ChatConversations);
            string chatText = chatCount == 1
                ? string.Format(Strings.Ui_Wrapped_ChatCount, chatCount)
                : string.Format(Strings.Ui_Wrapped_ChatsCount, chatCount);
            statsRow.Children.Add(CreateInlineStat(SymbolRegular.Chat24, chatText));
        }
        else if (sidekick.Nickname.Length > 0)
            statsRow.Children.Add(CreateInlineStat(SymbolRegular.Star24, sidekick.Nickname));
        center.Children.Add(statsRow);

        Canvas.SetLeft(center, 245);
        Canvas.SetTop(center, 180);
        stage.Children.Add(center);

        return stage;
    }

    private FrameworkElement BuildIdentityAndGroupsSlide(RobloxWrappedData data)
    {
        bool hasAvatar = !string.IsNullOrEmpty(data.AvatarFullUrl) || !string.IsNullOrEmpty(data.AvatarRigType) || data.SavedOutfitsCount > 0;
        bool hasGroups = data.GroupCount > 0;

        Grid grid = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 940,
        };

        if (hasAvatar && hasGroups)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(430) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(430) });

            Border avatarCard = BuildAvatarShowcaseCard(data);
            Grid.SetColumn(avatarCard, 0);
            grid.Children.Add(avatarCard);

            Border groupCard = BuildGroupsShowcaseCard(data);
            Grid.SetColumn(groupCard, 2);
            grid.Children.Add(groupCard);

            ApplyStaggerSlideIn(avatarCard, -22, 0, TimeSpan.Zero, TimeSpan.FromMilliseconds(360));
            ApplyStaggerSlideIn(groupCard, 22, 0, TimeSpan.FromMilliseconds(110), TimeSpan.FromMilliseconds(360));
        }
        else if (hasAvatar)
        {
            Border avatarCard = BuildAvatarShowcaseCard(data);
            avatarCard.Width = 520;
            grid.Children.Add(avatarCard);
        }
        else
        {
            Border groupCard = BuildGroupsShowcaseCard(data);
            groupCard.Width = 520;
            grid.Children.Add(groupCard);
        }

        return grid;
    }

    private Border BuildAvatarShowcaseCard(RobloxWrappedData data)
    {
        Border card = new()
        {
            Background = CardBgBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(26),
        };
        StackPanel stack = new();

        Border tag = CreateTagPill(Strings.Ui_Wrapped_AvatarStyle, bright: true);
        tag.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(tag);

        if (!string.IsNullOrEmpty(data.AvatarFullUrl))
        {
            Image avatar = new()
            {
                Height = 230,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 14),
            };
            RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
            DynamicRenderSystem.SetLazyImageSource(avatar, data.AvatarFullUrl);
            stack.Children.Add(avatar);
        }

        string rigLabel = string.IsNullOrEmpty(data.AvatarRigType) ? Strings.Ui_Wrapped_RobloxAvatar : string.Format(Strings.Ui_Wrapped_Rig, data.AvatarRigType);
        stack.Children.Add(new TextBlock
        {
            Text = rigLabel,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        WrapPanel pills = new()
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
        };
        if (data.EquippedAssetsCount > 0)
            pills.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_EquippedItems, data.EquippedAssetsCount)));
        if (data.SavedOutfitsCount > 0)
            pills.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_SavedOutfits, data.SavedOutfitsCount)));
        if (data.Purchases2026Count > 0)
            pills.Children.Add(CreateSubtleChip(string.Format(Strings.Ui_Wrapped_CollectedIn, data.Purchases2026Count, data.Purchases2026Capped ? "+" : string.Empty, App.WrappedYear)));
        if (pills.Children.Count > 0)
            stack.Children.Add(pills);

        card.Child = stack;
        return card;
    }

    private Border BuildGroupsShowcaseCard(RobloxWrappedData data)
    {
        Border card = new()
        {
            Background = CardBgBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(26),
        };
        StackPanel stack = new() { VerticalAlignment = VerticalAlignment.Center };

        Border tag = CreateTagPill(Strings.Ui_Wrapped_Communities, bright: true);
        tag.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(tag);

        TextBlock countBlock = new()
        {
            Text = data.GroupCount.ToString(CultureInfo.CurrentCulture),
            FontSize = 54,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            Margin = new Thickness(0, 14, 0, 2),
        };
        RegisterCountUp(countBlock, data.GroupCount, string.Empty);
        stack.Children.Add(countBlock);

        stack.Children.Add(new TextBlock
        {
            Text = data.GroupCount == 1 ? Strings.Ui_Wrapped_RobloxGroupJoined : Strings.Ui_Wrapped_RobloxGroupsJoined,
            FontSize = 16,
            Foreground = CyanSoftBrush,
            Margin = new Thickness(0, 0, 0, 20),
        });

        if (data.FeaturedGroup is { } group)
        {
            Border featured = new()
            {
                Background = CardHighlightBgBrush,
                BorderBrush = BorderBrightBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(14),
            };
            Grid g = new();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border emblem = new()
            {
                Width = 64,
                Height = 64,
                CornerRadius = new CornerRadius(4),
                Background = CreateFrozenBrush(Color.FromArgb(0xFF, 0x16, 0x0A, 0x2B)),
                Margin = new Thickness(0, 0, 14, 0),
                ClipToBounds = true,
            };
            if (group.IconUrl.Length > 0)
            {
                Image img = new() { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                DynamicRenderSystem.SetLazyImageSource(img, group.IconUrl);
                emblem.Child = img;
            }
            else
            {
                emblem.Child = new SymbolIcon
                {
                    Symbol = SymbolRegular.ShieldCheckmark24,
                    FontSize = 26,
                    Foreground = CyanBrush,
                };
            }
            g.Children.Add(emblem);

            StackPanel info = new() { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = group.IsPrimary ? Strings.Ui_Wrapped_PrimaryGroup : Strings.Ui_Wrapped_TopGroup,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = CyanBrush,
            });
            info.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 2),
            });
            string roleDetail = group.RoleName.Length > 0
                ? string.Format(Strings.Ui_Wrapped_GroupMembers, group.RoleName, group.MemberCount)
                : string.Format(Strings.Ui_Wrapped_GroupMembersOnly, group.MemberCount);
            info.Children.Add(new TextBlock
            {
                Text = roleDetail,
                FontSize = 12.5,
                Foreground = CyanMutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            g.Children.Add(info);
            featured.Child = g;
            stack.Children.Add(featured);
        }

        card.Child = stack;
        return card;
    }

    private FrameworkElement BuildSummarySlide(RobloxWrappedData data)
    {
        Border card = new()
        {
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = CardBgBrush,
            BorderBrush = BorderBrightBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(32, 28, 32, 28),
        };

        StackPanel stack = new();

        Grid header = new();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Border avatar = new()
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            BorderBrush = CyanBrush,
            BorderThickness = new Thickness(2),
            Margin = new Thickness(0, 0, 16, 0),
        };
        avatar.Child = CreateCircularImage(data.HeadshotUrl, 58, SymbolRegular.Person24);
        header.Children.Add(avatar);

        StackPanel nameStack = new() { VerticalAlignment = VerticalAlignment.Center };
        nameStack.Children.Add(new TextBlock
        {
            Text = data.DisplayLabel,
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        string subLine = "@" + data.Username + (data.AccountCreated.HasValue
            ? " · " + string.Format(Strings.Ui_Wrapped_SinceYear, data.AccountCreated.Value.ToLocalTime())
            : string.Empty);
        nameStack.Children.Add(new TextBlock
        {
            Text = subLine,
            FontSize = 13.5,
            Foreground = CyanSoftBrush,
        });
        Grid.SetColumn(nameStack, 1);
        header.Children.Add(nameStack);

        Border yearPill = CreateTagPill(string.Format(Strings.Ui_Wrapped_ShortBrand, App.WrappedYear), bright: true);
        yearPill.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(yearPill, 2);
        header.Children.Add(yearPill);

        stack.Children.Add(header);

        System.Windows.Controls.Primitives.UniformGrid bento = new()
        {
            Columns = 2,
            Margin = new Thickness(0, 22, 0, 22),
        };

        bento.Children.Add(BuildSummaryTile(
            data.HeroStatLabel,
            data.HeroStatValue.ToString("N0", CultureInfo.CurrentCulture) + (data.HeroStatPlus ? "+" : string.Empty),
            data.HeroStatBadgeText,
            new Thickness(0, 0, 8, 12)
        ));

        if (data.TopExperiences.Count > 0)
        {
            WrappedExperience top = data.TopExperiences[0];
            bento.Children.Add(BuildSummaryTile(
                Strings.Ui_Wrapped_TopExperience,
                top.Name,
                top.PrimaryMetric.Length > 0 ? top.PrimaryMetric : top.CreatorName,
                new Thickness(8, 0, 0, 12)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                Strings.Ui_Wrapped_AvatarRig,
                string.IsNullOrEmpty(data.AvatarRigType) ? Strings.Ui_Wrapped_Roblox : data.AvatarRigType,
                data.SavedOutfitsCount > 0 ? string.Format(Strings.Ui_Wrapped_SavedOutfits, data.SavedOutfitsCount) : Strings.Ui_Wrapped_ReadyToPlay,
                new Thickness(8, 0, 0, 12)
            ));
        }

        if (data.Sidekick != null)
        {
            bento.Children.Add(BuildSummaryTile(
                Strings.Ui_Wrapped_RobloxSidekick,
                data.Sidekick.Label,
                "@" + data.Sidekick.Username,
                new Thickness(0, 0, 8, 0)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                Strings.Ui_Wrapped_FriendsFollowers,
                data.FriendsCount.ToString("N0", CultureInfo.CurrentCulture),
                string.Format(Strings.Ui_Wrapped_Followers, data.FollowersCount),
                new Thickness(0, 0, 8, 0)
            ));
        }

        if (data.RarestBadge2026 != null)
        {
            string rarity = data.RarestBadge2026.WinRateKnown
                ? string.Format(Strings.Ui_Wrapped_WinRateLower, FormatWinRate(data.RarestBadge2026.WinRatePercent))
                : data.RarestBadge2026.GameName;
            bento.Children.Add(BuildSummaryTile(
                string.Format(Strings.Ui_Wrapped_RarestBadge, App.WrappedYear),
                data.RarestBadge2026.Name,
                rarity,
                new Thickness(8, 0, 0, 0)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                Strings.Ui_Wrapped_Communities,
                string.Format(Strings.Ui_Wrapped_GroupsCount, data.GroupCount),
                data.FeaturedGroup != null ? data.FeaturedGroup.Name : Strings.Ui_Wrapped_RobloxCommunities,
                new Thickness(8, 0, 0, 0)
            ));
        }

        stack.Children.Add(bento);

        StackPanel footer = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        Button replayBtn = new()
        {
            Style = (Style)FindResource("WrappedSecondaryButtonStyle"),
            Margin = new Thickness(0, 0, 10, 0),
        };
        StackPanel replayContent = new() { Orientation = Orientation.Horizontal };
        replayContent.Children.Add(new SymbolIcon
        {
            Symbol = SymbolRegular.ArrowRepeatAll24,
            FontSize = 15,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = TextPrimaryBrush,
        });
        replayContent.Children.Add(new TextBlock
        {
            Text = Strings.Ui_Wrapped_Replay,
            VerticalAlignment = VerticalAlignment.Center,
        });
        replayBtn.Content = replayContent;
        replayBtn.Click += Replay_Click;
        _summaryReplayButton = replayBtn;
        footer.Children.Add(replayBtn);

        if (data.UserId > 0)
        {
            Button shareBtn = new()
            {
                Style = (Style)FindResource("WrappedSecondaryButtonStyle"),
                Margin = new Thickness(0, 0, 10, 0),
            };
            StackPanel shareContent = new() { Orientation = Orientation.Horizontal };
            shareContent.Children.Add(new SymbolIcon
            {
                Symbol = SymbolRegular.Share24,
                FontSize = 15,
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = TextPrimaryBrush,
            });
            shareContent.Children.Add(new TextBlock
            {
                Text = Strings.Ui_Wrapped_Share,
                VerticalAlignment = VerticalAlignment.Center,
            });
            shareBtn.Content = shareContent;
            shareBtn.Click += Share_Click;
            _summaryShareButton = shareBtn;
            footer.Children.Add(shareBtn);
        }

        Button doneBtn = new()
        {
            Style = (Style)FindResource("WrappedActionButtonStyle"),
            Content = Strings.Common_Close,
        };
        doneBtn.Click += Close_Click;
        _summaryDoneButton = doneBtn;
        footer.Children.Add(doneBtn);

        stack.Children.Add(footer);
        card.Child = stack;
        return card;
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

        BeginClose();
        ShowTopmostMessage(Strings.Menu_FastFlagEditor_JsonCopiedToClipboard, MessageBoxImage.Information);
    }

    private static Border BuildSummaryTile(string label, string value, string detail, Thickness margin)
    {
        Border tile = new()
        {
            Margin = margin,
            Padding = new Thickness(16, 14, 16, 14),
            Background = CardHighlightBgBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
        };
        StackPanel stack = new();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Foreground = CyanBrush,
        });
        stack.Children.Add(new TextBlock
        {
            Text = value,
            FontSize = 22,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 2),
        });
        stack.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = 12.5,
            Foreground = CyanMutedBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        tile.Child = stack;
        return tile;
    }

    private FrameworkElement BuildLabeledFriendOrb(WrappedFriend friend, double diameter)
    {
        Grid container = new()
        {
            Width = diameter + 48,
            Height = diameter + 24,
        };

        FrameworkElement orb = BuildCircleAvatarOrb(friend.HeadshotUrl, diameter, SymbolRegular.Person24);
        orb.HorizontalAlignment = HorizontalAlignment.Left;
        orb.VerticalAlignment = VerticalAlignment.Top;
        container.Children.Add(orb);

        Border nameTag = new()
        {
            Background = CyanBrush,
            BorderBrush = DarkInkBrush,
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 4, 8),
            MaxWidth = 136,
        };
        nameTag.Child = new TextBlock
        {
            Text = friend.Label.ToUpperInvariant(),
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = DarkInkBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        container.Children.Add(nameTag);
        return container;
    }

    private static FrameworkElement BuildCircleAvatarOrb(string url, double diameter, SymbolRegular fallbackSymbol)
    {
        Border ring = new()
        {
            Width = diameter,
            Height = diameter,
            CornerRadius = new CornerRadius(diameter * 0.5),
            Background = CardHighlightBgBrush,
            BorderBrush = CyanBrush,
            BorderThickness = new Thickness(2),
        };
        ring.Child = CreateCircularImage(url, diameter - 6, fallbackSymbol);
        return ring;
    }

    private static FrameworkElement CreateCircularImage(string url, double diameter, SymbolRegular fallbackSymbol)
    {
        double radius = diameter * 0.5;
        Grid host = new()
        {
            Width = diameter,
            Height = diameter,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Clip = new EllipseGeometry(new Point(radius, radius), radius, radius),
            Background = CardBgBrush,
        };
        host.Children.Add(new SymbolIcon
        {
            Symbol = fallbackSymbol,
            FontSize = Math.Max(22, diameter * 0.42),
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrEmpty(url))
        {
            Image img = new()
            {
                Width = diameter,
                Height = diameter,
                Stretch = Stretch.UniformToFill,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            DynamicRenderSystem.SetLazyImageSource(img, url);
            host.Children.Add(img);
        }
        return host;
    }

    private static StackPanel CreateInlineStat(SymbolRegular icon, string text)
    {
        StackPanel row = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(10, 0, 10, 0),
        };
        row.Children.Add(new SymbolIcon
        {
            Symbol = icon,
            FontSize = 15,
            Foreground = CyanBrush,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    private static Border CreateTagPill(string text, bool bright)
    {
        return new Border
        {
            Padding = new Thickness(9, 3, 9, 3),
            CornerRadius = new CornerRadius(2),
            Background = bright ? CyanBrush : CardHighlightBgBrush,
            BorderBrush = bright ? CyanBrush : BorderBrightBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = bright ? DarkInkBrush : CyanSoftBrush,
            },
        };
    }

    private static Border CreateSubtleChip(string text)
    {
        return new Border
        {
            Margin = new Thickness(4),
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = new CornerRadius(2),
            Background = CardHighlightBgBrush,
            BorderBrush = BorderSubtleBrush,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CyanSoftBrush,
            },
        };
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
        double progress = Math.Clamp(elapsed / 720.0, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - progress, 3.0);

        foreach ((TextBlock target, long goal, string suffix) in _countTargets)
        {
            long current = progress >= 1.0 ? goal : (long)Math.Round(goal * eased);
            target.Text = current.ToString("N0", CultureInfo.CurrentCulture) + suffix;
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

    private void ApplyStaggerSlideIn(UIElement element, double offsetX, double offsetY, TimeSpan beginTime, TimeSpan duration)
    {
        if (_reducedMotion)
        {
            element.Opacity = 1;
            return;
        }

        TranslateTransform translate = new(offsetX, offsetY);
        if (element.RenderTransform is Transform existing && existing != Transform.Identity)
        {
            TransformGroup group = new();
            group.Children.Add(existing);
            group.Children.Add(translate);
            element.RenderTransform = group;
        }
        else
        {
            element.RenderTransform = translate;
        }

        element.Opacity = 0;
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };

        Storyboard sb = new() { BeginTime = beginTime };
        DoubleAnimation fade = new(0, 1, duration) { EasingFunction = ease };
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
        sb.Children.Add(fade);

        if (Math.Abs(offsetX) > 0.1)
        {
            DoubleAnimation slideX = new(offsetX, 0, duration) { EasingFunction = ease };
            Storyboard.SetTarget(slideX, translate);
            Storyboard.SetTargetProperty(slideX, new PropertyPath(TranslateTransform.XProperty));
            sb.Children.Add(slideX);
        }
        if (Math.Abs(offsetY) > 0.1)
        {
            DoubleAnimation slideY = new(offsetY, 0, duration) { EasingFunction = ease };
            Storyboard.SetTarget(slideY, translate);
            Storyboard.SetTargetProperty(slideY, new PropertyPath(TranslateTransform.YProperty));
            sb.Children.Add(slideY);
        }

        sb.Begin();
        _slideStoryboards.Add(sb);
    }

    private static void ClearStoryboards(List<Storyboard> list)
    {
        foreach (Storyboard sb in list)
            sb.Stop();
        list.Clear();
    }

    private static void AnimateOpacity(UIElement target, double from, double to, TimeSpan duration)
    {
        DoubleAnimation anim = new(from, to, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        target.BeginAnimation(OpacityProperty, anim);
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

        _nextDelayTimer.Stop();
        _nextDelayed = false;

        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            Topmost = false;

        DoubleAnimation fade = new(RootViewport.Opacity, 0.0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        void OnFadeCompleted(object? sender, EventArgs e)
        {
            fade.Completed -= OnFadeCompleted;
            if (!_disposed)
                Close();
        }
        fade.Completed += OnFadeCompleted;
        RootViewport.BeginAnimation(OpacityProperty, fade);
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

    private void SlideDot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int target } && target != _currentSlideIndex)
            ShowSlide(target, target > _currentSlideIndex ? 1 : -1);
    }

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
        QuickLookupBox.Focus();
        QuickLookupBox.SelectAll();
    }

    private void QuickLookup_Click(object sender, RoutedEventArgs e)
    {
        string text = QuickLookupBox.Text.Trim();
        if (text.Length > 0)
            _ = LoadWrappedAsync(text);
    }

    private void QuickLookupBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string text = QuickLookupBox.Text.Trim();
            if (text.Length > 0)
                _ = LoadWrappedAsync(text);
            e.Handled = true;
        }
    }

    private void FallbackLookup_Click(object sender, RoutedEventArgs e)
    {
        string text = FallbackLookupBox.Text.Trim();
        if (text.Length > 0)
            _ = LoadWrappedAsync(text);
    }

    private void LookupBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string text = FallbackLookupBox.Text.Trim();
            if (text.Length > 0)
                _ = LoadWrappedAsync(text);
            e.Handled = true;
        }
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
