using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;
using Voidstrap.Models.Persistable;
using Voidstrap.Platform.Linux;

namespace Voidstrap.UI.Elements.Overlay;

public sealed partial class SessionPanelWindow : Window
{
    private readonly Window _view;
    private readonly string _key;
    private readonly bool _isSearch;
    private readonly IDisposable _tracker;
    private readonly Thumb _drag;
    private readonly Thumb _resize;
    private readonly Thumb _resizeRight;
    private readonly Thumb _resizeBottom;
    private readonly Thumb _resizeLeft;
    private readonly Thumb _resizeBottomLeft;
    private readonly CaptionButton _pin;
    private readonly CaptionButton _close;
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x20;
    private const nint WsExToolWindow = 0x80;
    private const nint WsExLayered = 0x80000;
    private const nint WsExNoActivate = 0x08000000;
    private static readonly IntPtr HwndTopmost = new(-1);
    private IntPtr _handle;
    private LinuxWindowInterop.PanelDrag? _titleDrag;
    private DispatcherTimer? _entrance;
    private long _entranceStart;
    private nint _entranceHandle;
    private bool _placed;
    private int _lastLeft;
    private int _lastTop;
    private int _lastWidth;
    private int _lastHeight;
    private double _x = 0.15;
    private double _y = 0.12;
    private bool _interactive;
    private bool _requested;
    private bool _closed;
    private bool _viewLoaded;
    private bool _viewVisible;
    private bool _userClosed;
    private readonly ContentControl _host;
    private bool _laidOut;
    private bool _drawn;
    private bool _drawingAhead;
    private bool _preloaded;
    private bool _creatingHandle;
    private bool _revealPending;
    private int _revealTicket;
    private bool _screenDragHidden;
    private const string PinGlyph = "\uE718";

    // The solid pin, clearly different from the outline one even when the accent colour is close to white
    private const string PinnedGlyph = "\uE842";

    public event EventHandler? DismissRequested;
    internal event Action? HiddenByUser;

    public bool IsPinned { get; private set; }
    public bool IsClosed => _closed;
    public bool KeepsRunning => _key == "web" && App.Settings.Prop.OverlayBrowserKeepRunning;

    public bool StaysLoaded => _view is not IDockPanelView view || view.StaysLoaded;

    public bool NeedsLayout => !_laidOut && !_closed && !IsVisible;

    public bool NeedsDrawing => _laidOut && !_drawn && !_closed && !IsVisible && Voidstrap.Utility.Platform.IsWindows;

    public bool NeedsPreload => _laidOut && !_preloaded && !_viewVisible && !_closed && !IsVisible;

    // Asked to be on screen whenever the dock is open, as opposed to only built ahead of time
    public bool IsRequested => _requested && !_closed;

