using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace Voidstrap.UI;

public static class TitleBarHoverTag
{
    private const int ShowDelayMs = 350;

    private const int LingerMs = 400;

    private const int ReshowWindowMs = 600;

    private const double Gap = 6.0;

    private const double Edge = 4.0;

    private static readonly Duration GlideDuration = new(TimeSpan.FromMilliseconds(340));

    private static readonly Duration FadeInDuration = new(TimeSpan.FromMilliseconds(140));

    private static readonly Duration FadeOutDuration = new(TimeSpan.FromMilliseconds(120));

    private static readonly IEasingFunction Ease = CreateEase();

    private static readonly ConditionalWeakTable<Window, Controller> Controllers = new();

    private static bool _installed;

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        EventManager.RegisterClassHandler(typeof(TitleBar), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnTitleBarLoaded));
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.ToolTipOpeningEvent, new ToolTipEventHandler(OnToolTipOpening));
    }

    private static IEasingFunction CreateEase()
    {
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private static void OnTitleBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TitleBar bar || Window.GetWindow(bar) is not Window window)
            return;
        if (window is Elements.Settings.MainWindow || Controllers.TryGetValue(window, out _))
            return;
        if (window.Content is not UIElement root || AdornerLayer.GetAdornerLayer(root) is not AdornerLayer layer)
            return;
        Controllers.Add(window, new Controller(window, bar, root, layer));
    }

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (e.Handled || sender is not FrameworkElement element || Window.GetWindow(element) is not Window window)
            return;
        if (!Controllers.TryGetValue(window, out Controller? controller) || !controller.Owns(element))
            return;
        if (TextOf(element) != null)
            e.Handled = true;
    }

    private static string? TextOf(FrameworkElement element)
    {
        if (!element.IsEnabled || !element.IsVisible || !ToolTipService.GetIsEnabled(element))
            return null;
        object? tip = element.ToolTip;
        if (tip is ToolTip toolTip)
            tip = toolTip.Content;
        return tip is string text && !string.IsNullOrWhiteSpace(text) ? text : null;
    }

    private static DependencyObject? ParentOf(DependencyObject element)
    {
        if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
            return VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element);
        return LogicalTreeHelper.GetParent(element);
    }

    private static void Animate(IAnimatable target, DependencyProperty property, double to, Duration duration, double? from = null)
    {
        DoubleAnimation animation = new(to, duration) { EasingFunction = Ease };
        if (from is double start)
            animation.From = start;
        target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    private static void SetValue<T>(T target, DependencyProperty property, double value)
        where T : DependencyObject, IAnimatable
    {
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
    }

    private sealed class Controller
    {
        private readonly Window _window;

        private readonly TitleBar _bar;

        private readonly UIElement _root;

        private readonly AdornerLayer _layer;

        private readonly TagAdorner _adorner;

        private readonly DispatcherTimer _timer;

        private bool _timerOpens;

        private FrameworkElement? _hover;

        private FrameworkElement? _shown;

        private long _hiddenAt = long.MinValue;

        public Controller(Window window, TitleBar bar, UIElement root, AdornerLayer layer)
        {
            _window = window;
            _bar = bar;
            _root = root;
            _layer = layer;
            _adorner = new TagAdorner(root);
            layer.Add(_adorner);
            _timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher);
            _timer.Tick += Timer_Tick;
            _bar.AddHandler(UIElement.MouseMoveEvent, new MouseEventHandler(Bar_MouseMove), true);
            _bar.MouseLeave += Bar_MouseLeave;
            _window.SizeChanged += Window_SizeChanged;
            _window.PreviewMouseDown += Window_PreviewMouseDown;
            _window.Deactivated += Window_Deactivated;
            _window.Closed += Window_Closed;
        }

        public bool Owns(DependencyObject element)
        {
            for (DependencyObject? current = element; current != null; current = ParentOf(current))
            {
                if (ReferenceEquals(current, _bar))
                    return true;
            }
            return false;
        }

        private FrameworkElement? FindTarget(DependencyObject? source)
        {
            for (DependencyObject? current = source; current != null; current = ParentOf(current))
            {
                if (ReferenceEquals(current, _bar))
                    return null;
                if (current is FrameworkElement element && TextOf(element) != null)
                    return Owns(element) ? element : null;
            }
            return null;
        }

        private void Bar_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed)
                return;
            FrameworkElement? target = FindTarget(e.OriginalSource as DependencyObject);
            if (ReferenceEquals(target, _hover))
                return;
            _hover = target;
            if (target == null)
            {
                ScheduleHide();
                return;
            }
            if (_shown != null)
            {
                Glide(target);
                return;
            }
            if (Environment.TickCount64 - _hiddenAt < ReshowWindowMs)
            {
                Open(target);
                return;
            }
            StartTimer(true, ShowDelayMs);
        }

        private void Bar_MouseLeave(object sender, MouseEventArgs e)
        {
            _hover = null;
            ScheduleHide();
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => Hide(false);

        private void Window_Deactivated(object? sender, EventArgs e) => Hide(false);

        private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            Hide(false);
            _hiddenAt = long.MinValue;
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _timer.Stop();
            _timer.Tick -= Timer_Tick;
            _bar.RemoveHandler(UIElement.MouseMoveEvent, new MouseEventHandler(Bar_MouseMove));
            _bar.MouseLeave -= Bar_MouseLeave;
            _window.SizeChanged -= Window_SizeChanged;
            _window.PreviewMouseDown -= Window_PreviewMouseDown;
            _window.Deactivated -= Window_Deactivated;
            _window.Closed -= Window_Closed;
            _layer.Remove(_adorner);
            _hover = null;
            _shown = null;
            Controllers.Remove(_window);
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            _timer.Stop();
            if (!_timerOpens)
            {
                Hide(true);
                return;
            }
            if (_hover != null)
                Open(_hover);
        }

        private void StartTimer(bool opens, int milliseconds)
        {
            _timer.Stop();
            _timerOpens = opens;
            _timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            _timer.Start();
        }

        private void ScheduleHide()
        {
            if (_shown == null)
            {
                _timer.Stop();
                return;
            }
            StartTimer(false, LingerMs);
        }

        private bool TryLayout(FrameworkElement target, out double x, out double y, out Size size)
        {
            x = y = 0;
            size = default;
            string? text = TextOf(target);
            if (text == null || PresentationSource.FromVisual(target) == null)
                return false;
            Rect bounds;
            try
            {
                bounds = target.TransformToVisual(_root).TransformBounds(new Rect(target.RenderSize));
            }
            catch (InvalidOperationException)
            {
                return false;
            }
            size = _adorner.Measure(text);
            Size area = _root.RenderSize;
            x = bounds.Left + (bounds.Width - size.Width) / 2.0;
            y = bounds.Bottom + Gap;
            x = Math.Round(Math.Clamp(x, Edge, Math.Max(Edge, area.Width - size.Width - Edge)));
            y = Math.Round(Math.Clamp(y, Edge, Math.Max(Edge, area.Height - size.Height - Edge)));
            return true;
        }

        private void Open(FrameworkElement target)
        {
            _timer.Stop();
            if (!TryLayout(target, out double x, out double y, out Size size))
                return;
            Border tag = _adorner.Box;
            SetValue(tag, FrameworkElement.WidthProperty, size.Width);
            SetValue(tag, FrameworkElement.HeightProperty, size.Height);
            SetValue(_adorner.Text, UIElement.OpacityProperty, 1.0);
            SetValue(_adorner.Shift, TranslateTransform.XProperty, x);
            Animate(_adorner.Shift, TranslateTransform.YProperty, y, GlideDuration, y - 4.0);
            tag.Visibility = Visibility.Visible;
            Animate(tag, UIElement.OpacityProperty, 1.0, FadeInDuration, 0.0);
            _shown = target;
        }

        private void Glide(FrameworkElement target)
        {
            _timer.Stop();
            Border tag = _adorner.Box;
            if (ReferenceEquals(target, _shown) && tag.Opacity > 0.99)
                return;
            bool changed = !ReferenceEquals(target, _shown);
            if (!TryLayout(target, out double x, out double y, out Size size))
            {
                Hide(false);
                return;
            }
            tag.Visibility = Visibility.Visible;
            Animate(tag, UIElement.OpacityProperty, 1.0, FadeInDuration);
            Animate(_adorner.Shift, TranslateTransform.XProperty, x, GlideDuration);
            Animate(_adorner.Shift, TranslateTransform.YProperty, y, GlideDuration);
            Animate(tag, FrameworkElement.WidthProperty, size.Width, GlideDuration);
            Animate(tag, FrameworkElement.HeightProperty, size.Height, GlideDuration);
            if (changed)
                Animate(_adorner.Text, UIElement.OpacityProperty, 1.0, GlideDuration, 0.15);
            _shown = target;
        }

        private void Hide(bool animated)
        {
            _timer.Stop();
            if (_shown == null)
                return;
            _shown = null;
            _hiddenAt = Environment.TickCount64;
            Border tag = _adorner.Box;
            if (!animated)
            {
                SetValue(tag, UIElement.OpacityProperty, 0.0);
                tag.Visibility = Visibility.Collapsed;
                return;
            }
            DoubleAnimation fade = new(0.0, FadeOutDuration) { EasingFunction = Ease };
            fade.Completed += Fade_Completed;
            tag.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void Fade_Completed(object? sender, EventArgs e)
        {
            if (sender is Clock clock)
                clock.Completed -= Fade_Completed;
            if (_shown == null)
                _adorner.Box.Visibility = Visibility.Collapsed;
        }
    }

    private sealed class TagAdorner : Adorner
    {
        private const double ChromeWidth = 26.0;

        private const double ChromeHeight = 18.0;

        private const double TextMaxWidth = 300.0;

        private readonly Canvas _canvas = new() { IsHitTestVisible = false };

        public Border Box { get; }

        public TextBlock Text { get; }

        public TranslateTransform Shift { get; } = new();

        public TagAdorner(UIElement adorned)
            : base(adorned)
        {
            IsHitTestVisible = false;
            Text = new TextBlock
            {
                MaxWidth = TextMaxWidth,
                TextWrapping = TextWrapping.Wrap,
                UseLayoutRounding = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
            };
            Text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            Box = new Border
            {
                Visibility = Visibility.Collapsed,
                Opacity = 0,
                Padding = new Thickness(12, 8, 12, 8),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                ClipToBounds = true,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true,
                RenderTransform = Shift,
                Child = Text,
            };
            Box.SetValue(TextElement.FontSizeProperty, 12.0);
            Box.SetResourceReference(Border.BorderBrushProperty, "ControlElevationBorderBrush");
            Box.SetResourceReference(Border.BackgroundProperty, "SystemFillColorSolidNeutralBackgroundBrush");
            _canvas.Children.Add(Box);
            AddVisualChild(_canvas);
        }

        public Size Measure(string text)
        {
            Text.Text = text;
            Text.Width = double.NaN;
            Text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size needed = new(Math.Ceiling(Text.DesiredSize.Width), Math.Ceiling(Text.DesiredSize.Height));
            Text.Width = needed.Width;
            return new Size(needed.Width + ChromeWidth, needed.Height + ChromeHeight);
        }

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _canvas;

        protected override Size MeasureOverride(Size constraint)
        {
            _canvas.Measure(constraint);
            return AdornedElement.RenderSize;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            _canvas.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }
}
