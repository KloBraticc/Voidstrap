using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class GameOfTheMonthDialog : UserControl
{
    private const int MaxTiles = 40;

    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(300);

    private readonly DispatcherTimer _scheduleTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    private readonly CancellationTokenSource _lifetime = new();

    private CancellationTokenSource? _search;

    private GameOfTheMonthGame? _selected;

    private string? _month;

    private bool _released;

    public event EventHandler? CloseRequested;

    public GameOfTheMonthDialog()
    {
        InitializeComponent();
        _scheduleTimer.Tick += ScheduleTimer_Tick;
        _scheduleTimer.Start();
        GameOfTheMonth.Changed += OnChanged;
        Refresh();
        _ = LoadAsync();
    }

    public void Release()
    {
        if (_released)
            return;
        _released = true;
        _scheduleTimer.Stop();
        _scheduleTimer.Tick -= ScheduleTimer_Tick;
        GameOfTheMonth.Changed -= OnChanged;
        CancelSearch();
        _lifetime.Cancel();
        _lifetime.Dispose();
        Select(null);
    }

    private async Task LoadAsync()
    {
        try
        {
            bool loaded = await GameOfTheMonth.RefreshAsync(_lifetime.Token);
            if (!loaded && !_released && GameOfTheMonth.Current == null)
                ShowEmpty(Strings.Ui_GameOfTheMonth_Unavailable);
        }
        catch (OperationCanceledException) { }
    }

    private void OnChanged()
    {
        if (!_released)
            Dispatcher.BeginInvoke(new Action(Refresh));
    }

    private void ScheduleTimer_Tick(object? sender, EventArgs e)
    {
        if (GameOfTheMonth.IsOutdated)
            _ = LoadAsync();
    }

    private void Refresh()
    {
        if (_released)
            return;
        if (GameOfTheMonth.Current is not { } state)
        {
            DescriptionText.Visibility = Visibility.Collapsed;
            ShowEmpty(Strings.ContextMenu_GameBrowser_Loading);
            return;
        }
        if (_month != state.Month)
        {
            _month = state.Month;
            ShowNotice(null);
        }
        DescriptionText.Visibility = Visibility.Visible;
        DescriptionText.Text = state.Locked
            ? Strings.Ui_GameOfTheMonth_Locked
            : string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Description, state.MinVisits.ToString("N0", Locale.CurrentCulture));
        SchedulePanel.Visibility = Visibility.Visible;
        ClosesText.Text = string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Closes, FormatTime(state.ClosesAt));
        ClosesText.Visibility = state.Locked ? Visibility.Collapsed : Visibility.Visible;
        ResetText.Text = string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Reset, FormatTime(state.ResetsAt));
        LastWinnerText.Visibility = !state.Locked && state.Winner != null ? Visibility.Visible : Visibility.Collapsed;
        LastWinnerText.Text = state.Winner != null ? string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_LastWinner, state.Winner.Name) : string.Empty;
        SearchBox.Visibility = state.Locked ? Visibility.Collapsed : Visibility.Visible;
        if (state.Locked)
        {
            ShowWinner(state.Winner);
            return;
        }
        WinnerPanel.Visibility = Visibility.Collapsed;
        if (state.Mine is long mine)
        {
            string? name = state.Games.Find(game => game.UniverseId == mine)?.Name ?? (_selected?.UniverseId == mine ? _selected.Name : null);
            if (name != null)
                ShowNotice(string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_Voted, name));
            Select(null);
        }
        else if (_selected is { } selected)
        {
            Select(state.Games.Find(game => game.UniverseId == selected.UniverseId) ?? selected);
        }
        if (Query.Length == 0)
            ShowGames(state.Games);
        UpdateVoteButton();
    }

    private string Query => SearchBox.Text?.Trim() ?? string.Empty;

    private static string FormatTime(long milliseconds) =>
        DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime().ToString("f", Locale.CurrentCulture);

    private void ShowWinner(GameOfTheMonthGame? winner)
    {
        CancelSearch();
        Select(null);
        NoticeText.Visibility = Visibility.Collapsed;
        GamesList.Visibility = Visibility.Collapsed;
        GamesSpace.Visibility = Visibility.Collapsed;
        GamesList.ItemsSource = null;
        WinnerPanel.DataContext = winner;
        WinnerPanel.Visibility = winner != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = Strings.Ui_GameOfTheMonth_NoVotes;
        EmptyText.Visibility = winner != null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowGames(IReadOnlyList<GameOfTheMonthGame> games)
    {
        List<GameOfTheMonthGame> tiles = games.Take(MaxTiles).ToList();
        if (GamesList.ItemsSource is not List<GameOfTheMonthGame> shown || !shown.SequenceEqual(tiles))
            GamesList.ItemsSource = tiles;
        GamesList.Visibility = Visibility.Visible;
        GamesSpace.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
    }

    private void ShowEmpty(string text)
    {
        GamesList.ItemsSource = null;
        EmptyText.Text = text;
        EmptyText.Visibility = Visibility.Visible;
    }

    private void ShowNotice(string? text)
    {
        NoticeText.Text = text ?? string.Empty;
        NoticeText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Select(GameOfTheMonthGame? game)
    {
        if (!ReferenceEquals(_selected, game) && _selected != null)
            _selected.IsSelected = false;
        _selected = game;
        if (game != null)
            game.IsSelected = true;
        UpdateVoteButton();
    }

    private void UpdateVoteButton()
    {
        VoteButton.Visibility = _selected != null ? Visibility.Visible : Visibility.Collapsed;
        VoteButton.IsEnabled = GameOfTheMonth.CanVote;
        VoteText.Text = _selected != null ? string.Format(Locale.CurrentCulture, Strings.Ui_GameOfTheMonth_VoteFor, _selected.Name) : string.Empty;
    }

    private void Game_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GameOfTheMonthGame game } || !GameOfTheMonth.CanVote)
            return;
        ShowNotice(null);
        Select(ReferenceEquals(_selected, game) ? null : game);
    }

    private void Vote_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } game || !GameOfTheMonth.CanVote)
            return;
        ShowNotice(null);
        GameOfTheMonth.Vote(game, OnVoteFinished);
    }

    private void OnVoteFinished(string? notice)
    {
        if (_released)
            return;
        if (notice != null)
            ShowNotice(notice);
        UpdateVoteButton();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CancelSearch();
        if (_released || GameOfTheMonth.Current is not { Locked: false } state)
            return;
        string query = Query;
        if (query.Length == 0)
        {
            ShowGames(state.Games);
            return;
        }
        List<GameOfTheMonthGame> matches = Matches(state, query);
        if (matches.Count > 0)
            ShowGames(matches);
        else
            ShowEmpty(Strings.ContextMenu_GameBrowser_Loading);
        _search = new CancellationTokenSource();
        _ = SearchAsync(query, matches, _search.Token);
    }

    private static List<GameOfTheMonthGame> Matches(GameOfTheMonthState state, string query) =>
        SearchFilter.Apply(state.Games, query, static game => [game.Name]).ToList();

    private async Task SearchAsync(string query, List<GameOfTheMonthGame> matches, CancellationToken token)
    {
        const string LOG_IDENT = "GameOfTheMonthDialog::SearchAsync";
        try
        {
            await Task.Delay(SearchDelay, token);
            List<GameOfTheMonthGame> found = await Task.Run(() => GameOfTheMonth.SearchAsync(query, token), token);
            if (token.IsCancellationRequested)
                return;
            List<GameOfTheMonthGame> games = found.Concat(matches).DistinctBy(static game => game.UniverseId).ToList();
            if (_selected is { } selected && games.FindIndex(game => game.UniverseId == selected.UniverseId) is int index and >= 0)
                games[index] = selected;
            if (games.Count > 0)
                ShowGames(games);
            else
                ShowEmpty(string.Format(Locale.CurrentCulture, Strings.ContextMenu_GameBrowser_NoResults, query));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Game search failed: " + ex.Message);
            if (!token.IsCancellationRequested && matches.Count == 0)
                ShowEmpty(Strings.Ui_Main_PaletteGamesFailed);
        }
    }

    private void CancelSearch()
    {
        CancellationTokenSource? search = _search;
        _search = null;
        search?.Cancel();
        search?.Dispose();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