    public SessionPanelWindow(string key, string title, Window view)
    {
        Voidstrap.UI.WindowReveal.Skip(this);
        _key = key;
        _isSearch = key == SessionDock.SearchKey;
        _view = view;
        Title = title;
        PortableOverlay.Prepare(this);
        WindowStyle = WindowStyle.None;
        // A transparent WPF window is rendered in software and re-uploaded on every frame, which makes
        // scrolling the server and game lists stutter over the game. On Windows the panel is an opaque
        // window made click-through with a layered style instead, which DWM composites on the GPU.
        AllowsTransparency = !Voidstrap.Utility.Platform.IsWindows && !Voidstrap.Utility.Platform.UsesLinuxHost;
        if (AllowsTransparency)
            Background = Brushes.Transparent;
        else
            SetResourceReference(BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Foreground = SystemColors.ControlTextBrush;
        SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = double.IsFinite(view.Width) ? Math.Clamp(view.Width, 380, 1100) : 540;
        Height = double.IsFinite(view.Height) ? Math.Clamp(view.Height, 240, 760) : 460;
        MinWidth = double.IsFinite(view.MinWidth) && view.MinWidth > 0 ? Math.Max(320, view.MinWidth) : 320;
        MinHeight = double.IsFinite(view.MinHeight) && view.MinHeight > 0 ? Math.Max(180, view.MinHeight) : 180;
        MaxWidth = double.IsFinite(view.MaxWidth) && view.MaxWidth > 0 ? Math.Min(view.MaxWidth, 1920) : 1920;
        MaxHeight = double.IsFinite(view.MaxHeight) && view.MaxHeight > 0 ? Math.Min(view.MaxHeight, 1440) : 1440;
        DataContext = view.DataContext;
        Resources.MergedDictionaries.Add(view.Resources);
        // The view is never shown, so it must not own or be owned by another window
        view.Owner = null;
        DetachTitleBar(view);
        object body = view.Content;
        view.Content = null;
        if (body is Panel contentPanel)
            contentPanel.SetResourceReference(Panel.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");

        Grid root = new();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(_isSearch ? 0 : CaptionHeight) });
        root.RowDefinitions.Add(new RowDefinition());
        // A view with a TitleScrollHost scrolls up underneath a frosted title bar instead of stopping at it
        ScrollViewer? underTitle = view.FindName("TitleScrollHost") as ScrollViewer;
        Grid header = new() { ClipToBounds = true };
        _drag = new Thumb { Cursor = Cursors.Arrow, Background = Brushes.Transparent };
        FrameworkElementFactory dragVisual = new(typeof(Border));
        dragVisual.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        _drag.Template = new ControlTemplate(typeof(Thumb)) { VisualTree = dragVisual };
        _drag.DragStarted += OnGestureStarted;
        _drag.DragDelta += OnDrag;
        _drag.DragCompleted += OnGeometryFinished;
        header.Children.Add(_drag);
        // Laid out like the Voidstrap title bar: small title on the left, caption buttons flush in the corner
        StackPanel caption = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 100, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        if (TitleGlyph(key) is { } glyph)
        {
            TextBlock icon = new()
            {
                Text = glyph,
                FontFamily = TitleIconFont,
                FontSize = 13,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            caption.Children.Add(icon);
        }
        TextBlock captionText = new()
        {
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        captionText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this });
        captionText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        caption.Children.Add(captionText);
        header.Children.Add(caption);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _pin = new CaptionButton(PinGlyph, 13, false, Strings.Library_Pin);
        _pin.Visibility = key == SessionDock.HubKey ? Visibility.Collapsed : Visibility.Visible;
        _close = new CaptionButton("\uE8BB", 10, true, Strings.Common_Close);
        _pin.Click += OnPin;
        _close.Click += OnClosePanel;
        actions.Children.Add(_pin);
        actions.Children.Add(_close);
        header.Children.Add(actions);
        ContentControl host = _host = new() { Margin = new Thickness(1, 0, 1, 1) };
        if (underTitle != null)
        {
            // The view starts under the title bar, its scrolled content is pushed down by the bar's height
            Grid.SetRowSpan(host, 2);
            if (underTitle.Content is FrameworkElement scrolled)
                scrolled.Margin = new Thickness(
                    scrolled.Margin.Left,
                    scrolled.Margin.Top + CaptionHeight,
                    scrolled.Margin.Right,
                    scrolled.Margin.Bottom
                );
            header.Children.Insert(
                0,
                Voidstrap.Utility.Platform.UsesPortableUi ? CreateTintedBackdrop() : CreateFrostedBackdrop(host, header)
            );
        }
        else
        {
            Grid.SetRow(host, 1);
        }
        root.Children.Add(host);
        // Added after the content so it draws on top of anything scrolled underneath it
        root.Children.Add(header);
        FrameworkElementFactory gripVisual = new(typeof(Border));
        gripVisual.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        ControlTemplate resizeTemplate = new(typeof(Thumb)) { VisualTree = gripVisual };

        _resize = new Thumb
        {
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNWSE,
            Template = resizeTemplate,
        };
        _resize.DragStarted += OnGestureStarted;
        _resize.DragDelta += OnResize;
        _resize.DragCompleted += OnGeometryFinished;
        Grid.SetRow(_resize, 1);
        Panel.SetZIndex(_resize, 101);

        _resizeRight = new Thumb
        {
            Width = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = Cursors.SizeWE,
            Template = resizeTemplate,
        };
        _resizeRight.DragStarted += OnGestureStarted;
        _resizeRight.DragDelta += OnResizeRight;
        _resizeRight.DragCompleted += OnGeometryFinished;
        Grid.SetRowSpan(_resizeRight, 2);
        Panel.SetZIndex(_resizeRight, 99);

        _resizeBottom = new Thumb
        {
            Height = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNS,
            Template = resizeTemplate,
        };
        _resizeBottom.DragStarted += OnGestureStarted;
        _resizeBottom.DragDelta += OnResizeBottom;
        _resizeBottom.DragCompleted += OnGeometryFinished;
        Grid.SetRow(_resizeBottom, 1);
        Panel.SetZIndex(_resizeBottom, 99);

        _resizeLeft = new Thumb
        {
            Width = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = Cursors.SizeWE,
            Template = resizeTemplate,
        };
        _resizeLeft.DragStarted += OnGestureStarted;
        _resizeLeft.DragDelta += OnResizeLeft;
        _resizeLeft.DragCompleted += OnGeometryFinished;
        Grid.SetRowSpan(_resizeLeft, 2);
        Panel.SetZIndex(_resizeLeft, 99);

        _resizeBottomLeft = new Thumb
        {
            Width = 20,
            Height = 20,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Cursor = Cursors.SizeNESW,
            Template = resizeTemplate,
        };
        _resizeBottomLeft.DragStarted += OnGestureStarted;
        _resizeBottomLeft.DragDelta += OnResizeBottomLeft;
        _resizeBottomLeft.DragCompleted += OnGeometryFinished;
        Grid.SetRow(_resizeBottomLeft, 1);
        Panel.SetZIndex(_resizeBottomLeft, 101);

        root.Children.Add(_resizeRight);
        root.Children.Add(_resizeBottom);
        root.Children.Add(_resizeLeft);
        root.Children.Add(_resizeBottomLeft);
        root.Children.Add(_resize);
        if (_isSearch)
        {
            foreach (UIElement part in new UIElement[] { header, _resize, _resizeRight, _resizeBottom, _resizeLeft, _resizeBottomLeft })
                part.Visibility = Visibility.Collapsed;
        }
        Border frame = new()
        {
            CornerRadius = new CornerRadius(AllowsTransparency ? 8 : 0),
            BorderThickness = new Thickness(1),
            Child = root,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        Content = frame;
        host.Content = body;
        RestoreLayout();
        SourceInitialized += OnSourceReady;
        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        Closed += OnClosed;
        PreviewKeyDown += OnKey;
        PreviewMouseDown += OnPointerDown;
        _view.Closed += OnViewClosed;
        // Close or Cancel buttons inside a hosted view close the panel, IsCancel alone only works for dialogs
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnHostedClick), true);
        RobloxWindowTracker.Changed += OnBounds;
        _tracker = RobloxWindowTracker.Acquire();
    }

    private const double CaptionHeight = 30;

    // The dock's strip along the bottom of the game (its gap from the edge, the pill and a little room above it).
    // Panels stop above it, so they can never be moved or sized over the dock.
    private static double DockReserve => SessionDock.PanelReserve;

    private static OverlayDockSide DockSide =>
        App.Settings.Prop.OverlayLayout is { DockSideways: true } layout ? layout.DockSide : OverlayDockSide.None;

    private static int UsableHeight(RobloxWindowRect bounds, DpiScale dpi) =>
        DockSide != OverlayDockSide.None ? Math.Max(1, bounds.Height) : Math.Max(1, bounds.Height - (int)Math.Round(DockReserve * dpi.DpiScaleY));

    private static int UsableWidth(RobloxWindowRect bounds, DpiScale dpi) =>
        DockSide != OverlayDockSide.None ? Math.Max(1, bounds.Width - (int)Math.Round(DockReserve * dpi.DpiScaleX)) : bounds.Width;

    private static int UsableLeft(RobloxWindowRect bounds, DpiScale dpi) =>
        DockSide == OverlayDockSide.Left
            ? bounds.Left + Math.Min(Math.Max(0, bounds.Width - 1), (int)Math.Round(DockReserve * dpi.DpiScaleX))
            : bounds.Left;

    private static int UsableTopOffset(RobloxWindowRect bounds, DpiScale dpi) =>
        DockSide == OverlayDockSide.None && App.Settings.Prop.OverlayLayout?.DockTopEdge == true
            ? Math.Min(Math.Max(0, bounds.Height - 1), (int)Math.Round(DockReserve * dpi.DpiScaleY))
            : 0;

    private const double FrostBlur = 18;
    private static readonly System.Windows.Media.FontFamily TitleIconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private static string? TitleGlyph(string key) =>
        key switch
        {
            "chat" => "\uE8BD",
            "browser" => "\uE753",
            "games" => "\uE7FC",
            "history" => "\uE81C",
            "music" => "\uE8D6",
            "notifications" => "\uE713",
            "layout" => "\uE759",
            SessionOverlayPresetSaveWindow.ToolKey or SessionOverlayPresetSaveWindow.CrosshairToolKey => "\uE74E",
            "clips" => "\uE714",
            "server" => "\uE946",
            "reviews" => "\uE734",
            "web" => "\uE774",
            "keybindings" => "\uE765",
            _ => null,
        };

    // The frosted title bar: a blurred live copy of whatever is scrolled underneath, under a translucent tint.
    // The copy is drawn a little larger than the bar so the blur does not darken its edges.
    private static UIElement CreateFrostedBackdrop(FrameworkElement source, Grid header)
    {
        VisualBrush copy = new(source)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
        };
        Rectangle blurred = new()
        {
            Fill = copy,
            Margin = new Thickness(-FrostBlur),
            Effect = new BlurEffect
            {
                Radius = FrostBlur,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Performance,
            },
            IsHitTestVisible = false,
        };
        Rectangle tint = new() { Opacity = 0.62, IsHitTestVisible = false };
        tint.SetResourceReference(Shape.FillProperty, "SolidBackgroundFillColorBaseBrush");
        Border line = new()
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsHitTestVisible = false,
            Opacity = 0.6,
        };
        line.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        void Track()
        {
            double width = Math.Max(1, header.ActualWidth + FrostBlur * 2);
            double height = CaptionHeight + FrostBlur * 2;
            copy.Viewbox = new Rect(-FrostBlur, -FrostBlur, width, height);
            copy.Viewport = new Rect(0, 0, width, height);
        }
        header.SizeChanged += (_, _) => Track();
        Track();
        Grid layers = new() { IsHitTestVisible = false };
        layers.Children.Add(blurred);
        layers.Children.Add(tint);
        layers.Children.Add(line);
        return layers;
    }

    private static UIElement CreateTintedBackdrop()
    {
        Rectangle tint = new() { Opacity = 0.92, IsHitTestVisible = false };
        tint.SetResourceReference(Shape.FillProperty, "SolidBackgroundFillColorBaseBrush");
        Border line = new()
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            IsHitTestVisible = false,
            Opacity = 0.6,
        };
        line.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        Grid layers = new() { IsHitTestVisible = false };
        layers.Children.Add(tint);
        layers.Children.Add(line);
        return layers;
    }

    private void UpdatePinVisual()
    {
        // A pinned panel shows a filled pin in the accent colour
        _pin.SetGlyph(IsPinned ? PinnedGlyph : PinGlyph);
        _pin.SetAccent(IsPinned);
        _pin.ToolTip = IsPinned ? Strings.Library_Unpin : Strings.Library_Pin;
    }

    private static void DetachTitleBar(Window view)
    {
        // A collapsed WPF-UI title bar still loads, hooks the window procedure of whatever window hosts it
        // and subscribes to theme changes, so it is taken out of the tree instead of being hidden
        if (view.FindName("RootTitleBar") is not FrameworkElement title)
            return;
        if (title.Parent is Panel parent)
            parent.Children.Remove(title);
        else if (title.Parent is Decorator decorator && ReferenceEquals(decorator.Child, title))
            decorator.Child = null;
        else if (title.Parent is ContentControl control && ReferenceEquals(control.Content, title))
            control.Content = null;
        else
            title.Visibility = Visibility.Collapsed;
    }

    public void Present(bool interactive, bool activate = true)
    {
        if (_closed)
            return;
        _requested = true;
        _interactive = interactive;
        try
        {
            if (!CreateHandle())
                return;
            UpdateInputStyle();
            ApplyBounds(RobloxWindowTracker.Current);
            if (activate && interactive && IsVisible)
            {
                if (PortableOverlay.Active)
                    PortableOverlay.Focus(this);
                else
                    Activate();
            }
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteWarning("SessionPanelWindow", "The panel could not be shown: " + ex.Message);
        }
    }

    private bool CreateHandle()
    {
        if (_creatingHandle)
            return false;
        _creatingHandle = true;
        try
        {
            _handle = PortableOverlay.Active ? PortableOverlay.Handle(this) : new WindowInteropHelper(this).EnsureHandle();
        }
        finally
        {
            _creatingHandle = false;
        }
        return !_closed;
    }

    public void Prepare()
    {
        if (_closed)
            return;
        try
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost && _view is (SessionNotificationSettings or SessionOverlayLayoutEditor) && !_requested && !IsVisible)
            {
                Left = Top = -32000;
                Show();
                LinuxOverlaySurface.WakePresentation(this);
                DispatcherTimer warmup = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
                warmup.Tick += (_, _) =>
                {
                    warmup.Stop();
                    if (!_closed && !_requested && IsVisible)
                        Hide();
                };
                warmup.Start();
            }
            if (!CreateHandle())
                return;
            UpdateInputStyle();
            if (_requested)
                ApplyBounds(RobloxWindowTracker.Current);
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteWarning("SessionPanelWindow", "The panel could not be prepared: " + ex.Message);
        }
    }

    public void LayOutAhead()
    {
        if (!NeedsLayout)
            return;
        _laidOut = true;
        PreloadView();
        if (!Voidstrap.Utility.Platform.IsWindows || Content is not UIElement content)
            return;
        content.Measure(new Size(Width, Height));
        content.Arrange(new Rect(0, 0, Width, Height));
        content.UpdateLayout();
    }

    public void PreloadView()
    {
        if (!_closed && !_viewVisible)
            (_view as IDockPanelView)?.Preload();
    }

    public void PreloadNext() => _preloaded = _view is not IDockPanelView view || !view.PreloadNext();

    public void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        if (_closed)
            return;
        UpdateInputStyle();
        ApplyBounds(RobloxWindowTracker.Current);
    }

    public void HideForSession()
    {
        _requested = false;
        HidePanel();
        if (!_closed && !StaysLoaded)
            Close();
    }

    private void OnSourceReady(object? sender, EventArgs e)
    {
        if (PortableOverlay.Active)
        {
            _handle = PortableOverlay.Handle(this);
            ApplyLinuxRoundedCorners();
            return;
        }
        _handle = new WindowInteropHelper(this).Handle;
        OverlayDiagnostics.RegisterOverlayHandle(_handle);
        if (!AllowsTransparency && _handle != IntPtr.Zero)
        {
            // A plain window the graphics card draws directly. It used to be a layered window so it could be
            // clicked through while pinned over the game, but that made Windows copy every frame back from the
            // graphics card, which is what made scrolling and everything in the panels lag. Panels now hide
            // whenever the dock does, so they never need to be clicked through.
            SetWindowLongPtrW(
                _handle,
                GwlExStyle,
                (GetWindowLongPtrW(_handle, GwlExStyle) | WsExToolWindow) & ~(WsExLayered | WsExTransparent)
            );
            int round = 2;
            _ = DwmSetWindowAttribute(_handle, 33, ref round, sizeof(int));
        }
        // No Windows fade and zoom when it appears or hides, it shows the instant it is asked for
        if (_handle != IntPtr.Zero && Voidstrap.Utility.Platform.IsWindows)
        {
            int disabled = 1;
            _ = DwmSetWindowAttribute(_handle, 3, ref disabled, sizeof(int));
        }
        UpdateInputStyle();
    }

    internal void PrepareEntrance(nint handle)
    {
        if (!_requested || handle == 0 || _entranceHandle == handle || Wpf.Ui.Animations.RenderReady.ReducedMotion)
            return;
        if (LinuxGameOverlay.SetWindowOpacity(handle, 0.15))
            _entranceHandle = handle;
    }

    private void StartEntrance()
    {
        if (_entranceHandle == 0)
            return;
        _entranceStart = Environment.TickCount64;
        if (_entrance == null)
        {
            _entrance = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(12) };
            _entrance.Tick += OnEntranceTick;
        }
        _entrance.Start();
    }

    private void OnEntranceTick(object? sender, EventArgs e)
    {
        double progress = (Environment.TickCount64 - _entranceStart) / 170.0;
        if (progress >= 1 || !IsVisible || _closed)
            StopEntrance();
        else
            LinuxGameOverlay.SetWindowOpacity(_entranceHandle, 1 - 0.85 * (1 - progress) * (1 - progress));
    }

    private void StopEntrance()
    {
        _entrance?.Stop();
        if (_entranceHandle == 0)
            return;
        LinuxGameOverlay.SetWindowOpacity(_entranceHandle, 1);
        _entranceHandle = 0;
    }

    private void HidePanel()
    {
        if (_drawingAhead)
            return;
        StopEntrance();
        _placed = false;
        EndGesture();
        bool wasVisible = _viewVisible;
        SetHostedViewVisible(false);
        if (_closed)
            return;
        if (wasVisible && _key == "web" && !KeepsRunning)
            UnloadView();
        if (!IsVisible)
            return;
        try
        {
            Hide();
        }
        catch (InvalidOperationException) { }
    }

    private void UnloadView() => (_view as IDockPanelView)?.Unload();

    private void SetHostedViewVisible(bool visible)
    {
        if (_viewVisible == visible)
            return;
        _viewVisible = visible;
        (_view as IDockPanelView)?.SetPanelVisible(visible);
    }

    internal void SetScreenDragHidden(bool hidden)
    {
        IsHitTestVisible = !hidden;
        _screenDragHidden = hidden;
        if (Voidstrap.Utility.Platform.IsWindows && _handle != IntPtr.Zero)
        {
            SetCloak(hidden || _revealPending);
            return;
        }
        Opacity = hidden ? 0 : 1;
        PortableOverlay.SetLinuxClickThrough(this, hidden);
    }

    private void SetCloak(bool cloak)
    {
        if (_handle == IntPtr.Zero || !Voidstrap.Utility.Platform.IsWindows)
            return;
        int value = cloak ? 1 : 0;
        _ = DwmSetWindowAttribute(_handle, 13, ref value, sizeof(int));
    }

    private void RevealWhenDrawn()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        SetCloak(true);
        _drawn = true;
        _revealPending = true;
        _revealTicket++;
        CompositionTarget.Rendering -= OnFrameRendering;
        CompositionTarget.Rendering += OnFrameRendering;
    }

    private void OnFrameRendering(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFrameRendering;
        int ticket = _revealTicket;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Reveal(ticket)));
    }

    private void Reveal(int ticket)
    {
        if (!_revealPending || ticket != _revealTicket)
            return;
        _revealPending = false;
        if (_closed)
            return;
        if (_drawingAhead)
        {
            Hide();
            StopDrawingAhead();
        }
        SetCloak(_screenDragHidden);
        if (_requested && !IsVisible)
            ApplyBounds(RobloxWindowTracker.Current);
    }

    public void DrawAhead()
    {
        if (!NeedsDrawing || _handle == IntPtr.Zero)
            return;
        _drawingAhead = true;
        _host.Visibility = Visibility.Hidden;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (bounds.Valid)
            SetWindowPos(_handle, HwndTopmost, bounds.Left, bounds.Top, 0, 0, 0x0001 | 0x0010);
        RevealWhenDrawn();
        Show();
    }

    private void StopDrawingAhead()
    {
        _drawingAhead = false;
        _host.Visibility = Visibility.Visible;
    }

    private void CancelReveal()
    {
        CompositionTarget.Rendering -= OnFrameRendering;
        _revealPending = false;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyLinuxRoundedCorners();
        if (_viewLoaded)
            return;
        _viewLoaded = true;
        _view.RaiseEvent(new RoutedEventArgs(LoadedEvent));
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLinuxRoundedCorners();

    private void ApplyLinuxRoundedCorners()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || !IsVisible)
            return;
        PortableOverlay.SetLinuxRoundedCorners(this, (int)Math.Ceiling(Width), (int)Math.Ceiling(Height), 12);
    }

    private void OnBounds(object? sender, RobloxWindowRect bounds)
    {
        if (_closed || Dispatcher.HasShutdownStarted)
            return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnBounds(sender, bounds)));
            return;
        }
        ApplyBounds(bounds);
    }

    private void ApplyBounds(RobloxWindowRect bounds)
    {
        if (_closed || _creatingHandle || (_handle == IntPtr.Zero && !PortableOverlay.Active))
            return;
        // Panels only show while the dock is open, pinned ones included
        if (!_requested || !_interactive || !bounds.Valid || !bounds.Foreground)
        {
            HidePanel();
            return;
        }
        try
        {
            DpiScale dpi = PortableOverlay.Scale(this);
            double availableWidth = UsableWidth(bounds, dpi) / dpi.DpiScaleX;
            int usableHeight = UsableHeight(bounds, dpi);
            double availableHeight = usableHeight / dpi.DpiScaleY;
            if (PortableOverlay.Active)
            {
                MinWidth = Math.Min(320, availableWidth);
                MinHeight = Math.Min(180, availableHeight);
            }
            double width = Math.Clamp(Width, Math.Min(MinWidth, availableWidth), Math.Max(1, availableWidth));
            double height = Math.Clamp(Height, Math.Min(MinHeight, availableHeight), Math.Max(1, availableHeight));
            if (width != Width)
                Width = width;
            if (height != Height)
                Height = height;
            int pixelWidth = (int)Math.Ceiling(width * dpi.DpiScaleX);
            int pixelHeight = (int)Math.Ceiling(height * dpi.DpiScaleY);
            int topOffset = UsableTopOffset(bounds, dpi);
            int left = UsableLeft(bounds, dpi) + (int)Math.Round(_x * Math.Max(0, UsableWidth(bounds, dpi) - pixelWidth));
            int top = bounds.Top + topOffset + (int)Math.Round(_y * Math.Max(0, usableHeight - pixelHeight));
            if (_drawingAhead)
            {
                StopDrawingAhead();
                RevealWhenDrawn();
            }
            bool shown = IsVisible;
            if (shown && _placed && left == _lastLeft && top == _lastTop && pixelWidth == _lastWidth && pixelHeight == _lastHeight)
                return;
            // Moved into place while still hidden, so it never flashes up somewhere else first
            if (shown && IsSliding)
            {
                PortableOverlay.Slide(this, left, top, pixelWidth, pixelHeight);
            }
            else if (PortableOverlay.Active)
            {
                if (!shown && Voidstrap.Utility.Platform.UsesLinuxHost)
                    PrepareEntrance(_handle);
                PortableOverlay.Place(this, left, top, pixelWidth, pixelHeight);
            }
            else
            {
                SetWindowPos(_handle, HwndTopmost, left, top, pixelWidth, pixelHeight, 0x0010);
                if (!shown)
                {
                    RevealWhenDrawn();
                    Show();
                }
            }
            if (_closed || !IsVisible)
                return;
            if (!shown && Voidstrap.Utility.Platform.UsesLinuxHost)
                StartEntrance();
            SetHostedViewVisible(true);
            ApplyLinuxRoundedCorners();
            _laidOut = true;
            _placed = true;
            _lastLeft = left;
            _lastTop = top;
            _lastWidth = pixelWidth;
            _lastHeight = pixelHeight;
            if (Voidstrap.Utility.Platform.UsesLinuxHost && !_isSearch)
            {
                int inset = (int)Math.Ceiling(_resizeLeft.Width * dpi.DpiScaleX);
                int actions = (int)Math.Ceiling((_close.Width + (_pin.Visibility == Visibility.Visible ? _pin.Width : 0)) * dpi.DpiScaleX);
                int minX = UsableLeft(bounds, dpi);
                int minY = bounds.Top + topOffset;
                var limits = new LinuxWindowInterop.PanelDrag.Limits(
                    inset, Math.Max(1, pixelWidth - inset - actions), (int)(CaptionHeight * dpi.DpiScaleY),
                    minX, minY, minX + Math.Max(0, UsableWidth(bounds, dpi) - pixelWidth), minY + Math.Max(0, usableHeight - pixelHeight)
                );
                if (_titleDrag?.IsAttachedTo(_handle) != true)
                {
                    _titleDrag?.Dispose();
                    _titleDrag = LinuxWindowInterop.PanelDrag.Attach(_handle, limits, OnTitleReleased);
                }
                _titleDrag?.Update(limits);
            }
        }
        catch (InvalidOperationException ex)
        {
            StopEntrance();
            App.Logger.WriteWarning("SessionPanelWindow", "The panel could not be placed: " + ex.Message);
        }
    }

    private void UpdateInputStyle()
    {
        if (_handle == IntPtr.Zero || !Voidstrap.Utility.Platform.IsWindows)
            return;
        nint style = GetWindowLongPtrW(_handle, GwlExStyle) | WsExToolWindow;
        style = _interactive ? style & ~WsExNoActivate : style | WsExNoActivate;
        style &= ~(WsExLayered | WsExTransparent);
        SetWindowLongPtrW(_handle, GwlExStyle, style);
    }

    private void OnDrag(object sender, DragDeltaEventArgs e)
    {
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (_gesture != null || !bounds.Valid || !double.IsFinite(e.HorizontalChange) || !double.IsFinite(e.VerticalChange))
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        _x = Math.Clamp(_x + e.HorizontalChange * dpi.DpiScaleX / Math.Max(1, UsableWidth(bounds, dpi) - Width * dpi.DpiScaleX), 0, 1);
        _y = Math.Clamp(_y + e.VerticalChange * dpi.DpiScaleY / Math.Max(1, UsableHeight(bounds, dpi) - Height * dpi.DpiScaleY), 0, 1);
        ApplyBounds(bounds);
    }

    private void OnResize(object sender, DragDeltaEventArgs e)
    {
        if (_gesture != null || !double.IsFinite(e.HorizontalChange) || !double.IsFinite(e.VerticalChange))
            return;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (!bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int currentPixelWidth = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int currentLeft = UsableLeft(bounds, dpi) + (int)Math.Round(_x * Math.Max(0, UsableWidth(bounds, dpi) - currentPixelWidth));
        int usableHeight = UsableHeight(bounds, dpi);
        int currentPixelHeight = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        int currentTopOffset = (int)Math.Round(_y * Math.Max(0, usableHeight - currentPixelHeight));

        double newWidth = Math.Clamp(Width + e.HorizontalChange, MinWidth, MaxWidth);
        double newHeight = Math.Clamp(Height + e.VerticalChange, MinHeight, MaxHeight);

        int newPixelWidth = (int)Math.Ceiling(newWidth * dpi.DpiScaleX);
        int newAvailableWidth = Math.Max(1, UsableWidth(bounds, dpi) - newPixelWidth);
        _x = Math.Clamp((double)(currentLeft - UsableLeft(bounds, dpi)) / newAvailableWidth, 0, 1);

        int newPixelHeight = (int)Math.Ceiling(newHeight * dpi.DpiScaleY);
        int newAvailableHeight = Math.Max(1, usableHeight - newPixelHeight);
        _y = Math.Clamp((double)currentTopOffset / newAvailableHeight, 0, 1);

        Width = newWidth;
        Height = newHeight;
        ApplyBounds(bounds);
    }

    private void OnResizeRight(object sender, DragDeltaEventArgs e)
    {
        if (_gesture != null || !double.IsFinite(e.HorizontalChange))
            return;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (!bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int currentPixelWidth = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int currentLeft = UsableLeft(bounds, dpi) + (int)Math.Round(_x * Math.Max(0, UsableWidth(bounds, dpi) - currentPixelWidth));
        double newWidth = Math.Clamp(Width + e.HorizontalChange, MinWidth, MaxWidth);
        int newPixelWidth = (int)Math.Ceiling(newWidth * dpi.DpiScaleX);
        int newAvailable = Math.Max(1, UsableWidth(bounds, dpi) - newPixelWidth);
        _x = Math.Clamp((double)(currentLeft - UsableLeft(bounds, dpi)) / newAvailable, 0, 1);
        Width = newWidth;
        ApplyBounds(bounds);
    }

    private void OnResizeBottom(object sender, DragDeltaEventArgs e)
    {
        if (_gesture != null || !double.IsFinite(e.VerticalChange))
            return;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (!bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int usableHeight = UsableHeight(bounds, dpi);
        int currentPixelHeight = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        int currentTopOffset = (int)Math.Round(_y * Math.Max(0, usableHeight - currentPixelHeight));
        double newHeight = Math.Clamp(Height + e.VerticalChange, MinHeight, MaxHeight);
        int newPixelHeight = (int)Math.Ceiling(newHeight * dpi.DpiScaleY);
        int newAvailableHeight = Math.Max(1, usableHeight - newPixelHeight);
        _y = Math.Clamp((double)currentTopOffset / newAvailableHeight, 0, 1);
        Height = newHeight;
        ApplyBounds(bounds);
    }

    private void OnResizeLeft(object sender, DragDeltaEventArgs e)
    {
        if (_gesture != null || !double.IsFinite(e.HorizontalChange))
            return;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (!bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int currentPixelWidth = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int currentLeft = UsableLeft(bounds, dpi) + (int)Math.Round(_x * Math.Max(0, UsableWidth(bounds, dpi) - currentPixelWidth));
        int currentRight = currentLeft + currentPixelWidth;

        double newWidth = Math.Clamp(Width - e.HorizontalChange, MinWidth, MaxWidth);
        int newPixelWidth = (int)Math.Ceiling(newWidth * dpi.DpiScaleX);
        int newLeft = currentRight - newPixelWidth;
        int newAvailable = Math.Max(1, UsableWidth(bounds, dpi) - newPixelWidth);
        _x = Math.Clamp((double)(newLeft - UsableLeft(bounds, dpi)) / newAvailable, 0, 1);
        Width = newWidth;
        ApplyBounds(bounds);
    }

    private void OnResizeBottomLeft(object sender, DragDeltaEventArgs e)
    {
        if (_gesture != null || !double.IsFinite(e.HorizontalChange) || !double.IsFinite(e.VerticalChange))
            return;
        RobloxWindowRect bounds = RobloxWindowTracker.Current;
        if (!bounds.Valid)
            return;
        DpiScale dpi = PortableOverlay.Scale(this);
        int currentPixelWidth = (int)Math.Ceiling(Width * dpi.DpiScaleX);
        int currentLeft = UsableLeft(bounds, dpi) + (int)Math.Round(_x * Math.Max(0, UsableWidth(bounds, dpi) - currentPixelWidth));
        int currentRight = currentLeft + currentPixelWidth;

        int usableHeight = UsableHeight(bounds, dpi);
        int currentPixelHeight = (int)Math.Ceiling(Height * dpi.DpiScaleY);
        int currentTopOffset = (int)Math.Round(_y * Math.Max(0, usableHeight - currentPixelHeight));

        double newWidth = Math.Clamp(Width - e.HorizontalChange, MinWidth, MaxWidth);
        double newHeight = Math.Clamp(Height + e.VerticalChange, MinHeight, MaxHeight);

        int newPixelWidth = (int)Math.Ceiling(newWidth * dpi.DpiScaleX);
        int newLeft = currentRight - newPixelWidth;
        int newAvailableWidth = Math.Max(1, UsableWidth(bounds, dpi) - newPixelWidth);
        _x = Math.Clamp((double)(newLeft - UsableLeft(bounds, dpi)) / newAvailableWidth, 0, 1);

        int newPixelHeight = (int)Math.Ceiling(newHeight * dpi.DpiScaleY);
        int newAvailableHeight = Math.Max(1, usableHeight - newPixelHeight);
        _y = Math.Clamp((double)currentTopOffset / newAvailableHeight, 0, 1);

        Width = newWidth;
        Height = newHeight;
        ApplyBounds(bounds);
    }

    private void OnGeometryFinished(object sender, DragCompletedEventArgs e)
    {
        EndGesture();
        SaveLayout();
    }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        IsPinned = !IsPinned;
        UpdatePinVisual();
        SaveLayout();
    }

    // Closing a panel yourself also unpins it, so it does not come back next time
    private void CloseByUser()
    {
        if (_closed)
            return;
        if (StaysLoaded)
        {
            if (IsPinned)
                SetPinStateLive(false);
            HideForSession();
            UnloadView();
            HiddenByUser?.Invoke();
            if (PortableOverlay.Active)
                SessionDock.ReturnFocusFromPanel();
            return;
        }
        CloseForGood();
    }

    private void CloseForGood()
    {
        if (_closed)
            return;
        _userClosed = true;
        if (PortableOverlay.Active)
            Dispatcher.BeginInvoke(new Action(CloseRequested));
        else
            Close();
    }

    private void CloseRequested()
    {
        if (!_closed)
        {
            Close();
            SessionDock.ReturnFocusFromPanel();
        }
    }

    private void OnClosePanel(object sender, RoutedEventArgs e) => CloseByUser();

    public void CloseFromDock() => CloseByUser();

    private void OnHostedClick(object sender, RoutedEventArgs e)
    {
        if (_closed || e.OriginalSource is not Button { IsCancel: true })
            return;
        Dispatcher.BeginInvoke(new Action(CloseByUser));
    }

    private void OnViewClosed(object? sender, EventArgs e) => CloseForGood();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_view is SessionNotificationSettings { IsRecordingShortcut: true })
            return;
        if (_view is SessionKeybindingsWindow keybindings && keybindings.HandleHostedPreviewKeyDown(e))
            return;
        if (_view is SessionOverlayLayoutEditor { IsScreenDragActive: true })
            return;
        if (e.Key == Key.Escape && _isSearch)
        {
            e.Handled = true;
            SessionDock.ActiveInstance?.CloseSearch();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DismissRequested?.Invoke(this, EventArgs.Empty);
            if (_closed)
                return;
            SetInteractive(false);
            IntPtr game = RobloxWindowTracker.Current.Hwnd;
            if (PortableOverlay.Active)
                PortableOverlay.ReturnFocus();
            else if (game != IntPtr.Zero)
                SetForegroundWindow(game);
        }
    }

    private void OnTitleReleased(LinuxWindowInterop.PanelDrag drag, int left, int top)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_titleDrag != drag || !_placed || _closed || RobloxWindowTracker.Current is not { Valid: true } bounds)
                return;
            DpiScale dpi = PortableOverlay.Scale(this);
            _x = Math.Clamp((double)(left - UsableLeft(bounds, dpi)) / Math.Max(1, UsableWidth(bounds, dpi) - _lastWidth), 0, 1);
            _y = Math.Clamp((double)(top - bounds.Top - UsableTopOffset(bounds, dpi)) / Math.Max(1, UsableHeight(bounds, dpi) - _lastHeight), 0, 1);
            PortableOverlay.ForgetBounds(this);
            _placed = false;
            ApplyBounds(bounds);
            if (_interactive)
                PortableOverlay.Focus(this);
            SaveLayout();
        }));
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (PortableOverlay.Active && _interactive && !_closed)
            PortableOverlay.Focus(this);
    }

    public string PanelKey => _key;

    internal void FollowDockLayout() => ApplyBounds(RobloxWindowTracker.Current);

    public void ReloadLayoutLive()
    {
        if (_closed)
            return;
        RestoreLayout();
        _placed = false;
        ApplyBounds(RobloxWindowTracker.Current);
    }

    public void SetPinStateLive(bool pinned)
    {
        if (_closed)
            return;
        IsPinned = pinned && _key != SessionDock.HubKey;
        UpdatePinVisual();
        SaveLayout();
    }

    public void CenterInBoundsLive()
    {
        if (_closed)
            return;
        _x = 0.5;
        _y = 0.5;
        SaveLayout();
        _placed = false;
        ApplyBounds(RobloxWindowTracker.Current);
    }

    private void RestoreLayout()
    {
        if (_isSearch)
        {
            _x = 0.5;
            _y = 0.4;
            return;
        }
        if (App.State.Prop.SessionPanels?.TryGetValue(_key, out SessionPanelLayout? saved) != true || saved == null)
        {
            _x = _key == SessionDock.HubKey ? 0.5 : 0.15;
            _y = _key == SessionDock.HubKey ? 0.5 : 0.12;
            IsPinned = false;
            UpdatePinVisual();
            return;
        }
        if (double.IsFinite(saved.X))
            _x = Math.Clamp(saved.X, 0, 1);
        if (double.IsFinite(saved.Y))
            _y = Math.Clamp(saved.Y, 0, 1);
        if (double.IsFinite(saved.Width) && saved.Width >= MinWidth)
            Width = Math.Min(saved.Width, MaxWidth);
        if (double.IsFinite(saved.Height) && saved.Height >= MinHeight)
            Height = Math.Min(saved.Height, MaxHeight);
        IsPinned = saved.Pinned && _key != SessionDock.HubKey;
        UpdatePinVisual();
    }

    private void SaveLayout()
    {
        if (_isSearch)
            return;
        try
        {
            App.State.Prop.SessionPanels ??= new();
            App.State.Prop.SessionPanels[_key] = new SessionPanelLayout
            {
                X = _x,
                Y = _y,
                Width = Width,
                Height = Height,
                Pinned = IsPinned,
            };
            App.State.SaveDeferred();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("SessionPanelWindow", "The panel layout could not be saved: " + ex.Message);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed)
            return;
        SetHostedViewVisible(false);
        StopEntrance();
        if (_entrance != null)
        {
            _entrance.Tick -= OnEntranceTick;
            _entrance = null;
        }
        _titleDrag?.Dispose();
        _titleDrag = null;
        _closed = true;
        EndGesture();
        if (_userClosed)
            IsPinned = false;
        SaveLayout();
        SourceInitialized -= OnSourceReady;
        Loaded -= OnLoaded;
        SizeChanged -= OnSizeChanged;
        CancelReveal();
        Closed -= OnClosed;
        PreviewKeyDown -= OnKey;
        PreviewMouseDown -= OnPointerDown;
        RemoveHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnHostedClick));
        _drag.DragStarted -= OnGestureStarted;
        _drag.DragDelta -= OnDrag;
        _drag.DragCompleted -= OnGeometryFinished;
        _resize.DragStarted -= OnGestureStarted;
        _resize.DragDelta -= OnResize;
        _resize.DragCompleted -= OnGeometryFinished;
        _resizeRight.DragStarted -= OnGestureStarted;
        _resizeRight.DragDelta -= OnResizeRight;
        _resizeRight.DragCompleted -= OnGeometryFinished;
        _resizeBottom.DragStarted -= OnGestureStarted;
        _resizeBottom.DragDelta -= OnResizeBottom;
        _resizeBottom.DragCompleted -= OnGeometryFinished;
        _resizeLeft.DragStarted -= OnGestureStarted;
        _resizeLeft.DragDelta -= OnResizeLeft;
        _resizeLeft.DragCompleted -= OnGeometryFinished;
        _resizeBottomLeft.DragStarted -= OnGestureStarted;
        _resizeBottomLeft.DragDelta -= OnResizeBottomLeft;
        _resizeBottomLeft.DragCompleted -= OnGeometryFinished;
        _pin.Click -= OnPin;
        _close.Click -= OnClosePanel;
        _view.Closed -= OnViewClosed;
        RobloxWindowTracker.Changed -= OnBounds;
        _tracker.Dispose();
        PortableOverlay.Release(this);
        OverlayDiagnostics.UnregisterOverlayHandle(_handle);
        DismissRequested = null;
        HiddenByUser = null;
        Content = null;
        DataContext = null;
        try
        {
            _view.Close();
        }
        catch (InvalidOperationException) { }
    }

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtrW(IntPtr hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtrW(IntPtr hwnd, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Drawn the same way as the Voidstrap title bar's caption buttons: 44 by 30, flush in the corner,
    // a subtle fill that fades in on hover, and the red close hover. Self contained so it never depends
    // on a style being found at runtime.
    private sealed class CaptionButton : Border
    {
        private static readonly Duration Fade = new(TimeSpan.FromMilliseconds(100));
        private readonly Border _hover;
        private readonly Border _toggled;
        private readonly TextBlock _icon;
        private readonly bool _close;
        private bool _pressed;
        private bool _accent;

        public event RoutedEventHandler? Click;

        public CaptionButton(string glyph, double size, bool close, string tip)
        {
            _close = close;
            Width = 44;
            Height = CaptionHeight;
            Background = Brushes.Transparent;
            ToolTip = tip;
            Focusable = false;
            SnapsToDevicePixels = true;
            _hover = new Border { Opacity = 0 };
            // A tinted chip that stays behind a toggled button, the pin while the panel is pinned
            _toggled = new Border
            {
                Opacity = 0,
                Margin = new Thickness(6, 3, 6, 3),
                CornerRadius = new CornerRadius(5),
            };
            _toggled.SetResourceReference(BackgroundProperty, "SystemAccentColorPrimaryBrush");
            _hover.SetResourceReference(BackgroundProperty, close ? "RinCaptionCloseBrush" : "SubtleFillColorSecondaryBrush");
            // Windows' own icon font, the pin is missing from the bundled one and fell back to the colour emoji
            _icon = new TextBlock
            {
                Text = glyph,
                FontFamily = IconFont,
                FontSize = size,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            _icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            Grid layout = new();
            layout.Children.Add(_toggled);
            layout.Children.Add(_hover);
            layout.Children.Add(_icon);
            Child = layout;
            MouseEnter += (_, _) => Refresh();
            MouseLeave += (_, _) => Refresh();
            MouseLeftButtonDown += OnDown;
            MouseLeftButtonUp += OnUp;
            LostMouseCapture += (_, _) =>
            {
                _pressed = false;
                Refresh();
            };
        }

        private static readonly System.Windows.Media.FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        public void SetGlyph(string glyph) => _icon.Text = glyph;

        public void SetAccent(bool accent)
        {
            // Voidstrap's own accent colour on the icon, plus the tinted chip and the solid glyph, so pinned is
            // obvious whatever the accent colour is
            _accent = accent;
            _toggled.Opacity = accent ? 0.28 : 0;
            _icon.SetResourceReference(
                TextBlock.ForegroundProperty,
                accent ? "SystemAccentColorPrimaryBrush" : "TextFillColorPrimaryBrush"
            );
            _icon.FontWeight = accent ? FontWeights.Bold : FontWeights.Normal;
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _pressed = true;
            CaptureMouse();
            Refresh();
            e.Handled = true;
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            bool click = _pressed && IsMouseOver;
            _pressed = false;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            Refresh();
            e.Handled = true;
            if (click)
                Click?.Invoke(this, new RoutedEventArgs());
        }

        private void Refresh()
        {
            bool hovered = IsMouseOver;
            double target =
                _pressed && hovered ? 0.8
                : hovered ? 1.0
                : 0.0;
            _hover.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(target, Fade) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } }
            );
            if (_close)
                _icon.SetResourceReference(
                    TextBlock.ForegroundProperty,
                    hovered ? "RinCaptionCloseTextBrush" : "TextFillColorPrimaryBrush"
                );
            else if (_accent)
                _icon.SetResourceReference(TextBlock.ForegroundProperty, "SystemAccentColorPrimaryBrush");
            _icon.Opacity = _pressed && !_close ? 0.6063 : 1.0;
        }
    }
}
