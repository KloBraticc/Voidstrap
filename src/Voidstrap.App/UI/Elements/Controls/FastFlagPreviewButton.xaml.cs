using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations.FastFlagPreview;
using Voidstrap.Models;
using Voidstrap.Resources;

namespace Voidstrap.UI.Elements.Controls
{
    public partial class FastFlagPreviewButton : UserControl
    {
        public static readonly DependencyProperty AspectProperty =
            DependencyProperty.Register(nameof(Aspect), typeof(FastFlagPreviewAspect), typeof(FastFlagPreviewButton));

        private readonly DispatcherTimer _closeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

        private UIElement? _card;

        private int _version;

        public FastFlagPreviewAspect Aspect
        {
            get => (FastFlagPreviewAspect)GetValue(AspectProperty);
            set => SetValue(AspectProperty, value);
        }

        public FastFlagPreviewButton()
        {
            InitializeComponent();
            if (!VoidRenderPreview.IsSupported)
                Visibility = Visibility.Collapsed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _closeTimer.Tick += OnCloseTick;
            _card = FindCard();
            if (_card != null)
            {
                _card.MouseEnter += OnCardHover;
                _card.MouseLeave += OnCardHover;
            }
            UpdateEyeVisibility();
            VoidRenderPreview.Warm();
            VoidRenderPreview.Prewarm(new[] { FastFlagPreviewFrame.Before(Aspect), FastFlagPreviewFrame.Current(Aspect) }, true);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _closeTimer.Stop();
            _closeTimer.Tick -= OnCloseTick;
            if (_card != null)
            {
                _card.MouseEnter -= OnCardHover;
                _card.MouseLeave -= OnCardHover;
                _card = null;
            }
            PreviewPopup.IsOpen = false;
        }

        private UIElement? FindCard()
        {
            DependencyObject? node = VisualTreeHelper.GetParent(this);
            while (node != null)
            {
                if (node is Wpf.Ui.Controls.CardControl or Wpf.Ui.Controls.CardExpander)
                    return (UIElement)node;
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private void OnCardHover(object sender, MouseEventArgs e) => UpdateEyeVisibility();

        private void UpdateEyeVisibility()
        {
            bool visible = _card == null || _card.IsMouseOver || PreviewPopup.IsOpen;
            PreviewButton.Opacity = visible ? 1 : 0;
            PreviewButton.IsHitTestVisible = visible;
        }

        private void OnEyeEnter(object sender, MouseEventArgs e)
        {
            _closeTimer.Stop();
            if (!PreviewPopup.IsOpen)
                PreviewPopup.IsOpen = true;
        }

        private void OnPointerLeave(object sender, MouseEventArgs e) => _closeTimer.Start();

        private void OnCloseTick(object? sender, EventArgs e)
        {
            if (PreviewButton.IsMouseOver || PopupCard.IsMouseOver)
                return;
            _closeTimer.Stop();
            PreviewPopup.IsOpen = false;
            UpdateEyeVisibility();
        }

        private void OnTipOpened(object? sender, EventArgs e) => LoadFrames();

        private void OnTipClosed(object? sender, EventArgs e) => _version++;

        private void OnFullscreenClick(object sender, RoutedEventArgs e)
        {
            const string LOG_IDENT = "FastFlagPreviewButton::OnFullscreenClick";
            _closeTimer.Stop();
            PreviewPopup.IsOpen = false;
            FastFlagPreviewFrame before = FastFlagPreviewFrame.Before(Aspect) with { Large = true };
            FastFlagPreviewFrame after = FastFlagPreviewFrame.Current(Aspect) with { Large = true };
            ImageSource? beforeSource = SourceFor(before, BeforeImage);
            ImageSource? afterSource = SourceFor(after, AfterImage);
            Image beforeImage = new() { Stretch = Stretch.Uniform, Source = beforeSource };
            Image afterImage = new() { Stretch = Stretch.Uniform, Source = afterSource };
            UniformGrid grid = new() { Columns = 2, Margin = new Thickness(16) };
            Wpf.Ui.Controls.ProgressRing beforeRing = new() { IsIndeterminate = true, Width = 48, Height = 48, Visibility = beforeSource is null ? Visibility.Visible : Visibility.Collapsed };
            Wpf.Ui.Controls.ProgressRing afterRing = new() { IsIndeterminate = true, Width = 48, Height = 48, Visibility = afterSource is null ? Visibility.Visible : Visibility.Collapsed };
            grid.Children.Add(Labeled(beforeImage, beforeRing, Strings.Ui_FastFlags_Preview_Before));
            grid.Children.Add(Labeled(afterImage, afterRing, Strings.Ui_FastFlags_Preview_After));
            Window window = new()
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                WindowState = System.Windows.WindowState.Maximized,
                Background = Brushes.Black,
                ShowInTaskbar = false,
                Title = Strings.Ui_FastFlags_Preview_Fullscreen,
                Content = grid,
            };
            window.KeyDown += OnFullscreenKeyDown;
            window.MouseLeftButtonUp += OnFullscreenMouseUp;
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                OpenLinuxFullscreen(window);
            window.Loaded += async (_, _) =>
            {
                try
                {
                    Task<BitmapSource> beforeTask = Task.Run(() => VoidRenderPreview.RenderAsync(before, null, CancellationToken.None));
                    Task<BitmapSource> afterTask = Task.Run(() => VoidRenderPreview.RenderAsync(after, null, CancellationToken.None));
                    beforeImage.Source = await beforeTask;
                    beforeRing.Visibility = Visibility.Collapsed;
                    afterImage.Source = await afterTask;
                    afterRing.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Large preview frames unavailable: " + ex.Message);
                    beforeRing.Visibility = Visibility.Collapsed;
                    afterRing.Visibility = Visibility.Collapsed;
                }
            };
            window.ShowOwnedDialog();
            window.KeyDown -= OnFullscreenKeyDown;
            window.MouseLeftButtonUp -= OnFullscreenMouseUp;
        }

        // On Linux a window that starts out maximized draws nothing, one that can't be resized never gets fullscreen, and one
        // with a size of its own goes back to it. LinuxWindowMode keeps it from being resized once it is fullscreen.
        private static void OpenLinuxFullscreen(Window window)
        {
            window.WindowState = System.Windows.WindowState.Normal;
            window.ResizeMode = ResizeMode.CanResize;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.PreviewKeyDown += OnFullscreenKeyDown;
            LinuxWindowMode.Attach(window);
            window.Loaded += (_, _) => LinuxWindowMode.ToggleFullscreen(window);
        }

        private static ImageSource? SourceFor(FastFlagPreviewFrame frame, Image fallback) =>
            VoidRenderPreview.TryGetCached(frame) ?? VoidRenderPreview.TryGetNearest(frame) ?? fallback.Source;

        private static Grid Labeled(Image image, Wpf.Ui.Controls.ProgressRing ring, string label)
        {
            Grid cell = new() { Margin = new Thickness(8) };
            cell.Children.Add(image);
            cell.Children.Add(ring);
            cell.Children.Add(new Border
            {
                Margin = new Thickness(12),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0xAA, 0, 0, 0)),
                Child = new TextBlock { Text = label, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
            });
            return cell;
        }

