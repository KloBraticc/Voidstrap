using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private string? _gameBackdropUrl;

    private CancellationTokenSource? _gameBackdropCts;

    internal async void SetGameBackdrop(string? url)
    {
        const string LOG_IDENT = "MainWindow::SetGameBackdrop";

        if (string.IsNullOrWhiteSpace(url))
            url = null;
        if (string.Equals(url, _gameBackdropUrl, StringComparison.Ordinal))
            return;
        _gameBackdropUrl = url;
        _gameBackdropCts?.Cancel();
        _gameBackdropCts?.Dispose();
        _gameBackdropCts = null;
        if (url == null)
        {
            FadeGameBackdrop(0.0);
            return;
        }
        CancellationTokenSource cts = new();
        _gameBackdropCts = cts;
        try
        {
            BitmapSource? bitmap = await AppImage.LoadAsync(url, 1280, cts.Token);
            if (cts.IsCancellationRequested || !string.Equals(url, _gameBackdropUrl, StringComparison.Ordinal))
                return;
            if (bitmap == null)
            {
                FadeGameBackdrop(0.0);
                return;
            }
            GameBackdropImage.Source = bitmap;
            GameBackdropLayer.Visibility = Visibility.Visible;
            GameBackdropLayer.BeginAnimation(OpacityProperty, null);
            GameBackdropLayer.Opacity = 0.0;
            FadeGameBackdrop(1.0);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, ex.Message);
        }
    }

    private void FadeGameBackdrop(double to)
    {
        if (to <= 0.0 && GameBackdropLayer.Visibility != Visibility.Visible)
            return;
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        DoubleAnimation fade = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to > 0 ? 420 : 260)) { EasingFunction = ease };
        if (to <= 0.0)
            fade.Completed += GameBackdropFadeOut_Completed;
        GameBackdropLayer.BeginAnimation(OpacityProperty, fade);
    }

    private void GameBackdropFadeOut_Completed(object? sender, EventArgs e)
    {
        if (_gameBackdropUrl != null)
            return;
        GameBackdropLayer.Visibility = Visibility.Collapsed;
        GameBackdropImage.Source = null;
    }

    private void DisposeGameBackdrop()
    {
        _gameBackdropCts?.Cancel();
        _gameBackdropCts?.Dispose();
        _gameBackdropCts = null;
    }

    private bool _clientBackdropOn;

    internal void SetClientBackdrop(System.Windows.Media.ImageSource? image)
    {
        CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        if (image == null)
        {
            if (!_clientBackdropOn)
                return;
            _clientBackdropOn = false;
            DoubleAnimation fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
            fadeOut.Completed += ClientBackdropFadeOut_Completed;
            ClientBackdropLayer.BeginAnimation(OpacityProperty, fadeOut);
            return;
        }
        bool fresh = !_clientBackdropOn;
        _clientBackdropOn = true;
        ClientBackdropImage.Source = image;
        ClientBackdropLayer.Visibility = Visibility.Visible;
        if (fresh)
            ClientBackdropLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
    }

    internal void ShiftClientBackdrop(double x, double y, int ms)
    {
        QuadraticEase ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        TimeSpan duration = TimeSpan.FromMilliseconds(ms);
        ClientBackdropShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, new DoubleAnimation(x, duration) { EasingFunction = ease });
        ClientBackdropShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(y, duration) { EasingFunction = ease });
    }

    private void ClientBackdropFadeOut_Completed(object? sender, EventArgs e)
    {
        if (_clientBackdropOn)
            return;
        ClientBackdropLayer.Visibility = Visibility.Collapsed;
        ClientBackdropImage.Source = null;
    }
}
