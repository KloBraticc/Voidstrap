using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Voidstrap.Integrations.FastFlagPreview;
using Voidstrap.Models;
using Voidstrap.Resources;

namespace Voidstrap.UI.Elements.Controls
{
    public partial class FastFlagPreviewButton : UserControl
    {
        public static readonly DependencyProperty AspectProperty =
            DependencyProperty.Register(nameof(Aspect), typeof(FastFlagPreviewAspect), typeof(FastFlagPreviewButton));

        private int _version;

        public FastFlagPreviewAspect Aspect
        {
            get => (FastFlagPreviewAspect)GetValue(AspectProperty);
            set => SetValue(AspectProperty, value);
        }

        public FastFlagPreviewButton()
        {
            InitializeComponent();
            if (!RustudioRenderer.IsSupported)
                Visibility = Visibility.Collapsed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            RustudioRenderer.Prewarm(new[] { FastFlagPreviewFrame.Default, FastFlagPreviewFrame.Current(Aspect) }, true);
            if (!RustudioRenderer.LowEnd)
                RustudioRenderer.Prewarm(FastFlagPreviewFrame.Variants(Aspect), false);
        }

        private void OnTipOpened(object sender, RoutedEventArgs e) => LoadFrames();

        private void OnTipClosed(object sender, RoutedEventArgs e) => _version++;

        private async void LoadFrames()
        {
            const string LOG_IDENT = "FastFlagPreviewButton::LoadFrames";
            int version = ++_version;
            FastFlagPreviewFrame before = FastFlagPreviewFrame.Default;
            FastFlagPreviewFrame after = FastFlagPreviewFrame.Current(Aspect);
            BeforeImage.Source = RustudioRenderer.TryGetCached(before);
            AfterImage.Source = RustudioRenderer.TryGetCached(after);
            if (BeforeImage.Source != null && AfterImage.Source != null)
            {
                StatusPanel.Visibility = Visibility.Collapsed;
                return;
            }
            StatusPanel.Visibility = Visibility.Visible;
            OnProgress(new FastFlagPreviewProgress(FastFlagPreviewStage.Rendering, null));
            Progress<FastFlagPreviewProgress> progress = new(OnProgress);
            try
            {
                BitmapSource beforeImage = await Task.Run(() => RustudioRenderer.RenderAsync(before, progress, CancellationToken.None));
                if (version != _version)
                    return;
                BeforeImage.Source = beforeImage;
                BitmapSource afterImage = await Task.Run(() => RustudioRenderer.RenderAsync(after, progress, CancellationToken.None));
                if (version != _version)
                    return;
                AfterImage.Source = afterImage;
                StatusPanel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Preview frames unavailable: " + ex.Message);
                if (version != _version)
                    return;
                Ring.Visibility = Visibility.Collapsed;
                StatusText.Text = Strings.Ui_FastFlags_Preview_Failed;
            }
        }

        private void OnProgress(FastFlagPreviewProgress value)
        {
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