        private static void OnFullscreenKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || sender is not Window window)
                return;
            e.Handled = true;
            window.Close();
        }

        private static void OnFullscreenMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is Window window)
                window.Close();
        }

        private async void LoadFrames()
        {
            const string LOG_IDENT = "FastFlagPreviewButton::LoadFrames";
            int version = ++_version;
            FastFlagPreviewFrame before = FastFlagPreviewFrame.Before(Aspect);
            FastFlagPreviewFrame after = FastFlagPreviewFrame.Current(Aspect);
            BitmapSource? beforeCached = VoidRenderPreview.TryGetCached(before);
            BitmapSource? afterCached = VoidRenderPreview.TryGetCached(after);
            BitmapSource? beforeFallback = beforeCached ?? VoidRenderPreview.TryGetNearest(before);
            BitmapSource? afterFallback = afterCached ?? VoidRenderPreview.TryGetNearest(after);
            BeforeImage.Source = beforeFallback;
            AfterImage.Source = afterFallback;
            StatusPanel.Visibility = afterFallback == null ? Visibility.Visible : Visibility.Collapsed;
            if (beforeCached != null && afterCached != null)
                return;
            if (afterFallback == null)
                OnProgress(new FastFlagPreviewProgress(FastFlagPreviewStage.Rendering, null));
            Progress<FastFlagPreviewProgress> progress = new(OnProgress);
            try
            {
                BitmapSource? beforeImage = beforeCached;
                if (beforeImage == null)
                {
                    beforeImage = await Task.Run(() => VoidRenderPreview.RenderAsync(before, progress, CancellationToken.None));
                    if (version != _version)
                        return;
                }
                BeforeImage.Source = beforeImage;
                BitmapSource? afterImage = afterCached;
                if (afterImage == null)
                {
                    afterImage = await Task.Run(() => VoidRenderPreview.RenderAsync(after, progress, CancellationToken.None));
                    if (version != _version)
                        return;
                }
                AfterImage.Source = afterImage;
                StatusPanel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Preview frames unavailable: " + ex.Message);
                if (version != _version)
                    return;
                Ring.Visibility = Visibility.Collapsed;
                StatusText.Text = Strings.Ui_FastFlags_Preview_Failed;
            }
        }

        private void OnProgress(FastFlagPreviewProgress value)
        {
            if (AfterImage.Source != null)
            {
                StatusPanel.Visibility = Visibility.Collapsed;
                return;
            }
            StatusPanel.Visibility = Visibility.Visible;
            Ring.Visibility = Visibility.Visible;
            Ring.IsIndeterminate = value.Percent == null;
            if (value.Percent is double percent)
                Ring.EngAngle = Math.Clamp(percent, 0, 100) * 3.6;
            StatusText.Text = value.Stage switch
            {
                FastFlagPreviewStage.Downloading => value.Percent is double p ? Strings.Ui_FastFlags_Preview_Downloading + " " + (int)p + "%" : Strings.Ui_FastFlags_Preview_Downloading,
                FastFlagPreviewStage.Preparing => Strings.Ui_FastFlags_Preview_Preparing,
                _ => Strings.Ui_FastFlags_Preview_Rendering,
            };
        }
    }
}
