using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Extensions;
using Voidstrap.Integrations;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.UI.Elements.Overlay
{
    public partial class OverlayWindow : Window
    {
        private readonly Grid _root;
        private readonly TextBlock _locationTextBlock;
        private readonly TextBlock _separatorTextBlock;
        private readonly TextBlock _timeTextBlock;
        private readonly StackPanel _readoutPanel;
        private readonly Border _readoutBorder;

        private readonly DispatcherTimer _updateTimer;
        private readonly RobloxOverlayAnchor _anchor;
        private ActivityWatcher? _activityWatcher;
        private readonly CancellationTokenSource _lifetimeCts = new();

        private bool _showTime;
        private bool _showLocation;
        private int _appliedCornerRadius = 8;

        private const double LinuxReadoutMaxWidth = 520;

        private const string LocationUnavailable = "Location: unavailable";
        private const int LocationRetryMs = 60000;

        private ActivityData? _locatedSession;
        private long _locateAt = long.MaxValue;
        private string _serverLocation = LocationUnavailable;
        private bool _disposed;
        private string _lastTimeText = string.Empty;

        public static bool SurfaceRequired
        {
            get
            {
                var settings = App.Settings.Prop;
                return settings.CurrentTimeDisplay || settings.ShowServerDetailsUI;
            }
        }

        internal static string CurrentLocationDisplay
        {
            get
            {
                if (
                    Application.Current?.Resources["OverlayWindow"] is OverlayWindow existing
                    && !existing._disposed
                    && !string.IsNullOrWhiteSpace(existing._serverLocation)
                )
                {
                    return existing._serverLocation;
                }
                return LocationUnavailable;
            }
        }

        private static bool _screenDragHidden;

        internal static void SetScreenDragHidden(bool hidden)
        {
            _screenDragHidden = hidden;
            if (Application.Current?.Resources["OverlayWindow"] is OverlayWindow existing && !existing._disposed)
            {
                existing._root.Opacity = hidden ? 0 : 1;
            }
        }

        public static void Reconcile(ActivityWatcher? activityWatcher = null)
        {
            Application? application = Application.Current;
            if (application == null || application.Dispatcher.HasShutdownStarted || application.Dispatcher.HasShutdownFinished)
                return;
            if (!application.Dispatcher.CheckAccess())
            {
                application.Dispatcher.BeginInvoke(new Action(() => Reconcile(activityWatcher)));
                return;
            }

            ActivityWatcher? watcher = activityWatcher ?? Watcher.Current?.ActivityWatcher;
            bool required = SurfaceRequired;
            if (application.Resources["OverlayWindow"] is OverlayWindow { _disposed: false } existing)
            {
                if (!required)
                {
                    existing.Close();
                    return;
                }
                if (watcher != null)
                    existing._activityWatcher = watcher;
                existing.RefreshConfiguration();
                return;
            }

            if (!required)
                return;

            OverlayWindow overlay = new(watcher);
            overlay._anchor.Open();
            application.Resources["OverlayWindow"] = overlay;
        }

        public OverlayWindow(ActivityWatcher? activityWatcher = null)
        {
            _activityWatcher = activityWatcher;
            Voidstrap.UI.CornerStyle.SetKeep(this, true);
            LinuxOverlaySurface.ReleaseMainWindowClaim(this);
            Title = "Voidstrap Overlay";
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStyle = WindowStyle.None;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            _root = new Grid { Opacity = _screenDragHidden ? 0 : 1 };

            _readoutPanel = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0) };

            _readoutBorder = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0),
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromRgb(25, 28, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(54, 59, 72)),
                BorderThickness = new Thickness(1),
                Child = _readoutPanel,
            };

            _readoutBorder.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
            _readoutBorder.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");

            _locationTextBlock = CreateTextBlock(new SolidColorBrush(Color.FromRgb(245, 247, 252)));
            _locationTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _locationTextBlock.Text = _serverLocation;

            _separatorTextBlock = CreateTextBlock(new SolidColorBrush(Color.FromRgb(120, 130, 150)));
            _separatorTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            _separatorTextBlock.Text = "  ·  ";
            _separatorTextBlock.Visibility = Visibility.Collapsed;

            _timeTextBlock = CreateTextBlock(new SolidColorBrush(Color.FromRgb(179, 189, 207)));
            _lastTimeText = ClockDisplay.Format(DateTime.UtcNow);
            _timeTextBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _timeTextBlock.Text = _lastTimeText;

            _readoutPanel.Children.Add(_locationTextBlock);
            _readoutPanel.Children.Add(_separatorTextBlock);
            _readoutPanel.Children.Add(_timeTextBlock);

            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                SizeToContent = SizeToContent.WidthAndHeight;
                MaxWidth = LinuxReadoutMaxWidth;
                _readoutBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
                _readoutBorder.VerticalAlignment = VerticalAlignment.Stretch;
                _readoutBorder.MaxWidth = LinuxReadoutMaxWidth;
                _readoutBorder.Background = new SolidColorBrush(Color.FromRgb(12, 13, 16));
                foreach (UIElement child in _readoutPanel.Children)
                {
                    if (child is TextBlock readout)
                        readout.TextTrimming = TextTrimming.CharacterEllipsis;
                }
            }

            _root.Children.Add(_readoutBorder);
            Content = _root;

            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _updateTimer.Tick += OnUpdateTimerTick;

            _anchor = new RobloxOverlayAnchor(this, placement: RobloxOverlayPlacement.TopRight, customPosition: ComputeOverlayPosition, clickThrough: true);

            RefreshConfiguration();

            Loaded += OnOverlayLoaded;
            SizeChanged += OnOverlaySizeChanged;
            IsVisibleChanged += OnOverlayVisibilityChanged;
            Closed += OnUIWindowClosed;
        }

        private static (int Left, int Top) ComputeOverlayPosition(
            RobloxWindowRect rect,
            double scaleX,
            double scaleY,
            int width,
            int height
        )
        {
            var layout = App.Settings.Prop.OverlayLayout ?? new Voidstrap.Models.Persistable.OverlayLayoutSettings();
            int marginX = (int)Math.Round(layout.SafeReadoutEdgeSpacing * scaleX);
            int marginY = (int)Math.Round(layout.SafeReadoutEdgeSpacing * scaleY);
            int minLeft = rect.Left + marginX;
            int maxLeft = Math.Max(minLeft, rect.Left + rect.Width - width - marginX);
            int minTop = rect.Top + marginY;
            int maxTop = Math.Max(minTop, rect.Top + rect.Height - height - marginY);
            int left = minLeft + (int)Math.Round((maxLeft - minLeft) * (layout.SafeReadoutHorizontal / 100.0));
            int top = minTop + (int)Math.Round((maxTop - minTop) * (layout.SafeReadoutVertical / 100.0));
            return (left, top);
        }

        internal static void ApplyReadoutBackground(Border border, double opacity)
        {
            Color fill = Voidstrap.Utility.Platform.UsesLinuxHost
                ? Color.FromRgb(12, 13, 16)
                : border.TryFindResource("SolidBackgroundFillColorBaseBrush") is SolidColorBrush surface ? surface.Color : Color.FromRgb(25, 28, 36);
            Color stroke = border.TryFindResource("SurfaceStrokeColorDefaultBrush") is SolidColorBrush edge ? edge.Color : Color.FromRgb(54, 59, 72);
            border.Background = CreateReadoutBrush(fill, opacity);
            border.BorderBrush = CreateReadoutBrush(stroke, opacity);
        }

        private static SolidColorBrush CreateReadoutBrush(Color color, double opacity)
        {
            SolidColorBrush brush = new(color) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }

        public void RefreshConfiguration()
        {
            if (_disposed)
                return;

            var settings = App.Settings.Prop;
            var layout = settings.OverlayLayout ?? new Voidstrap.Models.Persistable.OverlayLayoutSettings();
            _showTime = settings.CurrentTimeDisplay;
            _showLocation = settings.ShowServerDetailsUI;

            bool horizontal = layout.ReadoutHorizontalLayout;
            _readoutPanel.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;

            _locationTextBlock.Visibility = _showLocation ? Visibility.Visible : Visibility.Collapsed;
            _timeTextBlock.Visibility = _showTime ? Visibility.Visible : Visibility.Collapsed;
            _separatorTextBlock.Visibility = horizontal && _showLocation && _showTime ? Visibility.Visible : Visibility.Collapsed;
            _readoutBorder.Visibility = (_showLocation || _showTime) ? Visibility.Visible : Visibility.Collapsed;

            double scale = layout.SafeReadoutScale;
            _readoutBorder.LayoutTransform = Math.Abs(scale - 1.0) > 0.005 ? new ScaleTransform(scale, scale) : Transform.Identity;

            int radius = (int)Math.Round(layout.SafeReadoutCornerRadius);
            _appliedCornerRadius = radius;
            _readoutBorder.CornerRadius = new CornerRadius(radius);
            ApplyReadoutBackground(_readoutBorder, layout.SafeReadoutOpacity);

            UpdateTime();
            UpdateLocation();
            FitToReadout();
        }

        private void FitToReadout()
        {
            if (_disposed)
                return;

            _readoutBorder.Measure(new Size(LinuxReadoutMaxWidth, double.PositiveInfinity));
            Size desired = _readoutBorder.DesiredSize;
            if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                double nextW = Math.Max(48, Math.Ceiling(desired.Width));
                double nextH = Math.Max(24, Math.Ceiling(desired.Height));
                if (!(Math.Abs(Width - nextW) <= 0.5))
                    Width = nextW;
                if (!(Math.Abs(Height - nextH) <= 0.5))
                    Height = nextH;
            }
            else if (IsLoaded)
            {
                Voidstrap.Integrations.Overlays.LinuxOverlaySurface.ApplyRoundedShape(this, _appliedCornerRadius);
            }
            _anchor?.Refresh();
        }

        private void OnOverlayLoaded(object? sender, RoutedEventArgs e)
        {
            LinuxOverlaySurface.MakeClickThrough(this, _appliedCornerRadius);
            FitToReadout();
            UpdateActiveState(IsVisible);
        }

        private void OnOverlayVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateActiveState(e.NewValue is true);
        }

        private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
        {
            _anchor.Refresh();
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                Voidstrap.Integrations.Overlays.LinuxOverlaySurface.ApplyRoundedShape(this, _appliedCornerRadius);
        }

        private void UpdateActiveState(bool active)
        {
            if (_disposed)
                return;
            if (active)
            {
                if (!_updateTimer.IsEnabled)
                    _updateTimer.Start();
                return;
            }
            _updateTimer.Stop();
        }

        private void OnUpdateTimerTick(object? sender, EventArgs e)
        {
            if (_disposed)
                return;
            try
            {
                Voidstrap.Integrations.Overlays.LinuxOverlaySurface.KeepAbove(this);
                UpdateTime();
                UpdateLocation();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("OverlayWindow::Update", ex);
            }
        }

        private void OnUIWindowClosed(object? sender, EventArgs e)
        {
            if (_disposed)
                return;
            _disposed = true;
            _lifetimeCts.Cancel();
            _updateTimer.Stop();
            _updateTimer.Tick -= OnUpdateTimerTick;
            _anchor.Dispose();
            _lifetimeCts.Dispose();
            Loaded -= OnOverlayLoaded;
            SizeChanged -= OnOverlaySizeChanged;
            IsVisibleChanged -= OnOverlayVisibilityChanged;
            Closed -= OnUIWindowClosed;
            if (Application.Current?.Resources["OverlayWindow"] is OverlayWindow overlay && ReferenceEquals(overlay, this))
                Application.Current.Resources.Remove("OverlayWindow");
        }

        private void UpdateTime()
        {
            if (!_showTime)
                return;

            string text = ClockDisplay.Format(DateTime.UtcNow);
            if (text == _lastTimeText)
                return;
            _lastTimeText = text;
            _timeTextBlock.Text = text;
            FitToReadout();
        }

        private void UpdateLocation()
        {
            ActivityData? session = _showLocation && _activityWatcher is { InGame: true } watcher ? watcher.Data : null;
            bool moved = !ReferenceEquals(session, _locatedSession);
            if (!moved && Environment.TickCount64 < _locateAt)
                return;

            _locatedSession = session;
            _locateAt = long.MaxValue;
            if (moved)
                ShowLocation(LocationUnavailable);
            if (session != null)
                _ = LocateAsync(session);
        }

        private async Task LocateAsync(ActivityData session)
        {
            const string LOG_IDENT = "OverlayWindow::Locate";
            try
            {
                string? location = await session.QueryServerLocationWithRetry(_lifetimeCts.SafeToken());
                if (_disposed || !ReferenceEquals(session, _locatedSession))
                    return;
                if (string.IsNullOrEmpty(location))
                    _locateAt = Environment.TickCount64 + LocationRetryMs;
                ShowLocation("Location: " + (string.IsNullOrEmpty(location) ? "Unknown" : location));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        private void ShowLocation(string text)
        {
            if (text == _serverLocation)
                return;
            _serverLocation = text;
            _locationTextBlock.Text = text;
            FitToReadout();
        }

        private static TextBlock CreateTextBlock(Brush color) =>
            new()
            {
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text"),
                Foreground = color,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.None,
                LineHeight = 23,
                Margin = new Thickness(0, 1, 0, 1),
            };
    }
}
