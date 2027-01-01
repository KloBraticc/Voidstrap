using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

public partial class SearchPalette : UserControl
{
    private const int RowsPerSection = 8;

    private const int RowsPerFilter = 60;

    private const int RecentRows = 5;

    private const int MaximumGames = 40;

    private const int MaximumUsers = 40;

    private const int PageStep = 8;

    private static readonly TimeSpan OnlineSearchDelay = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan OnlineSearchTimeout = TimeSpan.FromSeconds(15);

    private Task<AppSearch>? _search;

    private Task _refresh = Task.CompletedTask;

    private CancellationTokenSource? _refreshCts;

    private SearchGroup? _group;

    private string? _shownText;

    private string? _suggestion;

    private string? _completion;

    private Point? _lastPointer;

    internal event Action<SearchEntry>? EntryChosen;

    internal event Action? CloseRequested;

    internal event Action? Edited;

    public SearchPalette()
    {
        InitializeComponent();
    }

    internal SearchCatalog Catalog { get; init; } = SearchCatalog.App;

    internal bool IsShowingGames => _group == SearchGroup.Games;

    internal bool HasText => SearchBox.Text.Length > 0;

    internal string Text
    {
        get => SearchBox.Text;
        set
        {
            SearchBox.Text = value;
            SearchBox.CaretIndex = value.Length;
        }
    }

    internal Task<AppSearch> Prepare() => _search = Catalog.Build();

    internal void Open(bool games)
    {
        Task<AppSearch>? previous = _search;
        Task<AppSearch> latest = Prepare();
        _group = games ? SearchGroup.Games : null;
        if (previous is { IsCompletedSuccessfully: true })
        {
            _search = previous;
            Refresh();
            _search = latest;
            _ = RefreshWhenReadyAsync(latest);
            return;
        }
        Refresh();
    }

    internal void Update()
    {
        Task<AppSearch> latest = Prepare();
        if (_refreshCts != null)
            _ = RefreshWhenReadyAsync(latest);
    }

    internal void Show(bool games) => ChooseGroup(games ? SearchGroup.Games : null);

    internal void FocusBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    internal void Clear() => SearchBox.Clear();

    internal void Stop()
    {
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;
    }

    internal void Reset()
    {
        Stop();
        SearchBox.Clear();
        Stop();
        _group = null;
        _lastPointer = null;
        Results.ItemsSource = null;
    }

    private async Task RefreshWhenReadyAsync(Task<AppSearch> latest)
    {
        await latest;
        if (ReferenceEquals(_search, latest) && _refreshCts != null && Results.SelectedIndex <= 1)
            Refresh();
    }

    private void Refresh()
    {
        Stop();
        _refreshCts = new CancellationTokenSource();
        Placeholder.Text = _group switch
        {
            SearchGroup.Games => Strings.Ui_Main_SearchRobloxGames,
            SearchGroup.Users => Strings.Ui_Main_SearchRobloxUsers,
            _ => Catalog.Placeholder(),
        };
        Placeholder.Visibility = HasText ? Visibility.Collapsed : Visibility.Visible;
        _refresh = RefreshAsync(SearchBox.Text.Trim(), _refreshCts.Token);
    }

    private async Task RefreshAsync(string text, CancellationToken token)
    {
        const string LOG_IDENT = "SearchPalette::RefreshAsync";
        try
        {
            AppSearch search = await (_search ?? Prepare());
            token.ThrowIfCancellationRequested();
            if (text.Length == 0)
            {
                ShowStart(search);
                return;
            }
            Dictionary<string, double> boosts = SearchHistory.Boosts();
            SearchResults<SearchEntry> results = await Task.Run(() => search.Search(text, boosts, token), token);
            token.ThrowIfCancellationRequested();
            ShowSuggestion(text, results);
            if (_group is { } group && IsOnline(group))
                await ShowOnlineAsync(group, text, results, token);
            else
                ShowResults(text, results);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            ShowRows(text, [], 0, Strings.Ui_Main_NoResults, canRetry: true);
        }
    }

