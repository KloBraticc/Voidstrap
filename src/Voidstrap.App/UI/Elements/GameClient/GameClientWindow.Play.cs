using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Voidstrap.UI.Elements.Settings.Pages;
using Voidstrap.UI.ViewModels.Pages;

namespace Voidstrap.UI.Elements.GameClient;

public partial class GameClientWindow
{
    private const int RecentIconCount = 6;

    private List<ActivityData> _history = new();
    private readonly List<Button> _recentButtons = new();
    private ActivityData? _selectedGame;
    private bool _serversMode;
    private long? _livePlayers;
    private DispatcherTimer? _playersTimer;
    private int _selectionGeneration;

    private IEnumerable<ActivityData> VisibleHistory =>
        _serversMode ? _history.Where(entry => Guid.TryParse(entry.JobId, out _)) : _history;

    private void StartPlayCard()
    {
        _playersTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(60) };
        _playersTimer.Tick += PlayersTimer_Tick;
        _ = LoadHistoryAsync();
    }

    private void StopPlayCard()
    {
        if (_playersTimer != null)
        {
            _playersTimer.Stop();
            _playersTimer.Tick -= PlayersTimer_Tick;
            _playersTimer = null;
        }
        foreach (Button button in _recentButtons)
            button.Click -= RecentButton_Click;
        _recentButtons.Clear();
    }

    private void UpdatePlayCardTimer(bool active)
    {
        if (_playersTimer == null)
            return;
        if (active && _selectedGame != null)
            _playersTimer.Start();
        else
            _playersTimer.Stop();
    }

    private async Task LoadHistoryAsync()
    {
        const string LOG_IDENT = "GameClientWindow::LoadHistoryAsync";
        try
        {
            List<ActivityData> history = await Task.Run(HomePageViewModel.ReadFromFile, LifetimeToken);
            string ids = string.Join(',', history.Select(entry => entry.UniverseId).Where(id => id > 0).Distinct());
            if (ids.Length > 0)
            {
                try
                {
                    await UniverseDetails.FetchBulk(ids, LifetimeToken);
                }
                catch (InvalidHTTPResponseException ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, ex.Message);
                }
                foreach (ActivityData entry in history)
                    entry.UniverseDetails ??= UniverseDetails.LoadFromCache(entry.UniverseId);
            }
            if (_closed)
                return;
            _history = history;
            App.Logger.WriteLine(LOG_IDENT, "Loaded " + history.Count + " recent games");
            RebuildPlayCard();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void RebuildPlayCard()
    {
        List<ActivityData> visible = VisibleHistory.ToList();
        ActivityData? selected = null;
        long savedPlace = App.State.Prop.GameClientSelectedPlaceId;
        if (_selectedGame != null && visible.Contains(_selectedGame))
            selected = _selectedGame;
        else if (savedPlace > 0)
            selected = visible.FirstOrDefault(entry => entry.PlaceId == savedPlace);
        selected ??= visible.FirstOrDefault();
        foreach (Button button in _recentButtons)
            button.Click -= RecentButton_Click;
        _recentButtons.Clear();
        RecentPanel.Children.Clear();
        foreach (ActivityData entry in visible.Take(RecentIconCount))
        {
            Image icon = new() { Stretch = System.Windows.Media.Stretch.UniformToFill };
            Border clip = new() { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = icon };
            Button button = new()
            {
                Style = (Style)FindResource("GcRecentButtonStyle"),
                Content = clip,
                DataContext = entry,
                ToolTip = GameName(entry),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, GameName(entry));
            button.Click += RecentButton_Click;
            _recentButtons.Add(button);
            RecentPanel.Children.Add(button);
            _ = LoadIconAsync(icon, entry.UniverseDetails?.Thumbnail?.ImageUrl);
        }
        Select(selected);
    }

    private void RecentButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ActivityData entry })
            Select(entry);
    }

    private void Select(ActivityData? entry)
    {
        _selectedGame = entry;
        int generation = ++_selectionGeneration;
        _livePlayers = entry?.UniverseDetails?.Data?.Playing;
        foreach (Button button in _recentButtons)
            button.Tag = ReferenceEquals(button.DataContext, entry) ? "Active" : null;
        if (entry != null && App.State.Prop.GameClientSelectedPlaceId != entry.PlaceId)
        {
            App.State.Prop.GameClientSelectedPlaceId = entry.PlaceId;
            App.State.SaveDeferred();
        }
        PlayButton.IsEnabled = entry != null && entry.PlaceId > 0;
        SelectedGameIcon.Source = null;
        if (entry != null)
            _ = LoadIconAsync(SelectedGameIcon, entry.UniverseDetails?.Thumbnail?.ImageUrl);
        UpdateSelectedGameText();
        UpdatePlayCardTimer(IsActive);
        _ = RefreshLivePlayersAsync(entry, generation);
    }

    private void UpdateSelectedGameText()
    {
        int count = VisibleHistory.Count();
        AllGamesText.Text = string.Format(Locale.CurrentCulture, Strings.GameClient_AllGames, count);
        if (_selectedGame == null)
        {
            SelectedGameName.Text = Strings.GameClient_NoGame;
            SelectedGamePlayers.Text = string.Empty;
            PlayerCountDot.Visibility = Visibility.Collapsed;
            return;
        }
        SelectedGameName.Text = GameName(_selectedGame);
        PlayerCountDot.Visibility = _livePlayers.HasValue ? Visibility.Visible : Visibility.Collapsed;
        SelectedGamePlayers.Text = _livePlayers is long players
            ? string.Format(Locale.CurrentCulture, Strings.GameClient_PlayerCount, players.ToString("N0", Locale.CurrentCulture))
            : string.Empty;
    }

    private static string GameName(ActivityData entry) =>
        entry.UniverseDetails?.Data?.Name is { Length: > 0 } name ? name : entry.PlaceId.ToString(CultureInfo.InvariantCulture);

    private void PlayersTimer_Tick(object? sender, EventArgs e) => _ = RefreshLivePlayersAsync(_selectedGame, _selectionGeneration);

    private async Task RefreshLivePlayersAsync(ActivityData? entry, int generation)
    {
        const string LOG_IDENT = "GameClientWindow::RefreshLivePlayersAsync";
        if (entry == null || entry.UniverseId <= 0)
            return;
        try
        {
            ApiArrayResponse<GameDetailResponse> response = await Http.GetJson<ApiArrayResponse<GameDetailResponse>>(
                "https://games.roblox.com/v1/games?universeIds=" + entry.UniverseId.ToString(CultureInfo.InvariantCulture),
                LifetimeToken
            );
            GameDetailResponse? detail = response.Data?.FirstOrDefault();
            if (_closed || generation != _selectionGeneration || detail == null)
                return;
            _livePlayers = detail.Playing;
            UpdateSelectedGameText();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The player count could not be refreshed: " + ex.Message);
        }
    }

    private async Task LoadIconAsync(Image target, string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        try
        {
            BitmapSource? image = await AppImage.LoadAsync(url, 112, LifetimeToken);
            if (!_closed && image != null)
                target.Source = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine("GameClientWindow::LoadIconAsync", "A game icon could not be loaded: " + ex.Message);
        }
    }

    private void ExperiencesToggle_Click(object sender, RoutedEventArgs e) => SetServersMode(false);

    private void ServersToggle_Click(object sender, RoutedEventArgs e) => SetServersMode(true);

    private void SetServersMode(bool servers)
    {
        if (_serversMode == servers)
            return;
        _serversMode = servers;
        ExperiencesToggle.Tag = servers ? null : "Active";
        ServersToggle.Tag = servers ? "Active" : null;
        _selectedGame = null;
        RebuildPlayCard();
    }

    private void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        const string LOG_IDENT = "GameClientWindow::PlayButton_Click";
        if (_selectedGame is not { PlaceId: > 0 } entry)
            return;
        string? jobId = _serversMode ? entry.JobId : null;
        App.Logger.WriteLine(LOG_IDENT, "Launching place " + entry.PlaceId + (jobId != null ? " on a recent server" : ""));
        HomePageViewModel.LaunchPlace(entry.PlaceId, jobId);
    }

    private void AllGamesButton_Click(object sender, RoutedEventArgs e) => ShowTabFor(typeof(LibraryPage));
}
