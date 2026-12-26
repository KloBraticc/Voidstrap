using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Dialogs;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Controls;

public partial class SpotifyLibraryView : UserControl
{
    private const int RestartTicks = 30;

    private const int LibraryRetryTicks = 10;

    private const int PrefetchedCovers = 24;

    private static readonly TimeSpan LibraryAge = TimeSpan.FromMinutes(5);

    private readonly SpotifyEngine _engine = SpotifyEngine.Shared;

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private readonly ObservableCollection<SpotifyItem> _rows = [];

    private List<SpotifyItem> _library = [];

    private List<SpotifyItem>? _results;

    private SpotifyItem? _opened;

    private string? _openHref;

    private int _request;

    private int _busy;

    private DateTime _libraryAt;

    private bool _starting;

    private bool _loadingLibrary;

    private bool _ticking;

    private int _quietTicks;

    private bool _shown;

    private bool? _usesDesktopApp;

    private bool _showTopBarOption = true;

    private string? _nowImage;

    private string? _lastPosition;

    private string? _lastTitle;

    private string _currentHref = string.Empty;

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

    private bool DesktopMode => _usesDesktopApp ??= Voidstrap.Utility.Platform.UsesLinuxHost && !SpotifyEngine.IsSupported;

    public event EventHandler? Failed;

    public event EventHandler<SpotifyState>? StateChanged;

    public event EventHandler? MiniPlayerToggled;

    public Task TogglePlaybackAsync() => PortableOverlay.RunAsync(this, TogglePlaybackCoreAsync);

    private async Task TogglePlaybackCoreAsync()
    {
        if (DesktopMode || _usingDesktopPlayer)
        {
            await SpotifyDesktopSession.ToggleAsync();
            await Task.Delay(250);
            await RefreshStateAsync();
            return;
        }
        await PressAsync("control-button-playpause");
    }

    private async Task PressAsync(string control)
    {
        if (control == "control-button-playpause")
            ExpectPlaybackToggle();
        await _engine.PressAsync(control);
        await RefreshSoonAsync();
    }

    private async Task RefreshSoonAsync()
    {
        await RefreshStateAsync();
        await Task.Delay(300);
        await RefreshStateAsync();
    }

    public SpotifyLibraryView()
    {
        InitializeComponent();
        ItemsList.ItemsSource = _rows;
    }