    private void ShowStart(AppSearch search)
    {
        ShowSuggestion("", null);
        SearchQuery query = new("");
        List<SearchRow> rows = [];
        IEnumerable<SearchEntry> recent = SearchHistory.Latest().Select(search.Find).OfType<SearchEntry>();
        if (IsShowingGames)
        {
            AddSection(rows, Strings.Ui_Session_Recent, recent.Where(static entry => entry.Group == SearchGroup.Games).Take(RecentRows), query);
            AddSection(rows, Strings.Ui_Pages_Library, search.Entries.Where(static entry => entry.Group == SearchGroup.Games).Take(RowsPerFilter), query);
        }
        else if (_group != SearchGroup.Users)
        {
            AddSection(rows, Strings.Ui_Session_Recent, recent.Take(RecentRows), query);
            foreach (IGrouping<string, SearchEntry> section in search.Entries.Where(static entry => entry.StartSection.Length > 0).GroupBy(static entry => entry.StartSection))
                AddSection(rows, section.Key, section, query);
        }
        ShowRows("", rows, 0, _group == SearchGroup.Users ? Strings.Ui_Main_PaletteUsersHint : Strings.Ui_Main_PaletteGamesHint);
        CountText.Text = "";
    }

    private void ShowResults(string text, SearchResults<SearchEntry> results)
    {
        List<SearchRow> rows = [];
        foreach (IGrouping<SearchGroup, SearchEntry> section in results.Hits.Select(static hit => hit.Item).GroupBy(static entry => entry.Group))
        {
            if (_group == null || _group == section.Key)
                AddSection(rows, TitleOf(section.Key), section.Take(_group == null ? RowsPerSection : RowsPerFilter), results.Query);
        }
        int count = results.Hits.Count(hit => _group == null || hit.Item.Group == _group);
        if (_group == null)
        {
            rows.AddRange(Catalog.Online.Select(group => OnlineRow(group, text)));
        }
        ShowRows(text, rows, count, string.Format(Strings.Ui_Main_PaletteNoResults, text));
    }

    private bool IsOnline(SearchGroup group) => Catalog.Online.Contains(group);

    private static SearchRow OnlineRow(SearchGroup group, string text) =>
        new(HighlightedText.Plain(group == SearchGroup.Users ? Strings.Ui_Main_SearchRobloxUsers : Strings.Ui_Main_SearchRobloxGames))
        {
            Key = "Search." + group,
            OpensGroup = group,
            Icon = group == SearchGroup.Users ? SymbolRegular.Person24 : SymbolRegular.Games24,
            Subtitle = HighlightedText.Plain(text),
        };

