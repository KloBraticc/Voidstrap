using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.UI.Elements.Controls;

public sealed class MediaView : ContentControl
{
    private const int DecodeWidth = 960;
    private const int DecodeHeight = 540;

    public static readonly DependencyProperty SourcePathProperty = DependencyProperty.Register(
        nameof(SourcePath),
        typeof(string),
        typeof(MediaView),
        new PropertyMetadata(string.Empty, OnSourcePathChanged)
    );

    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private HomepageBackgroundMedia? _media;
    private MediaElement? _video;
    private Image? _image;
    private WriteableBitmap? _bitmap;
    private long _version;

    public MediaView()
    {
        IsHitTestVisible = false;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public string SourcePath
    {
        get => (string)GetValue(SourcePathProperty);
        set => SetValue(SourcePathProperty, value);
    }

    private static void OnSourcePathChanged(DependencyObject view, DependencyPropertyChangedEventArgs e) => ((MediaView)view).Restart();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        IsVisibleChanged -= OnIsVisibleChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        Restart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _timer.Tick -= OnTick;
        IsVisibleChanged -= OnIsVisibleChanged;
        Stop();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Restart();

    private void Restart()
    {
        Stop();
        string path = SourcePath;
        if (!IsLoaded || !IsVisible || string.IsNullOrWhiteSpace(path))
            return;
        if (!File.Exists(path))
            ShowMessage(Strings.HomepageMedia_Preview_FileMissing);
        else if (Voidstrap.Utility.Platform.IsWindows && OverlaySettings.IsHomepageVideo(path))
            PlayVideo(path);
        else
        {
            _version = 0;
            _media = new HomepageBackgroundMedia(path, DecodeWidth, DecodeHeight);
            _timer.Start();
        }
    }

    private void Stop()
    {
        _timer.Stop();
        _media?.Dispose();
        _media = null;
        _bitmap = null;
        _image = null;
        if (_video != null)
        {
            _video.MediaEnded -= OnVideoEnded;
            _video.MediaFailed -= OnVideoFailed;
            _video.Close();
            _video = null;
        }
        Content = null;
    }

    private void PlayVideo(string path)
    {
        _video = new MediaElement
        {
            Stretch = Stretch.UniformToFill,
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            IsMuted = true,
            Source = new Uri(path, UriKind.Absolute),
        };
        _video.MediaEnded += OnVideoEnded;
        _video.MediaFailed += OnVideoFailed;
        Content = _video;
        _video.Play();
    }

    private void OnVideoEnded(object sender, RoutedEventArgs e)
    {
        if (_video == null)
            return;
        _video.Position = TimeSpan.Zero;
        _video.Play();
    }

    private void OnVideoFailed(object? sender, ExceptionRoutedEventArgs e) => Fail(e.ErrorException.Message);

    private void OnTick(object? sender, EventArgs e)
    {
        if (_media is not { } media)
            return;
        try
        {
            media.TryReadFrame(_version, ShowFrame);
            if (media.Failure is { } failure)
                Fail(failure);
            else if (_bitmap != null && !media.IsAnimated && media.IsFinished)
                FinishMedia();
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    private void ShowFrame(byte[] pixels, int width, int height, long version)
    {
        _version = version;
        if (_bitmap == null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _image ??= new Image { Stretch = Stretch.UniformToFill };
            _image.Source = _bitmap;
            Content = _image;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
    }

    private void FinishMedia()
    {
        _timer.Stop();
        _media?.Dispose();
        _media = null;
    }

    private void Fail(string reason)
    {
        App.Logger.WriteWarning("MediaView::Fail", "The media could not be shown: " + reason);
        Stop();
        ShowMessage(Strings.HomepageMedia_Preview_DecodeError);
    }

    private void ShowMessage(string message)
    {
        TextBlock text = new()
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10),
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Content = text;
    }
}