    public bool ShowTopBarOption
    {
        set
        {
            _showTopBarOption = value;
            MiniToggle.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void UseWideLayout()
    {
        TrackColumn.Width = new GridLength(1, GridUnitType.Star);
        TransportColumn.Width = new GridLength(1.6, GridUnitType.Star);
        ExtrasColumn.Width = new GridLength(1, GridUnitType.Star);
        Grid.SetRowSpan(TrackInfo, 2);
        Extras.Children.Remove(ShuffleButton);
        Extras.Children.Remove(RepeatButton);
        Transport.Children.Insert(0, ShuffleButton);
        Transport.Children.Add(RepeatButton);
        Grid.SetColumn(SeekRow, 1);
        Grid.SetColumnSpan(SeekRow, 1);
        Grid.SetRow(Extras, 0);
        Grid.SetColumn(Extras, 2);
        Extras.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(VolumeArea, 1);
        Grid.SetColumn(VolumeArea, 2);
        Grid.SetColumnSpan(VolumeArea, 1);
    }

    private static void Highlight(Wpf.Ui.Controls.Button button, bool active)
    {
        if (active)
            button.SetResourceReference(Wpf.Ui.Controls.Button.IconForegroundProperty, "SystemAccentColorPrimaryBrush");
        else
            button.ClearValue(Wpf.Ui.Controls.Button.IconForegroundProperty);
        button.IconFilled = active;
    }

    public Task PreloadAsync() => PortableOverlay.RunAsync(this, PreloadCoreAsync);

    private async Task PreloadCoreAsync()
    {
        if (_library.Count > 0 || !App.Settings.Prop.SpotifySignedIn || Voidstrap.Utility.Platform.IsMacOS || DesktopMode)
            return;
        List<SpotifyItem> cached = await Task.Run(SpotifyEngine.ReadCachedLibrary);
        if (_library.Count > 0 || cached.Count == 0)
            return;
        SetLibrary(cached);
        foreach (SpotifyItem item in cached.Take(PrefetchedCovers))
        {
            if (string.IsNullOrEmpty(item.Image))
                continue;
            DynamicRenderSystem.Prefetch(item.Image, 64);
            DynamicRenderSystem.Prefetch(item.Image, 128);
        }
    }

    public Task ShowAsync() => PortableOverlay.RunAsync(this, ShowCoreAsync);

    private async Task ShowCoreAsync()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return;
        if (DesktopMode)
        {
            _shown = true;
            _timer.Interval = TimeSpan.FromSeconds(1);
            MiniToggle.IsChecked = App.Settings.Prop.SpotifyMiniPlayer;
            MiniToggle.Visibility = _showTopBarOption ? Visibility.Visible : Visibility.Collapsed;
            SignInButton.Content = Voidstrap.Resources.Strings.Ui_Mods_View;
            SignInArea.Visibility = Visibility.Visible;
            SearchBox.Visibility = Visibility.Visible;
            ListArea.Visibility = Visibility.Visible;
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
            List<SpotifyItem> cached = await Task.Run(SpotifyEngine.ReadCachedLibrary);
            if (_library.Count == 0)
                SetLibrary(cached);
        }
        _timer.Tick -= Timer_Tick;
        _timer.Tick += Timer_Tick;
        _timer.Start();
        if (!await OpenPlayerAsync() && _shown)
            Failed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<bool> OpenPlayerAsync()
    {
        if (_starting)
            return true;
        _starting = true;
        try
        {
            if (!await WithLoadingAsync(_engine.EnsureStartedAsync()) && !await WithLoadingAsync(_engine.EnsureStartedAsync()))
                return false;
        }
        finally
        {
            _starting = false;
        }
        await RefreshStateAsync();
        if (DateTime.UtcNow - _libraryAt > LibraryAge)
            await LoadLibraryAsync();
        return true;
    }

    private async Task WithLoadingAsync(Task work)
    {
        _busy++;
        Loading.Visibility = Visibility.Visible;
        try
        {
            await work;
        }
        finally
        {
            if (--_busy == 0)
                Loading.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<T> WithLoadingAsync<T>(Task<T> work)
    {
        await WithLoadingAsync((Task)work);
        return await work;
    }

    public void Hide()
    {
        if (!_shown)
            return;
        _shown = false;
        if (!DesktopMode)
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
        if (!_engine.HasViews)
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
        SignInArea.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SignOutButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        ListArea.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        PlayerCard.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadLibraryAsync()
    {
        const string LOG_IDENT = "SpotifyLibraryView::LoadLibraryAsync";
        if (_loadingLibrary)
            return;
        _loadingLibrary = true;
        int signOutCount = _engine.SignOutCount;
        List<SpotifyItem>? loaded;
        try
        {
            loaded = await WithLoadingAsync(_engine.GetLibraryAsync());
        }
        finally
        {
            _loadingLibrary = false;
        }
        if (signOutCount != _engine.SignOutCount)
            return;
        App.Logger.WriteLine(LOG_IDENT, loaded is { Count: > 0 } ? $"Loaded {loaded.Count} library items" : $"Loaded no library items at {_engine.CurrentSource} ({await _engine.DiagnosePageAsync()})");
        await RefreshStateAsync();
        if (loaded == null || !App.Settings.Prop.SpotifySignedIn)
            return;
        _libraryAt = DateTime.UtcNow;
        if (loaded.Count == 0)
            return;
        SetLibrary(loaded);
        List<SpotifyItem> filled = await SpotifyEngine.FillImagesAsync(loaded);
        if (!ReferenceEquals(_library, loaded))
            return;
        SetLibrary(filled);
        await Task.Run(() => SpotifyEngine.SaveCachedLibrary(filled));
    }

    private void SetLibrary(List<SpotifyItem> items)
    {
        _library = items;
        if (ShowingLibrary)
            ShowRows(items);
    }

    private bool ShowingLibrary => _openHref == null && _results == null;

    private int BeginList(string? title = null, string? href = null, SpotifyItem? opened = null)
    {
        _openHref = href;
        _opened = opened;
        OpenTitle.Text = title ?? string.Empty;
        OpenHeader.Visibility = title == null ? Visibility.Collapsed : Visibility.Visible;
        PlayAllButton.Visibility = opened == null ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        _rows.Clear();
        (ItemsList.Template.FindName("ListScroll", ItemsList) as ScrollViewer)?.ScrollToTop();
        return ++_request;
    }

    private void ShowRows(List<SpotifyItem> items)
    {
        for (int index = 0; index < items.Count; index++)
        {
            SpotifyItem row = Mark(items[index]);
            if (index >= _rows.Count)
                _rows.Add(row);
            else if (_rows[index] != row)
                _rows[index] = row;
        }
        while (_rows.Count > items.Count)
            _rows.RemoveAt(_rows.Count - 1);
        EmptyText.Visibility = _rows.Count == 0 && !ShowingLibrary ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsSong(SpotifyItem item) =>
        item.Href.StartsWith("/track/", StringComparison.Ordinal) || item.Href.StartsWith("/episode/", StringComparison.Ordinal);

    private bool IsCurrentSong(SpotifyItem item)
    {
        if (!IsSong(item))
            return false;
        return _currentHref.Length > 0
            ? string.Equals(item.Href, _currentHref, StringComparison.Ordinal)
            : !IsPlaceholderTitle(_lastTitle) && string.Equals(item.Name.Trim(), _lastTitle!.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private SpotifyItem Mark(SpotifyItem item)
    {
        bool current = IsCurrentSong(item);
        bool playing = current && _isPlaying;
        return item.IsCurrent == current && item.IsPlaying == playing ? item : item with { IsCurrent = current, IsPlaying = playing };
    }

    private void MarkRows()
    {
        for (int index = 0; index < _rows.Count; index++)
        {
            SpotifyItem row = Mark(_rows[index]);
            if (!ReferenceEquals(row, _rows[index]))
                _rows[index] = row;
        }
    }

    private async void Timer_Tick(object? sender, EventArgs e) =>
        await PortableOverlay.RunAsync(this, RefreshOnTickAsync);

    private async Task RefreshOnTickAsync()
    {
        if (_ticking)
            return;
        _ticking = true;
        try
        {
            await RefreshStateAsync();
            if (_shown && !DesktopMode)
            {
                if (_openHref == SpotifyEngine.QueuePath)
                    await LoadQueueAsync(_request);
                await KeepRunningAsync();
            }
            else if (!_shown && !_engine.IsRunning)
            {
                _timer.Stop();
                _timer.Tick -= Timer_Tick;
                _ = Task.Run(CollectQuietly);
                StateChanged?.Invoke(this, new SpotifyState(App.Settings.Prop.SpotifySignedIn, "", "", null, false, "", "", 0, 0, false, "false", false));
            }
        }
        finally
        {
            _ticking = false;
        }
    }

    private async Task KeepRunningAsync()
    {
        bool complete = _engine.IsRunning && _libraryAt != default;
        if (complete || _starting || _loadingLibrary || !App.Settings.Prop.SpotifySignedIn)
        {
            _quietTicks = 0;
            return;
        }
        if (++_quietTicks < (_engine.IsRunning ? LibraryRetryTicks : RestartTicks))
            return;
        _quietTicks = 0;
        await OpenPlayerAsync();
    }

    private async Task RefreshStateAsync()
    {
        if (DesktopMode)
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
            if (_engine.IsRunning || !_isPlaying)
                return;
            _isPlaying = false;
            MarkRows();
            PlayPause.Icon = SymbolRegular.Play24;
            return;
        }
        DateTime now = DateTime.UtcNow;
        if (state.Position != _lastPosition)
        {
            if (_lastPosition != null && state.Title == _lastTitle)
                _lastMoved = now;
            _lastPosition = state.Position;
        }
        _lastTitle = state.Title;
        _currentHref = state.Href;
        TimeSpan moveWindow = _shown ? TimeSpan.FromSeconds(2.5) : TimeSpan.FromSeconds(11);
        _isPlaying = state.Exact ? state.Playing : now < _overrideUntil ? _overrideValue : state.Playing || now - _lastMoved < moveWindow;
        state = state with { Playing = _isPlaying };
        MarkRows();
        StateChanged?.Invoke(this, state);
        NowTitle.Text = IsPlaceholderTitle(state.Title) ? string.Empty : state.Title;
        NowArtist.Text = state.Artist;
        PositionText.Text = state.Position;
        DurationText.Text = state.Duration;
        if (!SeekSlider.IsMouseCaptureWithin)
            SeekSlider.Value = state.Progress;
        if (!VolumeSlider.IsMouseCaptureWithin)
            VolumeSlider.Value = state.Volume;
        Highlight(ShuffleButton, state.Shuffle);
        Highlight(RepeatButton, state.Repeat != "false");
        RepeatButton.Icon = state.Repeat == "mixed" ? SymbolRegular.ArrowRepeat124 : SymbolRegular.ArrowRepeatAll24;
        Highlight(LikeButton, state.Liked);
        PlayPause.Icon = state.Playing ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        if (state.Image != _nowImage)
        {
            _nowImage = state.Image;
            _ = ShowCoverAsync(state.Image);
        }
    }

    private async Task ShowCoverAsync(string? url)
    {
        BitmapSource? image =
            Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
                ? await DynamicRenderSystem.LoadWebImageAsync(uri.AbsoluteUri, 160)
                : null;
        if (_nowImage == url)
            NowImage.Source = image;
    }

    private void SetTransportControlsEnabled(bool enabled)
    {
        PlayPause.IsEnabled = enabled;
        PreviousButton.IsEnabled = enabled;
        NextButton.IsEnabled = enabled;
        ShuffleButton.IsEnabled = enabled;
        RepeatButton.IsEnabled = enabled;
        LikeButton.IsEnabled = enabled || DesktopMode;
        SeekSlider.IsEnabled = enabled;
        VolumeSlider.IsEnabled = enabled;
    }

    private void ApplyDesktopTrack(SpotifyDesktopTrack track)
    {
        _lastTitle = IsPlaceholderTitle(track.Title) ? null : track.Title;
        _currentHref = string.Empty;
        _isPlaying = track.Playing;
        MarkRows();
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
        LikeButton.IsEnabled = DesktopMode;
        SeekSlider.IsEnabled = track.CanSeek && track.Duration > TimeSpan.Zero;
        VolumeSlider.IsEnabled = track.CanSetVolume;
        if (!SeekSlider.IsMouseCaptureWithin)
            SeekSlider.Value = track.Duration > TimeSpan.Zero ? Math.Clamp(track.Position.TotalSeconds / track.Duration.TotalSeconds, 0, 1) : 0;
        if (!VolumeSlider.IsMouseCaptureWithin)
            VolumeSlider.Value = Math.Clamp(track.Volume, 0, 1);
        Highlight(ShuffleButton, track.Shuffle);
        Highlight(RepeatButton, track.LoopStatus != "None");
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
            _currentHref = string.Empty;
            _isPlaying = false;
            MarkRows();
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
        if (DesktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/");
            return;
        }
        SpotifySignInDialog dialog = new();
        if (dialog.ShowOwnedDialog() != true)
            return;
        await WithLoadingAsync(_engine.ReloadAsync());
        await LoadLibraryAsync();
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, SignOutAsync);

    private async Task SignOutAsync()
    {
        SignOutButton.IsEnabled = false;
        try
        {
            if (await WithLoadingAsync(_engine.SignOutAsync()))
            {
                ClearLibrary();
                ShowSignIn(true);
            }
        }
        finally
        {
            SignOutButton.IsEnabled = true;
        }
        await RefreshStateAsync();
    }

    private void ClearLibrary()
    {
        _library = [];
        _libraryAt = default;
        SearchBox.Text = string.Empty;
        ShowLibrary();
    }

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e) =>
        await PortableOverlay.RunAsync(this, () => SearchAsync(e));

    private async Task SearchAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text))
            return;
        if (DesktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/search/" + Uri.EscapeDataString(SearchBox.Text.Trim()));
            return;
        }
        _results = [];
        int request = BeginList();
        List<SpotifyItem> found = await WithLoadingAsync(_engine.SearchAsync(SearchBox.Text.Trim()));
        if (request != _request)
            return;
        _results = found;
        ShowRows(found);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_results != null && string.IsNullOrWhiteSpace(SearchBox.Text))
            ShowLibrary();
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
        if (!IsSong(item))
            await OpenListAsync(item);
        else if (!await TryOpenOnDesktopAsync(item.Href))
            await PlayAsync(item, _openHref);
    }

    private async Task PlayAsync(SpotifyItem item, string? list = null)
    {
        await WithLoadingAsync(_engine.PlayAsync(item, list));
        await RefreshSoonAsync();
    }

    private async Task OpenListAsync(SpotifyItem item)
    {
        int request = BeginList(item.Name, item.Href, item);
        List<SpotifyItem> tracks = [];
        int? next = 0;
        while (next is { } offset)
        {
            Task<(List<SpotifyItem> Items, int? Next)> loading = _engine.OpenAsync(item.Href, offset);
            (List<SpotifyItem> page, next) = offset == 0 ? await WithLoadingAsync(loading) : await loading;
            if (request != _request)
                return;
            tracks.AddRange(page);
            ShowRows(tracks);
        }
        if (tracks.TrueForAll(static track => !string.IsNullOrEmpty(track.Image)))
            return;
        List<SpotifyItem> filled = await SpotifyEngine.FillImagesAsync(tracks);
        if (request == _request)
            ShowRows(filled);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        BeginList();
        ShowRows(_results ?? _library);
    }

    private void ShowLibrary()
    {
        _results = null;
        BeginList();
        ShowRows(_library);
    }

    private async void PlayAll_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, PlayAllAsync);

    private async Task PlayAllAsync()
    {
        if (_opened == null)
            return;
        if (!await TryOpenOnDesktopAsync(_opened.Href))
            await PlayAsync(_opened);
    }

    private async void Queue_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, QueueAsync);