    private async Task ShowOnlineAsync(SearchGroup group, string text, SearchResults<SearchEntry> results, CancellationToken token)
    {
        const string LOG_IDENT = "SearchPalette::ShowOnlineAsync";
        List<SearchRow> rows = [];
        AddSection(rows, Strings.Ui_Pages_Library, results.Hits.Select(static hit => hit.Item).Where(entry => entry.Group == group).Take(RowsPerSection), results.Query);
        ShowRows(text, rows, rows.Count(static row => !row.IsHeader), null);
        CountText.Text = Strings.Ui_Main_PaletteSearching;
        await Task.Delay(OnlineSearchDelay, token);
        try
        {
            using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(token);
            request.CancelAfter(OnlineSearchTimeout);
            List<SearchEntry> found = await (group == SearchGroup.Users ? FindUsersAsync(text, request.Token) : FindGamesAsync(text, request.Token));
            token.ThrowIfCancellationRequested();
            HashSet<string> known = rows.Select(static row => row.Key).ToHashSet(StringComparer.Ordinal);
            AddSection(rows, TitleOf(group), found.Where(entry => !known.Contains(entry.Id)), results.Query);
            ShowRows(text, [.. rows], rows.Count(static row => !row.IsHeader), string.Format(Strings.Ui_Main_PaletteNoResults, text));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"The {group} search failed: " + ex.Message);
            ShowRows(text, [.. rows], rows.Count(static row => !row.IsHeader), Strings.Ui_Main_PaletteGamesFailed, canRetry: true);
            if (rows.Count > 0)
                CountText.Text = Strings.Ui_Main_PaletteGamesFailed;
        }
    }

    private static Task<List<SearchEntry>> FindGamesAsync(string text, CancellationToken token) =>
        Task.Run(
            async () =>
            {
                List<RobloxGame> games = await RobloxGameSearch.FindAsync(text, MaximumGames, token).ConfigureAwait(false);
                Dictionary<long, string> icons = await UniverseDetails.FetchIconUrlsAsync(games.Select(static game => game.UniverseId), token).ConfigureAwait(false);
                return games.Select(game => GameSource.Describe(game, icons.GetValueOrDefault(game.UniverseId))).ToList();
            },
            token
        );

    private static Task<List<SearchEntry>> FindUsersAsync(string text, CancellationToken token) =>
        Task.Run(
            async () =>
            {
                List<RobloxUser> users = await RobloxUserSearch.FindAsync(text, MaximumUsers, token).ConfigureAwait(false);
                Dictionary<long, string> headshots = await RobloxChat.GetHeadshotUrlsAsync(users.Select(static user => user.Id), token).ConfigureAwait(false);
                return users.Select(user => UserSource.Describe(user, headshots.GetValueOrDefault(user.Id))).ToList();
            },
            token
        );

    private static void AddSection(List<SearchRow> rows, string title, IEnumerable<SearchEntry> entries, SearchQuery query)
    {
        int start = rows.Count;
        rows.AddRange(entries.Select(entry => SearchRow.Of(entry, query)));
        if (rows.Count > start)
            rows.Insert(start, SearchRow.Header(title));
    }

    private void ShowRows(string text, List<SearchRow> rows, int count, string? emptyText, bool canRetry = false)
    {
        string? selected = _shownText == text ? (Results.SelectedItem as SearchRow)?.Key : null;
        if (_shownText == text && Results.ItemsSource is List<SearchRow> shown && shown.Count == rows.Count && shown.Zip(rows).All(static pair => pair.First.LooksLike(pair.Second)))
            rows = shown;
        _shownText = text;
        Results.ItemsSource = rows;
        bool isEmpty = count == 0 && (text.Length > 0 || rows.Count == 0);
        EmptyPanel.Visibility = isEmpty && emptyText != null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = emptyText ?? "";
        EmptyHint.Visibility = canRetry || text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = count == 1 ? Strings.Ui_Main_PaletteOneResult : string.Format(Strings.Ui_Main_PaletteResults, count);
        int kept = selected == null ? -1 : rows.FindIndex(row => row.Key == selected);
        Results.UpdateLayout();
        Select(kept >= 0 ? kept : rows.FindIndex(static row => !row.IsHeader));
        ShowCompletion();
    }

    private void ShowSuggestion(string text, SearchResults<SearchEntry>? results)
    {
        _suggestion = results?.Suggestion;
        SuggestionButton.Content = string.Format(Strings.Ui_Main_PaletteDidYouMean, _suggestion);
        SuggestionButton.Visibility = _suggestion == null ? Visibility.Collapsed : Visibility.Visible;
        List<SearchChip> chips = [new(null, Strings.Ui_Downloads_Filter_Everything, 0, _group == null)];
        foreach (SearchGroup group in Enum.GetValues<SearchGroup>())
        {
            int count = IsOnline(group) ? 0 : results?.Hits.Count(hit => hit.Item.Group == group) ?? 0;
            if (count > 0 || IsOnline(group) || group == _group)
                chips.Add(new SearchChip(group, TitleOf(group), count, _group == group));
        }
        if (Chips.ItemsSource is not List<SearchChip> shown || !shown.SequenceEqual(chips))
            Chips.ItemsSource = chips;
    }

    private static string TitleOf(SearchGroup group) => group switch
    {
        SearchGroup.Dock => Strings.Ui_OverlayStudio_LayerDock,
        SearchGroup.Pages => Strings.Ui_Main_PalettePages,
        SearchGroup.Settings => Strings.Ui_Main_PaletteSettings,
        SearchGroup.Actions => Strings.Ui_OverlayStudio_Section_Actions,
        SearchGroup.FastFlags => Strings.Menu_FastFlags_Title,
        SearchGroup.Mods => Strings.Menu_Mods_Title,
        SearchGroup.Accounts => Strings.Accounts_Title,
        SearchGroup.Users => Strings.Ui_Main_PaletteUsers,
        _ => Strings.Ui_Main_PaletteGames,
    };

    private void ChooseGroup(SearchGroup? group)
    {
        _group = group;
        _shownText = null;
        Refresh();
        SearchBox.Focus();
    }

    private void StepGroup(int step)
    {
        if (Chips.ItemsSource is not List<SearchChip> chips || chips.Count == 0)
            return;
        int active = chips.FindIndex(static chip => chip.IsActive);
        ChooseGroup(chips[(active + step + chips.Count) % chips.Count].Group);
    }

    private void ShowCompletion()
    {
        bool isAtEnd = SearchBox.CaretIndex == SearchBox.Text.Length && SearchBox.SelectionLength == 0 && SearchBox.HorizontalOffset == 0;
        _completion = isAtEnd && _suggestion == null && _shownText == SearchBox.Text.Trim() && Results.SelectedItem is SearchRow { Entry: { } entry }
            ? SearchHighlighter.Complete(SearchBox.Text, entry.Title)
            : null;
        CompletionTyped.Text = SearchBox.Text;
        CompletionRest.Text = _completion ?? "";
        Completion.Visibility = _completion == null ? Visibility.Collapsed : Visibility.Visible;
        CompletionKey.Visibility = _completion == null && _suggestion == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool AcceptCompletion()
    {
        string? accepted = _suggestion ?? (_completion == null ? null : SearchBox.Text + _completion);
        if (accepted == null)
            return false;
        Text = accepted;
        return true;
    }

    private void Select(int index)
    {
        Results.SelectedIndex = index;
        if (index < 0 || Results.ItemsSource is not List<SearchRow> rows)
            return;
        Results.ScrollIntoView(rows[index]);
        if (index > 0 && rows[index - 1].IsHeader)
            Results.ScrollIntoView(rows[index - 1]);
    }

    private void Move(int step)
    {
        if (Results.ItemsSource is not List<SearchRow> rows || rows.TrueForAll(static row => row.IsHeader))
            return;
        List<int> choices = Enumerable.Range(0, rows.Count).Where(index => !rows[index].IsHeader).ToList();
        int current = choices.IndexOf(Results.SelectedIndex);
        int next = Math.Abs(step) == 1 ? (current + step + choices.Count) % choices.Count : Math.Clamp(current + step, 0, choices.Count - 1);
        Select(choices[next]);
        ShowCompletion();
    }

    private async Task OpenSelectedAsync()
    {
        if (_shownText != SearchBox.Text.Trim() || Results.SelectedItem == null)
            await _refresh;
        OpenRow(Results.SelectedItem as SearchRow);
    }

    private void OpenRow(SearchRow? row)
    {
        if (row?.OpensGroup is { } group)
            ChooseGroup(group);
        else if (row?.Entry is { } entry)
            EntryChosen?.Invoke(entry);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        Edited?.Invoke();
        _suggestion = null;
        ShowCompletion();
        if (_refreshCts != null)
            Refresh();
    }

    private void SearchBox_SelectionChanged(object sender, RoutedEventArgs e) => ShowCompletion();

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool isShift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Control):
                StepGroup(isShift ? -1 : 1);
                break;
            case Key.Tab when isShift:
            case Key.Up:
                Move(-1);
                break;
            case Key.Tab:
                if (!AcceptCompletion())
                    Move(1);
                break;
            case Key.Down:
                Move(1);
                break;
            case Key.PageUp:
                Move(-PageStep);
                break;
            case Key.PageDown:
                Move(PageStep);
                break;
            case Key.Enter:
                _ = OpenSelectedAsync();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Results_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        Point pointer = e.GetPosition(this);
        bool moved = _lastPointer is { } last && last != pointer;
        _lastPointer = pointer;
        if (moved && RowAt(e.OriginalSource) is { } row && !ReferenceEquals(row, Results.SelectedItem))
        {
            Results.SelectedItem = row;
            ShowCompletion();
        }
    }

    private void Results_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource) is not { } row)
            return;
        e.Handled = true;
        OpenRow(row);
    }

    private SearchRow? RowAt(object source) =>
        source is DependencyObject element && ItemsControl.ContainerFromElement(Results, element) is ListBoxItem { DataContext: SearchRow { IsHeader: false } row } ? row : null;

    private void Chip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SearchChip chip })
            ChooseGroup(chip.Group);
    }

    private void Suggestion_Click(object sender, RoutedEventArgs e)
    {
        AcceptCompletion();
        SearchBox.Focus();
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        _ = Prepare();
        Refresh();
        SearchBox.Focus();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!HasText)
        {
            CloseRequested?.Invoke();
            return;
        }
        SearchBox.Clear();
        SearchBox.Focus();
    }
}
