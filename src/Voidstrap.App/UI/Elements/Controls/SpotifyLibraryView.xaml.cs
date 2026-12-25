using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Models.Entities;
using Voidstrap.UI.Elements.Dialogs;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

public partial class SpotifyLibraryView : UserControl
{
    private readonly SpotifyEngine _engine = SpotifyEngine.Shared;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private bool _starting;

    private bool _loadingLibrary;

    private int _retryTicks;

    private List<SpotifyItem> _library = new();

    private bool _shown;

    private bool _desktopMode = Voidstrap.Utility.Platform.UsesLinuxHost && !SpotifyEngine.IsSupported;

    private bool _showTopBarOption = true;

    private string? _nowImage;

    private string? _lastPosition;

    private string? _lastTitle;

    private DateTime _lastMoved;

    private bool _isPlaying;

    private bool _overrideValue;

    private DateTime _overrideUntil;

    private bool _usingDesktopPlayer;

    private void ExpectPlaybackToggle()
    {
        _overrideValue = !_isPlaying;
        _overrideUntil = DateTime.UtcNow.AddSeconds(3);
        _lastMoved = _overrideValue ? DateTime.UtcNow : default;
    }

    private SpotifyItem? _opened;

    private bool _inTrackList;

    public event EventHandler? Failed;

    public event EventHandler<SpotifyState>? StateChanged;

    public event EventHandler? MiniPlayerToggled;

    public Task TogglePlaybackAsync() => PortableOverlay.RunAsync(this, TogglePlaybackCoreAsync);

    private async Task TogglePlaybackCoreAsync()
    {
        if (_desktopMode || _usingDesktopPlayer)
        {
            await SpotifyDesktopSession.ToggleAsync();
            await Task.Delay(250);
            await RefreshStateAsync();
            return;
        }
        ExpectPlaybackToggle();
        await _engine.PressAsync("control-button-playpause");
        await Task.Delay(300);
        await RefreshStateAsync();
    }

    public SpotifyLibraryView()
    {
        InitializeComponent();
    }

