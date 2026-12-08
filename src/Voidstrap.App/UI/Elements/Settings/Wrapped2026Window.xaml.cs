using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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

    private static readonly Color CyanColor = Color.FromRgb(0x32, 0xE2, 0xFF);
    private static readonly Color CyanSoftColor = Color.FromRgb(0x9B, 0xE9, 0xFA);
    private static readonly Color CyanMutedColor = Color.FromRgb(0x6A, 0xC6, 0xD8);
    private static readonly Color TextPrimaryColor = Color.FromRgb(0xE8, 0xFC, 0xFF);
    private static readonly Color DarkInkColor = Color.FromRgb(0x03, 0x10, 0x15);
    private static readonly Color CardBgColor = Color.FromArgb(0xE6, 0x06, 0x15, 0x1C);
    private static readonly Color CardHighlightBgColor = Color.FromArgb(0xF0, 0x09, 0x20, 0x2A);
    private static readonly Color BorderSubtleColor = Color.FromArgb(0x59, 0x32, 0xE2, 0xFF);
    private static readonly Color BorderBrightColor = Color.FromArgb(0xB8, 0x32, 0xE2, 0xFF);

    private static readonly SolidColorBrush CyanBrush = CreateFrozenBrush(CyanColor);
    private static readonly SolidColorBrush CyanSoftBrush = CreateFrozenBrush(CyanSoftColor);
    private static readonly SolidColorBrush CyanMutedBrush = CreateFrozenBrush(CyanMutedColor);
    private static readonly SolidColorBrush TextPrimaryBrush = CreateFrozenBrush(TextPrimaryColor);
    private static readonly SolidColorBrush DarkInkBrush = CreateFrozenBrush(DarkInkColor);
    private static readonly SolidColorBrush CardBgBrush = CreateFrozenBrush(CardBgColor);
    private static readonly SolidColorBrush CardHighlightBgBrush = CreateFrozenBrush(CardHighlightBgColor);
    private static readonly SolidColorBrush BorderSubtleBrush = CreateFrozenBrush(BorderSubtleColor);
    private static readonly SolidColorBrush BorderBrightBrush = CreateFrozenBrush(BorderBrightColor);
    private static readonly SolidColorBrush DotActiveBrush = CreateFrozenBrush(Color.FromArgb(0xE0, 0x32, 0xE2, 0xFF));
    private static readonly SolidColorBrush DotIdleBrush = CreateFrozenBrush(Color.FromArgb(0x4D, 0x32, 0xE2, 0xFF));
    private static readonly SolidColorBrush RingNodeDimBrush = CreateFrozenBrush(Color.FromArgb(0x55, 0x32, 0xE2, 0xFF));
    private static readonly SolidColorBrush RingNodeBrightBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0x32, 0xE2, 0xFF));

    private sealed record SlideEntry(string Key, SymbolRegular Icon, Func<FrameworkElement> Builder, double RingOpacity);

    private readonly Window? _ownerWindow;
    private readonly List<SlideEntry> _slides = new();
    private readonly List<Storyboard> _ambientStoryboards = new();
    private readonly List<Storyboard> _slideStoryboards = new();
    private readonly List<(TextBlock Target, long Goal, string Suffix)> _countTargets = new();
    private readonly DispatcherTimer _countTimer;
    private System.Drawing.Rectangle _pixelBounds;
    private IntPtr _hwnd;
    private CancellationTokenSource? _loadCts;
    private RobloxWrappedData? _data;
    private Button? _summaryReplayButton;
    private Button? _summaryDoneButton;
    private int _currentSlideIndex;
    private long _countStartTicks;
    private bool _closingAnimated;
    private bool _disposed;

    public Wrapped2026Window(Window? ownerWindow)
    {
        _ownerWindow = ownerWindow;
        if (!Voidstrap.Utility.Platform.IsWindows)
            RoundedWindowChrome.Prepare(this);
        InitializeComponent();

        _countTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _countTimer.Tick += OnCountTimerTick;

        string yearText = App.WrappedYear.ToString(CultureInfo.InvariantCulture);
        Title = string.Format(Strings.Ui_Wrapped_Title, App.WrappedYear);
        LoadingYearText.Text = yearText;
        FallbackBadgeText.Text = $"VOIDSTRAP WRAPPED {yearText}";
        TopBarYearText.Text = yearText;
        LoadingStatusText.Text = string.Format(Strings.Ui_Wrapped_Loading, App.WrappedYear);

        ApplyInitialMonitorBounds(ownerWindow);
        BuildHalftoneBackground();
        BuildDotRing();

        if (Voidstrap.Utility.Platform.IsWindows && ownerWindow != null)
            Owner = ownerWindow;
        else if (!Voidstrap.Utility.Platform.IsWindows)
            LinuxDialogOwnership.Adopt(this);

#if CROSSPLAT
        FallbackSignInButton.Visibility = Visibility.Collapsed;
#endif

        SourceInitialized += OnWindowSourceInitialized;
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

    private void ApplyInitialMonitorBounds(Window? owner)
    {
        IntPtr ownerHwnd = IntPtr.Zero;
        if (Voidstrap.Utility.Platform.IsWindows && owner != null)
            ownerHwnd = new WindowInteropHelper(owner).Handle;

        System.Windows.Forms.Screen? screen = ownerHwnd != IntPtr.Zero
            ? System.Windows.Forms.Screen.FromHandle(ownerHwnd)
            : System.Windows.Forms.Screen.PrimaryScreen;
        _pixelBounds = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1280, 800);

        DpiScale dpi = owner != null ? PortableOverlay.Scale(owner) : new DpiScale(1, 1);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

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
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !LinuxWindowMode.IsFullscreen(this))
            LinuxWindowMode.ToggleFullscreen(this);

        StartAmbientRingAnimations();
        AnimateOpacity(RootViewport, 0.0, 1.0, TimeSpan.FromMilliseconds(240));
        _ = LoadWrappedAsync(null);
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (Voidstrap.Utility.Platform.IsWindows && !_closingAnimated && !_disposed)
        {
            Topmost = true;
            PositionOverTaskbar();
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (Voidstrap.Utility.Platform.IsWindows)
            Topmost = false;
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (QuickLookupBar.Visibility == Visibility.Visible)
            {
                QuickLookupBar.Visibility = Visibility.Collapsed;
                e.Handled = true;
                return;
            }
            BeginClose();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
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

        SourceInitialized -= OnWindowSourceInitialized;
        Loaded -= OnWindowLoaded;
        Activated -= OnWindowActivated;
        Deactivated -= OnWindowDeactivated;
        PreviewKeyDown -= OnWindowPreviewKeyDown;
        Closed -= OnWindowClosed;

        StopCountTimer();
        _countTimer.Tick -= OnCountTimerTick;
        ClearStoryboards(_slideStoryboards);
        ClearStoryboards(_ambientStoryboards);
        ClearSlideDots();
        ClearSummaryButtons();

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }

        SlideHost.Content = null;
        DotRingCanvas.Children.Clear();
    }

    private void BuildHalftoneBackground()
    {
        DrawingGroup group = new();
        GeometryDrawing dot = new(
            CreateFrozenBrush(Color.FromArgb(0x45, 0x26, 0xDA, 0xF5)),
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
        DotRingCanvas.Children.Clear();
        const int count = 72;
        const double center = 330;
        const double radius = 290;
        for (int i = 0; i < count; i++)
        {
            double angle = (Math.PI * 2.0 * i) / count;
            bool major = i % 3 == 0;
            double size = major ? 5.0 : 3.2;
            Rectangle rect = new()
            {
                Width = size,
                Height = size,
                Fill = major ? RingNodeBrightBrush : RingNodeDimBrush,
            };
            double x = center + Math.Cos(angle) * radius - size * 0.5;
            double y = center + Math.Sin(angle) * radius - size * 0.5;
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            DotRingCanvas.Children.Add(rect);
        }
    }

    private void StartAmbientRingAnimations()
    {
        ClearStoryboards(_ambientStoryboards);

        Storyboard spin = new() { RepeatBehavior = RepeatBehavior.Forever };
        DoubleAnimation rotateAnim = new(0, 360, TimeSpan.FromSeconds(56));
        Storyboard.SetTarget(rotateAnim, DotRingRotate);
        Storyboard.SetTargetProperty(rotateAnim, new PropertyPath(RotateTransform.AngleProperty));
        spin.Children.Add(rotateAnim);
        spin.Begin();
        _ambientStoryboards.Add(spin);

        Storyboard pulse = new() { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        SineEase ease = new() { EasingMode = EasingMode.EaseInOut };
        DoubleAnimation scaleX = new(0.985, 1.022, TimeSpan.FromSeconds(3.8)) { EasingFunction = ease };
        DoubleAnimation scaleY = new(0.985, 1.022, TimeSpan.FromSeconds(3.8)) { EasingFunction = ease };
        Storyboard.SetTarget(scaleX, DotRingScale);
        Storyboard.SetTargetProperty(scaleX, new PropertyPath(ScaleTransform.ScaleXProperty));
        Storyboard.SetTarget(scaleY, DotRingScale);
        Storyboard.SetTargetProperty(scaleY, new PropertyPath(ScaleTransform.ScaleYProperty));
        pulse.Children.Add(scaleX);
        pulse.Children.Add(scaleY);
        pulse.Begin();
        _ambientStoryboards.Add(pulse);
    }

    private async Task LoadWrappedAsync(string? explicitUserInput)
    {
        const string LOG_IDENT = "Wrapped2026Window::LoadWrappedAsync";

        if (_loadCts != null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
        }
        _loadCts = new CancellationTokenSource();
        CancellationToken token = _loadCts.Token;

        SetViewState(loading: true, fallback: false);
        LoadingStatusText.Text = string.Format(Strings.Ui_Wrapped_Loading, App.WrappedYear);

        try
        {
            RobloxWrappedData result = await Task.Run(
                () => RobloxWrappedService.LoadAsync(explicitUserInput, token),
                token
            ).ConfigureAwait(true);

            if (token.IsCancellationRequested || _disposed)
                return;

            _data = result;

            if (result.Status != WrappedLoadStatus.Ready)
            {
                ActiveUserPill.Visibility = Visibility.Collapsed;
                FallbackTitle.Text = result.Status == WrappedLoadStatus.NeedsAccount
                    ? "Connect a Roblox account"
                    : "Profile unavailable";
                FallbackMessage.Text = result.StatusMessage;
                SetViewState(loading: false, fallback: true);
                return;
            }

            ActiveUserPill.Content = "@" + result.Username;
            ActiveUserPill.Visibility = Visibility.Visible;
            QuickLookupBar.Visibility = Visibility.Collapsed;

            BuildSlideDeck(result);
            SetViewState(loading: false, fallback: false);
            ShowSlide(0, 0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger?.WriteException(LOG_IDENT, ex);
            if (!_disposed)
            {
                FallbackTitle.Text = "Could not load Wrapped";
                FallbackMessage.Text = Strings.Ui_Wrapped_LoadFailedMessage;
                SetViewState(loading: false, fallback: true);
            }
        }
    }

    private void SetViewState(bool loading, bool fallback)
    {
        LoadingView.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        FallbackView.Visibility = fallback ? Visibility.Visible : Visibility.Collapsed;
        SlideViewport.Visibility = !loading && !fallback ? Visibility.Visible : Visibility.Collapsed;
        if (loading || fallback)
        {
            PrevButton.Visibility = Visibility.Hidden;
            NextButton.Visibility = Visibility.Hidden;
            SlideDotsPanel.Children.Clear();
            AnimateOpacity(RingBackdropLayer, RingBackdropLayer.Opacity, 0.36, TimeSpan.FromMilliseconds(280));
        }
    }

    private void BuildSlideDeck(RobloxWrappedData data)
    {
        _slides.Clear();
        _slides.Add(new SlideEntry("welcome", SymbolRegular.Sparkle24, () => BuildWelcomeSlide(data), 0.56));
        _slides.Add(new SlideEntry("hero", SymbolRegular.Trophy24, () => BuildHeroStatSlide(data), 0.72));

        if (data.TopExperiences.Count > 0)
            _slides.Add(new SlideEntry("experiences", SymbolRegular.Games24, () => BuildExperiencesSlide(data), 0.24));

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
                FocusVisualStyle = null,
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
        if (_slides.Count == 0)
            return;
        index = Math.Clamp(index, 0, _slides.Count - 1);
        _currentSlideIndex = index;

        StopCountTimer();
        ClearStoryboards(_slideStoryboards);
        ClearSummaryButtons();
        _countTargets.Clear();

        SlideEntry entry = _slides[index];
        UpdateNavigationChrome();
        AnimateOpacity(RingBackdropLayer, RingBackdropLayer.Opacity, entry.RingOpacity, TimeSpan.FromMilliseconds(360));

        FrameworkElement content = entry.Builder();
        SlideHost.Content = content;

        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        TimeSpan duration = TimeSpan.FromMilliseconds(320);

        SlideHost.BeginAnimation(OpacityProperty, null);
        SlideHost.Opacity = 0;
        DoubleAnimation fade = new(0, 1, duration) { EasingFunction = ease };
        SlideHost.BeginAnimation(OpacityProperty, fade);

        double startX = direction * 28.0;
        double startY = direction == 0 ? 18.0 : 8.0;
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
        SlideTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        SlideTranslate.X = startX;
        SlideTranslate.Y = startY;
        SlideTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(startX, 0, duration) { EasingFunction = ease });
        SlideTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(startY, 0, duration) { EasingFunction = ease });

        SlideScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        SlideScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        SlideScale.ScaleX = 0.975;
        SlideScale.ScaleY = 0.975;
        SlideScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.975, 1.0, duration) { EasingFunction = ease });
        SlideScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.975, 1.0, duration) { EasingFunction = ease });

        if (_countTargets.Count > 0)
        {
            _countStartTicks = Environment.TickCount64;
            _countTimer.Start();
        }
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

        Border tag = CreateTagPill($"VOIDSTRAP WRAPPED {App.WrappedYear}", bright: true);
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
            chips.Children.Add(CreateSubtleChip($"Joined {data.AccountCreated.Value.ToLocalTime():yyyy}"));
        if (data.FriendsCount > 0)
            chips.Children.Add(CreateSubtleChip($"{data.FriendsCount:N0} Friends"));
        if (data.FollowersCount > 0)
            chips.Children.Add(CreateSubtleChip($"{data.FollowersCount:N0} Followers"));
        if (data.Premium)
            chips.Children.Add(CreateSubtleChip("Roblox Premium"));
        if (chips.Children.Count > 0)
            root.Children.Add(chips);

        root.Children.Add(new TextBlock
        {
            Text = "Your year on Roblox, powered by Roblox APIs",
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
            Text = "FAVORITE",
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        left.Children.Add(eyebrow);

        left.Children.Add(new TextBlock
        {
            Text = "EXPERIENCES",
            FontSize = 44,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            Margin = new Thickness(0, 0, 0, 10),
        });
        left.Children.Add(new TextBlock
        {
            Text = $"The Roblox worlds that felt like home in {App.WrappedYear}.",
            FontSize = 17,
            LineHeight = 25,
            Foreground = CyanSoftBrush,
            TextWrapping = TextWrapping.Wrap,
        });

        if (data.TopGenre.Length > 0)
        {
            Border genreChip = CreateSubtleChip("Top genre: " + data.TopGenre);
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
            Background = CreateFrozenBrush(Color.FromArgb(0xFF, 0x09, 0x24, 0x2F)),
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
            Text = $"RAREST {App.WrappedYear} TROPHY",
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

        string rarityText = badge.WinRatePercent > 0
            ? $"{badge.WinRatePercent:0.##}% WIN RATE"
            : $"{badge.AwardedCount:N0} AWARDED";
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
            ? $"Unlocked in {badge.GameName} on {badge.AwardedUtc.ToLocalTime():MMM d, yyyy}"
            : $"Unlocked on {badge.AwardedUtc.ToLocalTime():MMM d, yyyy}";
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
            Text = "And we can't forget your friends: the ones you joined, and the ones who joined you.",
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
            Text = "YOUR ROBLOX",
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        center.Children.Add(eyebrow);

        center.Children.Add(new TextBlock
        {
            Text = "SQUAD",
            FontSize = 46,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        center.Children.Add(new TextBlock
        {
            Text = "Cherish them. Party up with them. Join them without a heads up.",
            FontSize = 16,
            LineHeight = 23,
            Foreground = CyanSoftBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        Canvas.SetLeft(center, 250);
        Canvas.SetTop(center, 185);
        stage.Children.Add(center);

        (double Left, double Top, double FloatRange, double Seconds)[] positions =
        [
            (325, 16, 6.0, 3.2),
            (635, 175, -6.5, 3.7),
            (295, 365, 5.5, 4.1),
        ];

        for (int i = 0; i < data.Squad.Count && i < 3; i++)
        {
            WrappedFriend friend = data.Squad[i];
            FrameworkElement orb = BuildLabeledFriendOrb(friend, 112);
            (double left, double top, double floatRange, double seconds) = positions[i];
            Canvas.SetLeft(orb, left);
            Canvas.SetTop(orb, top);
            stage.Children.Add(orb);

            TranslateTransform bob = new();
            orb.RenderTransform = bob;
            Storyboard sb = new() { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
            SineEase ease = new() { EasingMode = EasingMode.EaseInOut };
            DoubleAnimation anim = new(-floatRange, floatRange, TimeSpan.FromSeconds(seconds)) { EasingFunction = ease };
            Storyboard.SetTarget(anim, bob);
            Storyboard.SetTargetProperty(anim, new PropertyPath(TranslateTransform.YProperty));
            sb.Children.Add(anim);
            sb.Begin();
            _slideStoryboards.Add(sb);

            ApplyStaggerSlideIn(orb, 0, 16, TimeSpan.FromMilliseconds(100 * i), TimeSpan.FromMilliseconds(360));
        }

        return stage;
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
            Opacity = 0.72,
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
            Text = "YOUR ROBLOX",
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            Foreground = CyanSoftBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        center.Children.Add(eyebrow);

        center.Children.Add(new TextBlock
        {
            Text = "SIDEKICK",
            FontSize = 44,
            FontWeight = FontWeights.ExtraBold,
            Foreground = CyanBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        });
        center.Children.Add(new TextBlock
        {
            Text = "Just two pals experiencing peak co-op.",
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
            Margin = new Thickness(0, 18, 0, 14),
        };
        string presenceLabel = sidekick.PresenceKind switch
        {
            FriendPresenceKind.InGame => "In Game",
            FriendPresenceKind.InStudio => "In Studio",
            FriendPresenceKind.Online => "Online Now",
            _ => "Roblox Friend",
        };
        statsRow.Children.Add(CreateInlineStat(SymbolRegular.Person24, presenceLabel));
        if (sidekick.HasRecentChat)
            statsRow.Children.Add(CreateInlineStat(SymbolRegular.Chat24, $"{Math.Max(1, sidekick.ChatConversations)} Chats"));
        else if (sidekick.Nickname.Length > 0)
            statsRow.Children.Add(CreateInlineStat(SymbolRegular.Star24, sidekick.Nickname));
        center.Children.Add(statsRow);

        Border messageBar = new()
        {
            Width = 310,
            Height = 46,
            Background = CreateFrozenBrush(Color.FromArgb(0xEC, 0x03, 0x0B, 0x0F)),
            BorderBrush = BorderBrightBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(14, 0, 12, 0),
        };
        Grid barGrid = new();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barGrid.Children.Add(new TextBlock
        {
            Text = "Message @" + sidekick.Username,
            FontSize = 13.5,
            Foreground = CyanMutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        SymbolIcon sendGlyph = new()
        {
            Symbol = SymbolRegular.ArrowRight24,
            FontSize = 15,
            Foreground = CyanBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(sendGlyph, 1);
        barGrid.Children.Add(sendGlyph);
        messageBar.Child = barGrid;
        center.Children.Add(messageBar);

        Canvas.SetLeft(center, 245);
        Canvas.SetTop(center, 138);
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

        Border tag = CreateTagPill("AVATAR STYLE", bright: true);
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

        string rigLabel = string.IsNullOrEmpty(data.AvatarRigType) ? "Roblox Avatar" : data.AvatarRigType + " Rig";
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
            pills.Children.Add(CreateSubtleChip($"{data.EquippedAssetsCount} Equipped Items"));
        if (data.SavedOutfitsCount > 0)
            pills.Children.Add(CreateSubtleChip($"{data.SavedOutfitsCount} Saved Outfits"));
        if (data.Purchases2026Count > 0)
            pills.Children.Add(CreateSubtleChip($"{data.Purchases2026Count}{(data.Purchases2026Capped ? "+" : "")} Collected in {App.WrappedYear}"));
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

        Border tag = CreateTagPill("COMMUNITIES", bright: true);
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
            Text = data.GroupCount == 1 ? "Roblox Group Joined" : "Roblox Groups Joined",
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
                Background = CreateFrozenBrush(Color.FromArgb(0xFF, 0x09, 0x24, 0x2F)),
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
                Text = group.IsPrimary ? "PRIMARY GROUP" : "TOP GROUP",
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
                ? $"{group.RoleName} · {group.MemberCount:N0} members"
                : $"{group.MemberCount:N0} members";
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
        string subLine = "@" + data.Username + (data.AccountCreated.HasValue ? $" · Since {data.AccountCreated.Value.ToLocalTime():yyyy}" : string.Empty);
        nameStack.Children.Add(new TextBlock
        {
            Text = subLine,
            FontSize = 13.5,
            Foreground = CyanSoftBrush,
        });
        Grid.SetColumn(nameStack, 1);
        header.Children.Add(nameStack);

        Border yearPill = CreateTagPill($"WRAPPED {App.WrappedYear}", bright: true);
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
                "TOP EXPERIENCE",
                top.Name,
                top.PrimaryMetric.Length > 0 ? top.PrimaryMetric : top.CreatorName,
                new Thickness(8, 0, 0, 12)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                "AVATAR RIG",
                string.IsNullOrEmpty(data.AvatarRigType) ? "Roblox" : data.AvatarRigType,
                data.SavedOutfitsCount > 0 ? $"{data.SavedOutfitsCount} Saved Outfits" : "Ready to play",
                new Thickness(8, 0, 0, 12)
            ));
        }

        if (data.Sidekick != null)
        {
            bento.Children.Add(BuildSummaryTile(
                "ROBLOX SIDEKICK",
                data.Sidekick.Label,
                "@" + data.Sidekick.Username,
                new Thickness(0, 0, 8, 0)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                "FRIENDS & FOLLOWERS",
                data.FriendsCount.ToString("N0", CultureInfo.CurrentCulture),
                $"{data.FollowersCount:N0} followers",
                new Thickness(0, 0, 8, 0)
            ));
        }

        if (data.RarestBadge2026 != null)
        {
            string rarity = data.RarestBadge2026.WinRatePercent > 0
                ? $"{data.RarestBadge2026.WinRatePercent:0.##}% win rate"
                : data.RarestBadge2026.GameName;
            bento.Children.Add(BuildSummaryTile(
                $"RAREST {App.WrappedYear} BADGE",
                data.RarestBadge2026.Name,
                rarity,
                new Thickness(8, 0, 0, 0)
            ));
        }
        else
        {
            bento.Children.Add(BuildSummaryTile(
                "COMMUNITIES",
                data.GroupCount.ToString("N0", CultureInfo.CurrentCulture) + " Groups",
                data.FeaturedGroup != null ? data.FeaturedGroup.Name : "Roblox Communities",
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
        else
        {
            host.Children.Add(new SymbolIcon
            {
                Symbol = fallbackSymbol,
                FontSize = Math.Max(22, diameter * 0.42),
                Foreground = CyanBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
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
    }

    private void ApplyStaggerSlideIn(UIElement element, double offsetX, double offsetY, TimeSpan beginTime, TimeSpan duration)
    {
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

        if (Voidstrap.Utility.Platform.IsWindows)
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
        _ = LoadWrappedAsync(lookup);
    }

    private void ToggleLookupBar_Click(object sender, RoutedEventArgs e)
    {
        if (QuickLookupBar.Visibility == Visibility.Visible)
        {
            QuickLookupBar.Visibility = Visibility.Collapsed;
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
#else
        await Task.CompletedTask;
#endif
    }
}