    private async Task QueueAsync()
    {
        if (DesktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/queue");
            return;
        }
        await WithLoadingAsync(LoadQueueAsync(BeginList(Strings.Ui_Spotify_Queue, SpotifyEngine.QueuePath)));
    }

    private async Task LoadQueueAsync(int request)
    {
        List<SpotifyItem> queue = await _engine.GetQueueAsync();
        if (request == _request)
            ShowRows(queue);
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
        if (DesktopMode || _usingDesktopPlayer)
        {
            SpotifyDesktopTrack? track = await SpotifyDesktopSession.ReadAsync(_lastTitle);
            if (track != null)
                await SpotifyDesktopSession.SeekAsync(SeekSlider.Value, track.Duration);
            return;
        }
        await _engine.SeekAsync(SeekSlider.Value);
        await RefreshSoonAsync();
    }

    private static bool MovesSlider(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End;

    private async void SeekSlider_KeyUp(object sender, KeyEventArgs e)
    {
        if (MovesSlider(e.Key))
            await PortableOverlay.RunAsync(this, SeekSliderAsync);
    }

    private async void VolumeSlider_KeyUp(object sender, KeyEventArgs e)
    {
        if (MovesSlider(e.Key))
            await PortableOverlay.RunAsync(this, VolumeSliderAsync);
    }

    private async void VolumeSlider_MouseUp(object sender, MouseButtonEventArgs e) =>
        await PortableOverlay.RunAsync(this, VolumeSliderAsync);

    private async Task VolumeSliderAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.Input);
        if (DesktopMode || _usingDesktopPlayer)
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
        if (DesktopMode || _usingDesktopPlayer)
        {
            await SpotifyDesktopSession.ToggleShuffleAsync();
            await RefreshStateAsync();
            return;
        }
        await _engine.ToggleShuffleAsync();
        await RefreshSoonAsync();
    }

    private async void Like_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, LikeAsync);

    private async Task LikeAsync()
    {
        if (DesktopMode)
        {
            Utilities.OpenWebLink("https://open.spotify.com/collection/tracks");
            return;
        }
        await _engine.ToggleLikeAsync();
        await RefreshSoonAsync();
    }

    private async void Control_Click(object sender, RoutedEventArgs e) =>
        await PortableOverlay.RunAsync(this, () => PressControlAsync(sender));

    private async Task PressControlAsync(object sender)
    {
        if (sender is FrameworkElement { Tag: string control })
        {
            if (DesktopMode || _usingDesktopPlayer)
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
            await PressAsync(control);
        }
    }
}