    public bool ShowTopBarOption
    {
        set
        {
            _showTopBarOption = value;
            MiniToggle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public Task PreloadAsync() => PortableOverlay.RunAsync(this, PreloadCoreAsync);

    private async Task PreloadCoreAsync()
    {
        if (_desktopMode || Voidstrap.Utility.Platform.IsMacOS)
            return;
        if (_library.Count > 0 || !App.Settings.Prop.SpotifySignedIn)
            return;
        List<SpotifyItem> cached = await Task.Run(SpotifyEngine.ReadCachedLibrary);
        if (_library.Count > 0 || cached.Count == 0)
            return;
        _library = cached;
        if (ItemsList.ItemsSource == null)
            ItemsList.ItemsSource = _library;
        foreach (SpotifyItem item in cached)
        {
            if (string.IsNullOrEmpty(item.Image))
                continue;
            Voidstrap.Utility.DynamicRenderSystem.Prefetch(item.Image, 64);
            Voidstrap.Utility.DynamicRenderSystem.Prefetch(item.Image, 128);
        }
    }

    public Task ShowAsync() => PortableOverlay.RunAsync(this, ShowCoreAsync);

    private async Task ShowCoreAsync()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return;
        if (_desktopMode)
        {
            _shown = true;
            _timer.Interval = TimeSpan.FromSeconds(1);
            MiniToggle.IsChecked = App.Settings.Prop.SpotifyMiniPlayer;
            MiniToggle.Visibility = _showTopBarOption ? Visibility.Visible : Visibility.Collapsed;
            SignInButton.Content = Voidstrap.Resources.Strings.Ui_Mods_View;
            SignInButton.Visibility = Visibility.Visible;
            SearchBox.Visibility = Visibility.Visible;
            LibraryScroll.Visibility = Visibility.Visible;
            PlayerCard.Visibility = Visibility.Visible;
            ItemsList.Visibility = Visibility.Collapsed;
            OpenHeader.Visibility = Visibility.Collapsed;
            Loading.Visibility = Visibility.Collapsed;
            _timer.Tick -= Timer_Tick;
            _timer.Tick += Timer_Tick;
            _timer.Start();
            await RefreshDesktopStateAsync();
            return;
        }
        if (!_shown)
            _engine.AddView();
        _shown = true;
        _timer.Interval = TimeSpan.FromSeconds(1);
        MiniToggle.IsChecked = App.Settings.Prop.SpotifyMiniPlayer;
        ShowSignIn(!App.Settings.Prop.SpotifySignedIn);
        if (_library.Count == 0 && App.Settings.Prop.SpotifySignedIn)
        {
            _library = await Task.Run(SpotifyEngine.ReadCachedLibrary);
            if (ItemsList.ItemsSource == null)
                ItemsList.ItemsSource = _library;
        }
        _timer.Tick -= Timer_Tick;
        _timer.Tick += Timer_Tick;
        _timer.Start();
        if (_engine.IsRunning)
        {
            await RefreshStateAsync();
            return;
        }
        if (_starting)
            return;
        _starting = true;
        Loading.Visibility = Visibility.Visible;
        bool started = await _engine.EnsureStartedAsync();
        _starting = false;
        if (!started)
        {
            Loading.Visibility = Visibility.Collapsed;
            Failed?.Invoke(this, EventArgs.Empty);
            return;
        }
        await LoadLibraryAsync();
    }

    public void Hide()
    {
        if (!_shown)
            return;
        _shown = false;
        if (!_desktopMode)
            _engine.RemoveView();
        _timer.Interval = TimeSpan.FromSeconds(5);
        _ = Task.Run(CollectQuietly);
    }

    private static void CollectQuietly()
    {
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
    }

    public void Shutdown()
    {
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        Hide();
        if (!_desktopMode && !_engine.HasViews)
            _engine.Shutdown();
    }

    public void Detach()
    {
        _timer.Stop();
        _timer.Tick -= Timer_Tick;
        Hide();
    }

    private void ShowSignIn(bool show)
    {
        SignInButton.Content = Voidstrap.Resources.Strings.Accounts_SignInBrowser.Replace("Roblox", "Spotify");
        SignInButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SignOutButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        LibraryScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PlayerCard.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadLibraryAsync()
    {
        const string LOG_IDENT = "SpotifyLibraryView::LoadLibraryAsync";
        if (_loadingLibrary)
            return;
        _loadingLibrary = true;
        int signOutCount = _engine.SignOutCount;
        try
        {
            Loading.Visibility = Visibility.Visible;
            List<SpotifyItem> loaded = await _engine.GetLibraryAsync();
            if (signOutCount != _engine.SignOutCount)
                return;
            if (loaded.Count == 0)
            {
                string diag = await _engine.DiagnosePageAsync();
                App.Logger.WriteLine(LOG_IDENT, "Loaded 0 library items at " + _engine.CurrentSource + " (" + diag + ")");
            }
            else
            {
                App.Logger.WriteLine(LOG_IDENT, "Loaded " + loaded.Count + " library items");
            }
            bool showingLibrary = ItemsList.ItemsSource == null || ReferenceEquals(ItemsList.ItemsSource, _library);
            if (loaded.Count > 0 || _library.Count == 0)
                _library = loaded;
            if (showingLibrary)
                ItemsList.ItemsSource = _library;
            Loading.Visibility = Visibility.Collapsed;
            await RefreshStateAsync();
            List<SpotifyItem> shown = _library;
            List<SpotifyItem> filled = await SpotifyEngine.FillImagesAsync(shown);
            if (signOutCount == _engine.SignOutCount && ReferenceEquals(shown, _library))
            {
                bool showing = ReferenceEquals(ItemsList.ItemsSource, _library);
                _library = filled;
                if (showing)
                    ItemsList.ItemsSource = _library;
                List<SpotifyItem> toSave = _library;
                if (toSave.Count > 0)
                    _ = Task.Run(() => SpotifyEngine.SaveCachedLibrary(toSave));
            }
        }
        finally
        {
            Loading.Visibility = Visibility.Collapsed;
            _loadingLibrary = false;
        }
    }

    private async void Timer_Tick(object? sender, EventArgs e) =>
        await PortableOverlay.RunAsync(this, RefreshOnTickAsync);

    private async Task RefreshOnTickAsync()
    {
        if (_shown)
        {
            await RefreshStateAsync();
            if (App.Settings.Prop.SpotifySignedIn && _library.Count == 0 && !_loadingLibrary && !_starting && _engine.IsRunning && ++_retryTicks >= 10)
            {
                _retryTicks = 0;
                await LoadLibraryAsync();
            }
            return;
        }
        await RefreshStateAsync();
        if (!_engine.IsRunning)
        {
            _timer.Stop();
            _timer.Tick -= Timer_Tick;
            _ = Task.Run(CollectQuietly);
            StateChanged?.Invoke(this, new SpotifyState(App.Settings.Prop.SpotifySignedIn, "", "", null, false, "", "", 0, 0, false, "false", false));
        }
    }

    private async Task RefreshStateAsync()
    {
        if (_desktopMode)
        {
            await RefreshDesktopStateAsync();
            return;
        }
        SpotifyState? state = await _engine.GetStateAsync();
        if (state != null)
        {
            ShowSignIn(!state.SignedIn);
            if (App.Settings.Prop.SpotifySignedIn != state.SignedIn)
            {
                App.Settings.Prop.SpotifySignedIn = state.SignedIn;
                if (!state.SignedIn)
                    SpotifyEngine.SaveCachedLibrary(null);
                App.Settings.Save();
            }
            if (!state.SignedIn && _library.Count > 0)
                ClearLibrary();
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost && (state == null || (string.IsNullOrEmpty(state.Title) && !state.Playing && !_engine.IsPlayingAudio)))
        {
            SpotifyDesktopTrack? desktop = await SpotifyDesktopSession.ReadAsync(_usingDesktopPlayer ? _lastTitle : null);
            if (desktop != null)
            {
                _usingDesktopPlayer = true;
                ApplyDesktopTrack(desktop);
                double progress = desktop.Duration > TimeSpan.Zero ? Math.Clamp(desktop.Position.TotalSeconds / desktop.Duration.TotalSeconds, 0, 1) : 0;
                string repeat = desktop.LoopStatus == "Track" ? "mixed" : desktop.LoopStatus == "None" ? "false" : "true";
                StateChanged?.Invoke(this, new SpotifyState(
                    state?.SignedIn ?? App.Settings.Prop.SpotifySignedIn,
                    desktop.Title,
                    desktop.Artist,
                    null,
                    desktop.Playing,
                    FormatTime(desktop.Position),
                    FormatTime(desktop.Duration),
                    progress,
                    Math.Clamp(desktop.Volume, 0, 1),
                    desktop.Shuffle,
                    repeat,
                    false
                ));
                return;
            }
        }
        if (_usingDesktopPlayer)
        {
            _usingDesktopPlayer = false;
            SetTransportControlsEnabled(true);
        }
        if (state == null)
        {
            ApplyCurrentTrackState(null, false);
            return;
        }
        DateTime now = DateTime.UtcNow;
        if (state.Position != _lastPosition)
        {
            if (_lastPosition != null && state.Title == _lastTitle)
                _lastMoved = now;
            _lastPosition = state.Position;
            _lastTitle = state.Title;
        }
        TimeSpan moveWindow = _shown ? TimeSpan.FromSeconds(2.5) : TimeSpan.FromSeconds(11);
        _isPlaying = now < _overrideUntil ? _overrideValue : state.Playing || now - _lastMoved < moveWindow;
        state = state with { Playing = _isPlaying };
        ApplyCurrentTrackState(state.Title, state.Playing);
        StateChanged?.Invoke(this, state);
        NowTitle.Text = IsPlaceholderTitle(state.Title) ? string.Empty : state.Title;
        NowArtist.Text = state.Artist;
        PositionText.Text = state.Position;
        DurationText.Text = state.Duration;
        if (!SeekSlider.IsMouseCaptureWithin)
            SeekSlider.Value = state.Progress;
        if (!VolumeSlider.IsMouseCaptureWithin)
            VolumeSlider.Value = state.Volume;
        ShuffleButton.Appearance = state.Shuffle ? Wpf.Ui.Common.ControlAppearance.Primary : Wpf.Ui.Common.ControlAppearance.Transparent;
        RepeatButton.Appearance = state.Repeat == "false" ? Wpf.Ui.Common.ControlAppearance.Transparent : Wpf.Ui.Common.ControlAppearance.Primary;
        RepeatButton.Icon = state.Repeat == "mixed" ? SymbolRegular.ArrowRepeat124 : SymbolRegular.ArrowRepeatAll24;
        LikeButton.Appearance = state.Liked ? Wpf.Ui.Common.ControlAppearance.Primary : Wpf.Ui.Common.ControlAppearance.Transparent;
        PlayPause.Icon = state.Playing ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        if (state.Image != _nowImage)
        {
            _nowImage = state.Image;
            string? imageUrl = state.Image;
            BitmapSource? image =
                Uri.TryCreate(imageUrl, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
                    ? await Voidstrap.Utility.DynamicRenderSystem.LoadWebImageAsync(uri.AbsoluteUri, 160)
                    : null;
            if (_nowImage == imageUrl)
                NowImage.Source = image;
        }
    }

    private void ApplyCurrentTrackState(string? title, bool isPlaying)
    {
        if (ItemsList.ItemsSource is not IEnumerable<SpotifyItem> source)
            return;
        List<SpotifyItem> items = source.ToList();
        bool changed = false;
        for (int index = 0; index < items.Count; index++)
        {
            SpotifyItem item = items[index];
            bool isTrack = item.Href.StartsWith("/track/", StringComparison.OrdinalIgnoreCase);
            bool isCurrent = isTrack && !IsPlaceholderTitle(title) && string.Equals(item.Name.Trim(), title!.Trim(), StringComparison.OrdinalIgnoreCase);
            if (isCurrent != item.IsCurrent || (isCurrent && isPlaying != item.IsPlaying))
            {
                items[index] = item with { IsCurrent = isCurrent, IsPlaying = isCurrent && isPlaying };
                changed = true;
            }
        }
        if (!changed)
            return;
        bool isLibrary = ReferenceEquals(ItemsList.ItemsSource, _library);
        ItemsList.ItemsSource = items;
        if (isLibrary)
            _library = items;
    }

    private void SetTransportControlsEnabled(bool enabled)
    {
        PlayPause.IsEnabled = enabled;
        PreviousButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        ShuffleButton.IsEnabled = enabled;
        RepeatButton.IsEnabled = enabled;
        SeekSlider.IsEnabled = enabled;
        VolumeSlider.IsEnabled = enabled;
    }

    private void ApplyDesktopTrack(SpotifyDesktopTrack track)
    {
        _lastTitle = IsPlaceholderTitle(track.Title) ? null : track.Title;
        _isPlaying = track.Playing;
        ApplyCurrentTrackState(track.Title, track.Playing);
        NowTitle.Text = _lastTitle ?? string.Empty;
        NowArtist.Text = track.Artist;
        PositionText.Text = FormatTime(track.Position);
        DurationText.Text = FormatTime(track.Duration);
        PlayPause.Icon = track.Playing ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        PlayPause.IsEnabled = track.CanControl;
        PreviousButton.IsEnabled = track.CanControl && track.CanGoPrevious;
        NextButton.IsEnabled = track.CanControl && track.CanGoNext;
        ShuffleButton.IsEnabled = track.CanSetShuffle;
        RepeatButton.IsEnabled = track.CanSetLoopStatus;
        SeekSlider.IsEnabled = track.CanSeek && track.Duration > TimeSpan.Zero;
        VolumeSlider.IsEnabled = track.CanSetVolume;
        if (!SeekSlider.IsMouseCaptureWithin)
            SeekSlider.Value = track.Duration > TimeSpan.Zero ? Math.Clamp(track.Position.TotalSeconds / track.Duration.TotalSeconds, 0, 1) : 0;
        if (!VolumeSlider.IsMouseCaptureWithin)
            VolumeSlider.Value = Math.Clamp(track.Volume, 0, 1);
        ShuffleButton.Appearance = track.Shuffle ? Wpf.Ui.Common.ControlAppearance.Primary : Wpf.Ui.Common.ControlAppearance.Transparent;
        RepeatButton.Appearance = track.LoopStatus == "None" ? Wpf.Ui.Common.ControlAppearance.Transparent : Wpf.Ui.Common.ControlAppearance.Primary;
        RepeatButton.Icon = track.LoopStatus == "Track" ? SymbolRegular.ArrowRepeat124 : SymbolRegular.ArrowRepeatAll24;
        if (track.Cover != null)
        {
            _nowImage = null;
            NowImage.Source = LoadSpotifyCover(track.Cover);
        }
        else if (_lastTitle == null)
        {
            _nowImage = null;
            NowImage.Source = null;
        }
    }

    private async Task RefreshDesktopStateAsync()
    {
        SpotifyDesktopTrack? track = await SpotifyDesktopSession.ReadAsync(_lastTitle);
        if (track == null)
        {
            _lastTitle = null;
            _isPlaying = false;
            ApplyCurrentTrackState(null, false);
            NowTitle.Text = string.Empty;
            NowArtist.Text = string.Empty;
            PositionText.Text = string.Empty;
            DurationText.Text = string.Empty;
            NowImage.Source = null;
            PlayPause.Icon = SymbolRegular.Play24;
            SetTransportControlsEnabled(false);
            return;
        }

        ApplyDesktopTrack(track);
    }

    private static bool IsPlaceholderTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return true;
        foreach (char c in title.Trim())
        {
            if (c is not ('-' or '–' or '—' or '―' or '.'))
                return false;
        }
        return true;
    }

    private static string FormatTime(TimeSpan value) =>
        value < TimeSpan.Zero ? "" : value.ToString(value.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");

    private static BitmapSource? LoadSpotifyCover(byte[] bytes) => SpotifyCovers.Decode(bytes, 160);

    private async void SignIn_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, SignInAsync);

    private async Task SignInAsync()
    {
        if (_desktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/");
            return;
        }
        SpotifySignInDialog dialog = new();
        if (dialog.ShowOwnedDialog() != true)
            return;
        if (_engine.IsRunning)
            _engine.Reload();
        else
            await _engine.EnsureStartedAsync();
        await Task.Delay(1500);
        await LoadLibraryAsync();
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, SignOutAsync);

    private async Task SignOutAsync()
    {
        SignOutButton.IsEnabled = false;
        Loading.Visibility = Visibility.Visible;
        try
        {
            if (await _engine.SignOutAsync())
            {
                ClearLibrary();
                ShowSignIn(true);
            }
        }
        finally
        {
            Loading.Visibility = Visibility.Collapsed;
            SignOutButton.IsEnabled = true;
        }
        await RefreshStateAsync();
    }

    private void ClearLibrary()
    {
        _library = new List<SpotifyItem>();
        SearchBox.Text = string.Empty;
        ShowLibrary();
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e) =>
        await PortableOverlay.RunAsync(this, () => SearchAsync(e));

    private async Task SearchAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text))
            return;
        if (_desktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/search/" + Uri.EscapeDataString(SearchBox.Text.Trim()));
            return;
        }
        Loading.Visibility = Visibility.Visible;
        _inTrackList = false;
        OpenHeader.Visibility = Visibility.Collapsed;
        ItemsList.ItemsSource = await _engine.SearchAsync(SearchBox.Text.Trim());
        Loading.Visibility = Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SearchBox.Text))
            ItemsList.ItemsSource = _library;
    }

    private async Task<bool> TryOpenOnDesktopAsync(string? href)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || _engine.IsPlayingAudio)
            return false;
        if (SpotifyDesktopSession.ToSpotifyUri(href) is not { } spotifyUri)
            return false;
        if (!await SpotifyDesktopSession.OpenUriAsync(spotifyUri))
        {
            if (!await _engine.MissingEncryptedMediaAsync())
                return false;
            App.Logger.WriteLine("SpotifyLibraryView", "WebKit lacks encrypted media support. Opening the selection in the desktop player.");
            return Voidstrap.Utility.PlatformShell.TryOpenUrl(spotifyUri);
        }
        await Task.Delay(300);
        await RefreshStateAsync();
        return true;
    }

    private async void Item_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, () => OpenItemAsync(sender));

    private async Task OpenItemAsync(object sender)
    {
        if (sender is not FrameworkElement { Tag: SpotifyItem item })
            return;
        if (_inTrackList)
        {
            if (!await TryOpenOnDesktopAsync(item.Href))
                await _engine.PlayRowAsync(item);
        }
        else if (item.Href.StartsWith("/track/", StringComparison.Ordinal))
        {
            if (!await TryOpenOnDesktopAsync(item.Href))
                await _engine.PlayAsync(item);
        }
        else
        {
            _opened = item;
            string? albumCover = item.Href.StartsWith("/album/", StringComparison.Ordinal) ? item.Image : null;
            await ShowTracksAsync(item.Name, _engine.OpenAsync(item.Href), true, albumCover);
        }
    }

    private async Task ShowTracksAsync(string title, Task<List<SpotifyItem>> loading, bool canPlayAll, string? fallbackCover = null)
    {
        OpenTitle.Text = title;
        OpenHeader.Visibility = Visibility.Visible;
        PlayAllButton.Visibility = canPlayAll ? Visibility.Visible : Visibility.Collapsed;
        ItemsList.ItemsSource = null;
        Loading.Visibility = Visibility.Visible;
        List<SpotifyItem> tracks = await loading;
        if (!string.IsNullOrEmpty(fallbackCover))
            tracks = tracks.Select(track => string.IsNullOrEmpty(track.Image) ? track with { Image = fallbackCover } : track).ToList();
        ItemsList.ItemsSource = tracks;
        ApplyCurrentTrackState(_lastTitle, _isPlaying);
        Loading.Visibility = Visibility.Collapsed;
        _inTrackList = true;
        if (!tracks.Any(static track => string.IsNullOrEmpty(track.Image)))
            return;
        List<SpotifyItem> filled = await SpotifyEngine.FillImagesAsync(tracks);
        if (ItemsList.ItemsSource is IEnumerable<SpotifyItem> shown
            && shown.Select(static item => item.Href).SequenceEqual(tracks.Select(static item => item.Href)))
        {
            ItemsList.ItemsSource = filled;
            ApplyCurrentTrackState(_lastTitle, _isPlaying);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowLibrary();

    private void ShowLibrary()
    {
        _inTrackList = false;
        _opened = null;
        OpenHeader.Visibility = Visibility.Collapsed;
        ItemsList.ItemsSource = _library;
    }

    private async void PlayAll_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, PlayAllAsync);

    private async Task PlayAllAsync()
    {
        if (_opened == null)
            return;
        if (!await TryOpenOnDesktopAsync(_opened.Href))
            await _engine.PlayAsync(_opened);
    }

    private async void Queue_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, QueueAsync);

    private async Task QueueAsync()
    {
        if (_desktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/queue");
            return;
        }
        _opened = null;
        await ShowTracksAsync(Voidstrap.Resources.Strings.Ui_Spotify_Queue, _engine.GetQueueAsync(), false);
    }

    private void MiniToggle_Click(object sender, RoutedEventArgs e)
    {
        App.Settings.Prop.SpotifyMiniPlayer = MiniToggle.IsChecked == true;
        App.Settings.Save();
        MiniPlayerToggled?.Invoke(this, EventArgs.Empty);
    }

    private async void SeekSlider_MouseUp(object sender, MouseButtonEventArgs e) =>
        await PortableOverlay.RunAsync(this, SeekSliderAsync);

    private async Task SeekSliderAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (_desktopMode || _usingDesktopPlayer)
        {
            SpotifyDesktopTrack? track = await SpotifyDesktopSession.ReadAsync(_lastTitle);
            if (track != null)
                await SpotifyDesktopSession.SeekAsync(SeekSlider.Value, track.Duration);
            return;
        }
        await _engine.SeekAsync(SeekSlider.Value);
    }

    private async void VolumeSlider_MouseUp(object sender, MouseButtonEventArgs e) =>
        await PortableOverlay.RunAsync(this, VolumeSliderAsync);

    private async Task VolumeSliderAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (_desktopMode || _usingDesktopPlayer)
        {
            await SpotifyDesktopSession.SetVolumeAsync(VolumeSlider.Value);
            return;
        }
        await _engine.SetVolumeAsync(VolumeSlider.Value);
    }

    private async void Shuffle_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, ShuffleAsync);

    private async Task ShuffleAsync()
    {
        if (_desktopMode || _usingDesktopPlayer)
        {
            await SpotifyDesktopSession.ToggleShuffleAsync();
            await RefreshStateAsync();
            return;
        }
        await _engine.ToggleShuffleAsync();
        await Task.Delay(300);
        await RefreshStateAsync();
    }

    private async void Like_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, LikeAsync);

    private async Task LikeAsync()
    {
        if (_desktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/collection/tracks");
            return;
        }
        await _engine.ToggleLikeAsync();
        await Task.Delay(300);
        await RefreshStateAsync();
    }

    private async void Control_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, () => PressControlAsync(sender));

    private async Task PressControlAsync(object sender)
    {
        if (sender is FrameworkElement { Tag: string control })
        {
            if (_desktopMode || _usingDesktopPlayer)
            {
                switch (control)
                {
                    case "control-button-playpause":
                        await SpotifyDesktopSession.ToggleAsync();
                        break;
                    case "control-button-skip-back":
                        await SpotifyDesktopSession.SkipAsync(false);
                        break;
                    case "control-button-skip-forward":
                        await SpotifyDesktopSession.SkipAsync(true);
                        break;
                    case "control-button-repeat":
                        await SpotifyDesktopSession.ToggleRepeatAsync();
                        break;
                }
                await Task.Delay(250);
                await RefreshStateAsync();
                return;
            }
            if (control == "control-button-playpause")
                ExpectPlaybackToggle();
            await _engine.PressAsync(control);
            await Task.Delay(300);
            await RefreshStateAsync();
        }
    }
}
