using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Voidstrap.UI.Elements.Controls
{
    public sealed class StatsBarChart : Grid
    {
        public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
            nameof(Items), typeof(IEnumerable), typeof(StatsBarChart),
            new PropertyMetadata(null, OnItemsChanged));

        public static readonly DependencyProperty BarBrushProperty = DependencyProperty.Register(
            nameof(BarBrush), typeof(Brush), typeof(StatsBarChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnVisualChanged));

        public static readonly DependencyProperty ShowEveryNthLabelProperty = DependencyProperty.Register(
            nameof(ShowEveryNthLabel), typeof(int), typeof(StatsBarChart),
            new PropertyMetadata(0, OnVisualChanged));

        public static readonly DependencyProperty MaxLabelProperty = DependencyProperty.Register(
            nameof(MaxLabel), typeof(string), typeof(StatsBarChart),
            new PropertyMetadata(null, OnVisualChanged));

        public IEnumerable? Items
        {
            get => (IEnumerable?)GetValue(ItemsProperty);
            set => SetValue(ItemsProperty, value);
        }

        public Brush? BarBrush
        {
            get => (Brush?)GetValue(BarBrushProperty);
            set => SetValue(BarBrushProperty, value);
        }

        public int ShowEveryNthLabel
        {
            get => (int)GetValue(ShowEveryNthLabelProperty);
            set => SetValue(ShowEveryNthLabelProperty, value);
        }

        public string? MaxLabel
        {
            get => (string?)GetValue(MaxLabelProperty);
            set => SetValue(MaxLabelProperty, value);
        }

        private const double LabelArea = 22;
        private const double TopPad = 18;
        private const double GrowMs = 350;

        private readonly ChartLayer _layer;
        private readonly Border _tip;
        private readonly TextBlock _tipTitle;
        private readonly TextBlock _tipValue;
        private readonly TextBlock _tipDetail;
        private readonly TranslateTransform _tipShift = new();
        private readonly Stopwatch _growClock = new();

        private List<StatsBarItem> _items = new();
        private INotifyCollectionChanged? _observed;
        private int _hover = -1;
        private double _tipX;
        private double _tipY;
        private double _tipTargetX;
        private double _tipTargetY;
        private double _tipOpacity;
        private double _tipTargetOpacity;
        private bool _tipPlaced;
        private bool _ticking;
        private bool _loaded;

        public StatsBarChart()
        {
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            ClipToBounds = true;
            Background = Brushes.Transparent;
            MinHeight = 120;

            _layer = new ChartLayer(this);
            Children.Add(_layer);

            _tipTitle = new TextBlock { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            _tipTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _tipValue = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
            _tipValue.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _tipDetail = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 220 };
            _tipDetail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");

            var stack = new StackPanel();
            stack.Children.Add(_tipTitle);
            stack.Children.Add(_tipValue);
            stack.Children.Add(_tipDetail);

            _tip = new Border
            {
                Child = stack,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 9),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransform = _tipShift
            };
            _tip.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorTertiaryBrush");
            _tip.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            Children.Add(_tip);

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            MouseMove += OnChartMouseMove;
            MouseLeave += OnChartMouseLeave;
        }

        internal IReadOnlyList<StatsBarItem> BarItems => _items;
        internal int HoverIndex => _hover;
        internal double GrowProgress
        {
            get
            {
                if (!_growClock.IsRunning)
                    return 1;
                double t = Math.Min(1, _growClock.Elapsed.TotalMilliseconds / GrowMs);
                return 1 - Math.Pow(1 - t, 3);
            }
        }

        internal static Rect PlotRect(Size size) =>
            new(0, TopPad, Math.Max(0, size.Width), Math.Max(0, size.Height - TopPad - LabelArea));

        internal static double LabelAreaHeight => LabelArea;

        private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var chart = (StatsBarChart)d;
            chart.Observe(e.NewValue as INotifyCollectionChanged);
            chart.Reload();
        }

        private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
            ((StatsBarChart)d)._layer.InvalidateVisual();

        private void Observe(INotifyCollectionChanged? source)
        {
            if (_observed is not null)
                _observed.CollectionChanged -= OnSourceCollectionChanged;
            _observed = _loaded ? source : null;
            if (_observed is not null)
                _observed.CollectionChanged += OnSourceCollectionChanged;
        }

        private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Reload();

        private void Reload()
        {
            _items = Items?.OfType<StatsBarItem>().ToList() ?? new List<StatsBarItem>();
            _hover = -1;
            _tipTargetOpacity = 0;
            _growClock.Restart();
            StartTicking();
            _layer.InvalidateVisual();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _loaded = true;
            Observe(Items as INotifyCollectionChanged);
            _growClock.Restart();
            StartTicking();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _loaded = false;
            Observe(null);
            StopTicking();
            _growClock.Reset();
            _hover = -1;
            _tipOpacity = _tipTargetOpacity = 0;
            _tip.Opacity = 0;
            _tipPlaced = false;
        }

        private void OnChartMouseMove(object sender, MouseEventArgs e)
        {
            int count = _items.Count;
            if (count == 0 || ActualWidth <= 0)
            {
                OnChartMouseLeave(sender, e);
                return;
            }

            Point p = e.GetPosition(this);
            int index = Math.Clamp((int)(p.X / (ActualWidth / count)), 0, count - 1);

            if (index != _hover)
            {
                _hover = index;
                var item = _items[index];
                _tipTitle.Text = item.Label;
                _tipValue.Text = item.ValueText;
                _tipDetail.Text = item.Detail ?? string.Empty;
                _tipDetail.Visibility = string.IsNullOrEmpty(item.Detail) ? Visibility.Collapsed : Visibility.Visible;
                _tip.UpdateLayout();
                _layer.InvalidateVisual();
            }

            double w = _tip.ActualWidth;
            double h = _tip.ActualHeight;
            double x = p.X + 16;
            if (x + w > ActualWidth - 4)
                x = p.X - 16 - w;
            double y = p.Y - h - 12;
            if (y < 4)
                y = p.Y + 18;
            _tipTargetX = Math.Clamp(x, 4, Math.Max(4, ActualWidth - w - 4));
            _tipTargetY = Math.Clamp(y, 4, Math.Max(4, ActualHeight - h - 4));
            _tipTargetOpacity = 1;

            if (!_tipPlaced)
            {
                _tipX = _tipTargetX;
                _tipY = _tipTargetY;
                _tipPlaced = true;
            }

            StartTicking();
        }

        private void OnChartMouseLeave(object sender, MouseEventArgs e)
        {
            if (_hover != -1)
            {
                _hover = -1;
                _layer.InvalidateVisual();
            }
            _tipTargetOpacity = 0;
            StartTicking();
        }

        private void StartTicking()
        {
            if (_ticking || !_loaded)
                return;
            _ticking = true;
            CompositionTarget.Rendering += OnRenderingTick;
        }

        private void StopTicking()
        {
            if (!_ticking)
                return;
            _ticking = false;
            CompositionTarget.Rendering -= OnRenderingTick;
        }

        private void OnRenderingTick(object? sender, EventArgs e)
        {
            bool busy = false;

            if (_growClock.IsRunning)
            {
                if (_growClock.Elapsed.TotalMilliseconds >= GrowMs)
                    _growClock.Reset();
                else
                    busy = true;
                _layer.InvalidateVisual();
            }

            _tipX += (_tipTargetX - _tipX) * 0.22;
            _tipY += (_tipTargetY - _tipY) * 0.22;
            _tipOpacity += (_tipTargetOpacity - _tipOpacity) * 0.2;

            bool settled = Math.Abs(_tipTargetX - _tipX) < 0.3
                && Math.Abs(_tipTargetY - _tipY) < 0.3
                && Math.Abs(_tipTargetOpacity - _tipOpacity) < 0.01;

            if (settled)
            {
                _tipX = _tipTargetX;
                _tipY = _tipTargetY;
                _tipOpacity = _tipTargetOpacity;
                if (_tipOpacity == 0)
                    _tipPlaced = false;
            }
            else
            {
                busy = true;
            }

            _tipShift.X = Math.Round(_tipX);
            _tipShift.Y = Math.Round(_tipY);
            _tip.Opacity = _tipOpacity;

            if (!busy)
                StopTicking();
        }

        internal Brush ResolveBarBrush() =>
            BarBrush ?? TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Brushes.SteelBlue;

        internal string ResolveMaxLabel()
        {
            if (!string.IsNullOrEmpty(MaxLabel))
                return MaxLabel;
            StatsBarItem? max = null;
            foreach (var item in _items)
                if (max is null || item.Value > max.Value)
                    max = item;
            return max is null || max.Value <= 0 ? string.Empty : max.ValueText;
        }

        private sealed class ChartLayer : FrameworkElement
        {
            private readonly StatsBarChart _owner;

            public ChartLayer(StatsBarChart owner)
            {
                _owner = owner;
                IsHitTestVisible = false;
                SnapsToDevicePixels = true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                Size size = new(ActualWidth, ActualHeight);
                Rect plot = PlotRect(size);
                if (plot.Width <= 0 || plot.Height <= 0)
                    return;

                double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var typeface = new Typeface(TextElement.GetFontFamily(_owner), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                var gridBrush = _owner.TryFindResource("TextFillColorPrimaryBrush") as Brush ?? Brushes.White;
                var mutedBrush = _owner.TryFindResource("TextFillColorTertiaryBrush") as Brush ?? Brushes.Gray;

                var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle(new double[] { 2, 4 }, 0) };
                if (gridPen.CanFreeze)
                    gridPen.Freeze();
                dc.PushOpacity(0.12);
                for (int i = 0; i < 3; i++)
                {
                    double y = Math.Round(plot.Top + plot.Height * i / 3) + 0.5;
                    dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                }
                dc.Pop();
                var basePen = new Pen(gridBrush, 1);
                if (basePen.CanFreeze)
                    basePen.Freeze();
                dc.PushOpacity(0.22);
                double baseY = Math.Round(plot.Bottom) + 0.5;
                dc.DrawLine(basePen, new Point(plot.Left, baseY), new Point(plot.Right, baseY));
                dc.Pop();

                string maxText = _owner.ResolveMaxLabel();
                if (maxText.Length > 0)
                {
                    var ft = new FormattedText(maxText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 10.5, mutedBrush, dip);
                    dc.DrawText(ft, new Point(plot.Left + 2, plot.Top - ft.Height - 2));
                }

                var items = _owner.BarItems;
                int count = items.Count;
                if (count == 0)
                    return;

                double max = 0;
                foreach (var item in items)
                    if (item.Value > max)
                        max = item.Value;

                double slot = plot.Width / count;
                double gap = Math.Clamp(slot * 0.28, 2, 14);
                double barWidth = Math.Max(2, slot - gap);
                double radius = Math.Min(5, barWidth / 2);
                double progress = _owner.GrowProgress;
                int hover = _owner.HoverIndex;

                Color accent = _owner.ResolveBarBrush() is SolidColorBrush scb ? scb.Color : Color.FromRgb(96, 160, 255);
                Brush barFill = MakeGradient(accent, 1.0, 0.55);
                Brush hoverFill = MakeGradient(Lighten(accent, 0.25), 1.0, 0.75);
                Brush dimFill = MakeGradient(accent, 0.55, 0.3);
                Brush highlightFill = MakeGradient(Lighten(accent, 0.12), 1.0, 0.7);

                if (hover >= 0 && hover < count)
                {
                    var column = new LinearGradientBrush(
                        Color.FromArgb(0, accent.R, accent.G, accent.B),
                        Color.FromArgb(40, accent.R, accent.G, accent.B), 90);
                    column.Freeze();
                    dc.DrawRoundedRectangle(column, null, new Rect(slot * hover + 1, plot.Top - TopPad + 2, Math.Max(1, slot - 2), plot.Height + TopPad - 2), 6, 6);
                }

                for (int i = 0; i < count; i++)
                {
                    var item = items[i];
                    double ratio = max > 0 ? Math.Max(0, item.Value) / max : 0;
                    double h = Math.Max(2, ratio * plot.Height * progress);
                    double x = slot * i + gap / 2;
                    var rect = new Rect(x, plot.Bottom - h, barWidth, h);
                    Brush fill = i == hover ? hoverFill : hover >= 0 ? dimFill : item.Highlight ? highlightFill : barFill;
                    if (item.Value <= 0)
                        dc.PushOpacity(0.35);
                    dc.DrawGeometry(fill, null, TopRounded(rect, Math.Min(radius, h / 2)));
                    if (item.Value <= 0)
                        dc.Pop();
                }

                int step = _owner.ShowEveryNthLabel;
                if (step <= 0)
                {
                    double widest = 0;
                    foreach (var item in items)
                        widest = Math.Max(widest, new FormattedText(item.Label ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 10.5, mutedBrush, dip).Width);
                    step = Math.Max(1, (int)Math.Ceiling((widest + 8) / Math.Max(1, slot)));
                }

                for (int i = 0; i < count; i++)
                {
                    if (i % step != 0 && i != hover)
                        continue;
                    if (i != hover && hover >= 0 && Math.Abs(i - hover) < step && i % step == 0 && step > 1)
                        continue;
                    var brush = i == hover ? (_owner.TryFindResource("TextFillColorPrimaryBrush") as Brush ?? Brushes.White) : mutedBrush;
                    var ft = new FormattedText(items[i].Label ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, 10.5, brush, dip);
                    double cx = slot * i + slot / 2 - ft.Width / 2;
                    cx = Math.Clamp(cx, 0, Math.Max(0, plot.Width - ft.Width));
                    dc.DrawText(ft, new Point(Math.Round(cx), Math.Round(plot.Bottom + (LabelAreaHeight - ft.Height) / 2 + 1)));
                }
            }

            private static Brush MakeGradient(Color c, double topAlpha, double bottomAlpha)
            {
                var brush = new LinearGradientBrush(
                    Color.FromArgb((byte)(255 * topAlpha), c.R, c.G, c.B),
                    Color.FromArgb((byte)(255 * bottomAlpha), c.R, c.G, c.B), 90);
                brush.Freeze();
                return brush;
            }

            private static Color Lighten(Color c, double amount) => Color.FromRgb(
                (byte)(c.R + (255 - c.R) * amount),
                (byte)(c.G + (255 - c.G) * amount),
                (byte)(c.B + (255 - c.B) * amount));

            private static Geometry TopRounded(Rect r, double radius)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(r.Left, r.Bottom), true, true);
                    ctx.LineTo(new Point(r.Left, r.Top + radius), false, false);
                    ctx.ArcTo(new Point(r.Left + radius, r.Top), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
                    ctx.LineTo(new Point(r.Right - radius, r.Top), false, false);
                    ctx.ArcTo(new Point(r.Right, r.Top + radius), new Size(radius, radius), 0, false, SweepDirection.Clockwise, false, false);
                    ctx.LineTo(new Point(r.Right, r.Bottom), false, false);
                }
                geo.Freeze();
                return geo;
            }
        }
    }
}
