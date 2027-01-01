using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Integrations.Clipper;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

public partial class RecordingPlayer : UserControl
{
    private const int StepMs = 5000;

    private SavedClipInfo? _clip;

    private MediaElement? _video;

    private CancellationTokenSource? _frames;

    private bool _isPlaying;

    private bool _isMovingSeek;

    private bool _isLoadingFrame;

    public RecordingPlayer()
    {
        InitializeComponent();
    }

    public event EventHandler? PositionChanged;

    public long PositionMs => (long)Seek.Value;

    public long DurationMs => (long)Seek.Maximum;

    public bool IsPlaying => _isPlaying;

    public void Open(SavedClipInfo clip, ImageSource? picture)
    {
        Close();
        _clip = clip;
        _frames = new CancellationTokenSource();
        Still.Source = picture;
        MoveSeek(0, clip.DurationMs);
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            _ = ShowFramesAsync();
            return;
        }
        _video = new MediaElement
        {
            Stretch = Stretch.Uniform,
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Manual,
            ScrubbingEnabled = true,
            Volume = Loudness.Value,
            Source = new Uri(clip.FullPath, UriKind.Absolute),
        };
        _video.MediaOpened += OnVideoOpened;
        _video.MediaEnded += OnVideoEnded;
        _video.MediaFailed += OnVideoFailed;
        VideoHost.Content = _video;
        Play();
    }

    public void Close()
    {
        Pause();
        _frames?.Cancel();
        _frames?.Dispose();
        _frames = null;
        _clip = null;
        ProblemText.Visibility = Visibility.Collapsed;
        Still.Source = null;
        CloseVideo();
    }

    private void CloseVideo()
    {
        if (_video == null)
            return;
        _video.MediaOpened -= OnVideoOpened;
        _video.MediaEnded -= OnVideoEnded;
        _video.MediaFailed -= OnVideoFailed;
        _video.Stop();
        _video.Close();
        _video.Source = null;
        VideoHost.Content = null;
        _video = null;
    }

    public void Pause()
    {
        if (!_isPlaying)
            return;
        _isPlaying = false;
        CompositionTarget.Rendering -= OnRendering;
        _video?.Pause();
        ShowPlayState();
    }

    private void Play()
    {
        if (_video == null)
        {
            if (_clip != null)
                Utilities.ShellExecute(_clip.FullPath);
            return;
        }
        if (_isPlaying)
            return;
        if (DurationMs > 0 && PositionMs >= DurationMs - 50)
            _video.Position = TimeSpan.Zero;
        _isPlaying = true;
        _video.Play();
        CompositionTarget.Rendering -= OnRendering;
        CompositionTarget.Rendering += OnRendering;
        ShowPlayState();
    }

    private void ShowPlayState()
    {
        string text = _isPlaying ? Strings.Ui_MusicIsland_Pause : Strings.Ui_Pages_Play;
        PlayButton.Icon = _isPlaying ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        PlayButton.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(PlayButton, text);
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_video != null)
            MoveSeek((long)_video.Position.TotalMilliseconds, DurationMs);
    }

    private void MoveSeek(long position, long duration)
    {
        _isMovingSeek = true;
        Seek.Maximum = Math.Max(1, duration);
        Seek.Value = position;
        _isMovingSeek = false;
        ShowTime();
    }

    private void ShowTime()
    {
        string text = SavedClipInfo.FormatTime(PositionMs) + " / " + SavedClipInfo.FormatTime(DurationMs);
        if (TimeText.Text != text)
            TimeText.Text = text;
        PositionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnVideoOpened(object sender, RoutedEventArgs e)
    {
        if (_video is { NaturalDuration.HasTimeSpan: true } video)
            MoveSeek((long)video.Position.TotalMilliseconds, (long)video.NaturalDuration.TimeSpan.TotalMilliseconds);
        Still.Source = null;
    }

    private void OnVideoEnded(object sender, RoutedEventArgs e)
    {
        Pause();
        MoveSeek(DurationMs, DurationMs);
    }

    private void OnVideoFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        App.Logger.WriteWarning("RecordingPlayer::OnVideoFailed", "The video could not be played here: " + e.ErrorException?.Message);
        Pause();
        CloseVideo();
        ProblemText.Text = Strings.Ui_CouldNotLoadPreview;
        ProblemText.Visibility = Visibility.Visible;
        _ = ShowFramesAsync();
    }

    private void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isMovingSeek || _clip == null)
            return;
        ShowTime();
        if (_video != null)
            _video.Position = TimeSpan.FromMilliseconds(Seek.Value);
        else
            _ = ShowFramesAsync();
    }

    private async Task ShowFramesAsync()
    {
        if (_isLoadingFrame || _frames is not { } frames)
            return;
        _isLoadingFrame = true;
        try
        {
            long shown = -1;
            while (_clip is { } clip && ReferenceEquals(_frames, frames) && shown != PositionMs)
            {
                shown = PositionMs;
                ImageSource? picture = await ClipLibrary.FrameAsync(clip, shown, frames.Token);
                if (picture != null && ReferenceEquals(_clip, clip))
                    Still.Source = picture;
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            _isLoadingFrame = false;
        }
    }

    private void Loudness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_video != null)
            _video.Volume = e.NewValue;
    }

    private void Toggle()
    {
        if (_isPlaying)
            Pause();
        else
            Play();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => Toggle();

    private void Picture_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (_video != null)
            Toggle();
    }

    private void Player_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space:
                Toggle();
                break;
            case Key.Left:
                Seek.Value -= StepMs;
                break;
            case Key.Right:
                Seek.Value += StepMs;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Player_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            Pause();
    }

    private void Player_Unloaded(object sender, RoutedEventArgs e) => Close();
}
