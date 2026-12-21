using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class CommunityFeedControl : UserControl
{
    private const int MaxCards = 2000;
    private const double TwoColumnWidth = 560;
    private static readonly TimeSpan SignInWait = TimeSpan.FromSeconds(3);
    private readonly ObservableCollection<CommunityRow> _rows = new();
    private readonly Dictionary<long, CommunityGame> _games = new();
    private readonly ConcurrentQueue<(CommunityGameInfo Game, IReadOnlyList<CommunityReview> Reviews, RoReviewData? Data)> _pending = new();
    private readonly DispatcherTimer _flushTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private List<CommunityCard> _shown = new();
    private CommunityCard? _pressed;
    private CancellationTokenSource? _cts;
    private string _filter = string.Empty;
    private bool _active;
    private int _seenChanges = -1;
    private bool _scanning;
    private bool _narrow;
    private bool _dirty;

    public CommunityFeedControl()
    {
        InitializeComponent();
        FeedList.ItemsSource = _rows;
    }

    public void SetActive(bool active)
    {
        if (_active == active)
            return;
        _active = active;
        if (active)
            Start();
        else
            Stop();
    }

    private void Start()
    {
        RoReviewService.ReviewChanged += OnReviewChanged;
        RoReviewService.ReviewsUpdated += OnReviewsUpdated;
        RoReviewService.AuthenticationChanged += OnAuthenticationChanged;
        LocalizedStrings.Instance.PropertyChanged += OnLanguageChanged;
        _flushTimer.Tick += FlushTimer_Tick;
        _flushTimer.Start();
        RefreshEntries();
        _cts = new CancellationTokenSource();
        _scanning = true;
        ShowStatus();
        _ = RunScanAsync(_cts.Token);
    }

    private void Stop()
    {
        RoReviewService.ReviewChanged -= OnReviewChanged;
        RoReviewService.ReviewsUpdated -= OnReviewsUpdated;
        RoReviewService.AuthenticationChanged -= OnAuthenticationChanged;
        LocalizedStrings.Instance.PropertyChanged -= OnLanguageChanged;
        _flushTimer.Stop();
        _flushTimer.Tick -= FlushTimer_Tick;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _scanning = false;
        ShowStatus();
    }

    private void Feed_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            SetActive(true);
    }

    private async Task RunScanAsync(CancellationToken token)
    {
        const string LOG_IDENT = "CommunityFeedControl::RunScanAsync";
        try
        {
            await Task.Run(() => ScanAsync(token), token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, ex.Message);
        }
        if (token.IsCancellationRequested)
            return;
        _scanning = false;
        Flush();
        ShowStatus();
    }

    private async Task ScanAsync(CancellationToken token)
    {
        int changes = RoReviewCommunityFeed.ChangeCount;
        if (_seenChanges != changes)
        {
            foreach ((CommunityGameInfo game, List<CommunityReview> reviews) in RoReviewCommunityFeed.LoadCached())
                OnReviews(game, reviews, null);
            _seenChanges = changes;
        }
        await Task.WhenAny(RoReviewService.TrySilentSignInAsync(), Task.Delay(SignInWait, token)).ConfigureAwait(false);
        await RoReviewCommunityFeed.RunAsync(OnReviews, token).ConfigureAwait(false);
    }

    private void OnReviews(CommunityGameInfo game, IReadOnlyList<CommunityReview> reviews, RoReviewData? data) => _pending.Enqueue((game, reviews, data));

    private void OnReviewsUpdated(RoReviewData data)
    {
        if (RoReviewCommunityFeed.StoreSnapshot(data) is { } update)
            OnReviews(update.Game, update.Reviews, data);
    }

    private void OnReviewChanged(RoReviewEntry review, string? content) => Dispatcher.BeginInvoke(() => ApplyChange(review, content));

    private void OnAuthenticationChanged() => Dispatcher.BeginInvoke(RefreshEntries);

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => Dispatcher.BeginInvoke(RefreshEntries);

    private void RefreshEntries()
    {
        long viewerId = RoReviewService.SessionUserId;
        foreach (CommunityCard card in _games.Values.SelectMany(static game => game.Cards.Values))
        {
            card.ShownEntry?.SetViewer(viewerId);
            card.ShownEntry?.RefreshTime();
        }
    }

    private void FlushTimer_Tick(object? sender, EventArgs e) => Flush();

    private void Flush()
    {
        while (_pending.TryDequeue(out (CommunityGameInfo Game, IReadOnlyList<CommunityReview> Reviews, RoReviewData? Data) item))
            Upsert(item.Game, item.Reviews, item.Data);
        if (!_dirty || _shown.Exists(IsOpen))
            return;
        if (FindScroller(FeedList) is not { VerticalOffset: >= 1 })
            Rebuild();
        else if (_shown.RemoveAll(static card => !card.Game.Cards.ContainsKey(card.Review.Id)) > 0)
            ArrangeRows();
    }

    private static bool IsOpen(CommunityCard card) => card.ShownEntry is { IsEditing: true } or { IsConfirmingDelete: true, IsBusy: false };

    private void Upsert(CommunityGameInfo info, IReadOnlyList<CommunityReview> reviews, RoReviewData? data)
    {
        if (data != null && !RoReviewService.IsCurrent(data))
            return;
        if (!_games.TryGetValue(info.PlaceId, out CommunityGame? game))
        {
            if (reviews.Count == 0)
                return;
            game = new CommunityGame { PlaceId = info.PlaceId };
            _games[info.PlaceId] = game;
        }
        game.Apply(info);
        if (game.Name.Length == 0 && reviews.Count > 0)
            game.Name = reviews[0].GameName;
        foreach (string id in game.Cards.Keys.Except(reviews.Select(static review => review.Id)).ToList())
            game.Cards.Remove(id);
        foreach (CommunityReview review in reviews)
        {
            if (game.Cards.TryGetValue(review.Id, out CommunityCard? card))
                card.Update(review);
            else
                game.Cards[review.Id] = new CommunityCard(game, review);
        }
        _dirty = true;
    }

    private void ApplyChange(RoReviewEntry review, string? content)
    {
        if (!_games.TryGetValue(review.PlaceId, out CommunityGame? game) || !game.Cards.TryGetValue(review.Id, out CommunityCard? card))
            return;
        if (content != null)
        {
            card.ApplyEdit(content, review.Mentions);
            return;
        }
        game.Cards.Remove(review.Id);
        if (_shown.Remove(card))
            ArrangeRows();
    }

    private void Rebuild()
    {
        _dirty = false;
        _shown = _games.Values
            .SelectMany(static game => game.Cards.Values)
            .Where(card => _filter.Length == 0 || Matches(card, _filter))
            .OrderByDescending(static card => card.Review.UnixTime)
            .Take(MaxCards)
            .ToList();
        ArrangeRows();
    }

    private void ArrangeRows()
    {
        int count = 0;
        for (int index = 0; index < _shown.Count; count++)
        {
            CommunityCard first = _shown[index++];
            bool paired = !_narrow && count % 3 != 0 && index < _shown.Count;
            CommunityRow row = new(!_narrow && !paired, first, paired ? _shown[index++] : null);
            if (count == _rows.Count)
                _rows.Add(row);
            else if (_rows[count] != row)
                _rows[count] = row;
        }
        while (_rows.Count > count)
            _rows.RemoveAt(_rows.Count - 1);
        ShowStatus();
    }

    private void ShowStatus()
    {
        bool empty = _rows.Count == 0;
        bool waiting = empty && _scanning && _filter.Length == 0;
        LoadingRing.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        ScanRing.Visibility = _scanning && !waiting ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = empty && !waiting ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _filter = SearchBox.Text.Trim();
        Rebuild();
        FindScroller(FeedList)?.ScrollToTop();
    }

    private void FeedList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < TwoColumnWidth;
        if (_narrow == narrow)
            return;
        _narrow = narrow;
        ArrangeRows();
    }

    private static bool Matches(CommunityCard card, string filter)
    {
        return card.Game.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (card.Game.CreatorName ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (card.Review.AuthorName ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase)
            || (card.Review.Content ?? string.Empty).Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        bool clickable = e.ClickCount == 1 && !IsOnVotes(e.OriginalSource as DependencyObject);
        _pressed = clickable && sender is FrameworkElement { DataContext: CommunityCard { Entry.IsActive: false } card } ? card : null;
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        CommunityCard? pressed = _pressed;
        _pressed = null;
        if (pressed != null && sender is FrameworkElement element && element.DataContext == pressed)
            OpenGame(pressed.Game);
    }

    private void GameButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CommunityGame game })
            OpenGame(game);
    }

    private void OpenGame(CommunityGame game)
    {
        if (Window.GetWindow(this) is not Settings.MainWindow window)
            return;
        window.Focus();
        window.ShowGameDetail(game.PlaceId, game.UniverseId, game.Name);
    }

    private static bool IsOnVotes(DependencyObject? element)
    {
        while (element is Visual and not (RoReviewVotes or RoReviewCard))
            element = VisualTreeHelper.GetParent(element);
        return element is RoReviewVotes;
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller)
                return scroller;
            if (FindScroller(child) is ScrollViewer nested)
                return nested;
        }
        return null;
    }
}
