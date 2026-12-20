using System.Windows;
using Voidstrap.Integrations;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class StatisticsPage : UiPage
    {
        private const int GameIconBatchSize = 100;

        private const int GameIconCacheLimit = 512;

        private const double WideLayoutWidth = 860;

        private const double MediumLayoutWidth = 520;

        private const string GameIconUrlFormat = "https://thumbnails.roblox.com/v1/games/icons?universeIds={0}&size=150x150&format=Png&isCircular=false";

        private static readonly Dictionary<long, string> GameIconUrls = new();

        private static readonly object GameIconGate = new();

        private readonly SavedAccount _account;

        private PlayStatistics? _stats;

        private int _rangeDays = 14;

        private int _rangeOffset;

        private string _pattern = "day";

        private int _reloadGeneration;

        private int _iconGeneration;

        private CancellationTokenSource? _iconCts;

        private bool _released;

        public StatisticsPage(SavedAccount account)
        {
            _account = account;
            InitializeComponent();
            AccountText.Text = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName;
            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;
            PageRoot.SizeChanged += OnRootSizeChanged;
        }

        public void Release()
        {
            if (_released)
                return;
            _released = true;
            _reloadGeneration++;
            CancelIcons();
            _iconCts?.Dispose();
            _iconCts = null;
            PlaySessionLog.Recorded -= OnRecorded;
            Loaded -= OnPageLoaded;
            Unloaded -= OnPageUnloaded;
            PageRoot.SizeChanged -= OnRootSizeChanged;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            if (_released)
                return;
            PlaySessionLog.Recorded -= OnRecorded;
            PlaySessionLog.Recorded += OnRecorded;
            _iconCts?.Dispose();
            _iconCts = new CancellationTokenSource();
            ApplyLayout(PageRoot.ActualWidth);
            _ = ReloadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            PlaySessionLog.Recorded -= OnRecorded;
            CancelIcons();
        }

        private void CancelIcons()
        {
            _iconGeneration++;
            _iconCts?.Cancel();
        }

        private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
                ApplyLayout(e.NewSize.Width);
        }

        private void ApplyLayout(double width)
        {
            if (width <= 0)
                return;
            TileGrid.Columns = width >= WideLayoutWidth ? 4 : width >= MediumLayoutWidth ? 2 : 1;
            bool wide = width >= WideLayoutWidth;
            ChartsSecondColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            System.Windows.Controls.Grid.SetColumn(LengthCard, wide ? 1 : 0);
            System.Windows.Controls.Grid.SetRow(LengthCard, wide ? 0 : 1);
        }

        private void OnRecorded(object? sender, long userId)
        {
            if (userId != _account.UserId || _released || Dispatcher.HasShutdownStarted)
                return;
            Dispatcher.BeginInvoke(new Action(OnRecordedDispatched));
        }

        private void OnRecordedDispatched() => _ = ReloadAsync();

        private async Task ReloadAsync()
        {
            const string LOG_IDENT = "StatisticsPage::ReloadAsync";
            int generation = ++_reloadGeneration;
            long userId = _account.UserId;
            PlayStatistics stats;
            try
            {
                stats = await Task.Run(() => new PlayStatistics(PlaySessionLog.ForAccount(userId), DateTime.Now));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                stats = new PlayStatistics(Array.Empty<PlaySessionLog.Entry>(), DateTime.Now);
            }

            if (generation != _reloadGeneration || _released || Dispatcher.HasShutdownStarted)
                return;

            _stats = stats;
            Apply();
        }

        private void Apply()
        {
            if (_stats == null)
                return;

            PlayStatistics stats = _stats;
            bool empty = stats.Sessions.Count == 0;
            EmptyBar.IsOpen = empty;
            EmptyBar.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            TotalText.Text = Duration(stats.Total);
            TotalSessionsText.Text = stats.Sessions.Count == 1 ? Strings.Stats_OverSessions_One : string.Format(Strings.Stats_OverSessions, stats.Sessions.Count);
            SessionsText.Text = Number(stats.Sessions.Count);
            AverageText.Text = Duration(stats.Average);
            LongestText.Text = Duration(stats.Longest);
            StreakText.Text = string.Format(Strings.Stats_Days, stats.CurrentStreak);
            BestStreakText.Text = string.Format(Strings.Stats_Days, stats.BestStreak);
            DaysPlayedText.Text = Number(stats.DaysPlayed);
            GamesCountText.Text = Number(stats.Games.Count);
            DateTime lastPlayed = stats.Games.Count == 0 ? DateTime.MinValue : stats.Games.Max(game => game.LastPlayed);
            LastPlayedText.Text = lastPlayed == DateTime.MinValue ? Duration(TimeSpan.Zero) : ShortDate(lastPlayed);

            DateTimeFormatInfo format = CultureInfo.CurrentCulture.DateTimeFormat;
            SetChip(PeakHourChip, PeakHourText, stats.PeakHour >= 0 ? HourLabel(stats.PeakHour) + ":00" : null);
            SetChip(FavoriteDayChip, FavoriteDayText, stats.FavoriteWeekday >= 0 ? format.DayNames[(stats.FavoriteWeekday + 1) % 7] : null);
            SetChip(MostActiveChip, MostActiveText, stats.MostActiveDay is DateTime active
                ? ShortDate(active) + " · " + Duration(TimeSpan.FromMinutes(stats.MostActiveDayMinutes))
                : null);

            DrawDaily();
            DrawPattern();
            DrawLengths();
            DrawGames();
        }

        public static string Duration(TimeSpan time)
        {
            if (time <= TimeSpan.Zero)
                return string.Format(Strings.Stats_Duration_Minutes, 0);
            if (time.TotalMinutes < 1)
                return Strings.Stats_Duration_UnderMinute;
            if (time.TotalHours < 1)
                return string.Format(Strings.Stats_Duration_Minutes, (int)time.TotalMinutes);
            if (time.TotalHours < 100)
                return string.Format(Strings.Stats_Duration_HoursMinutes, (int)time.TotalHours, time.Minutes);
            return string.Format(Strings.Stats_Duration_Hours, (int)time.TotalHours);
        }

        private static string Minutes(double minutes) => Duration(TimeSpan.FromMinutes(minutes));

        private static string Number(int value) => value.ToString(CultureInfo.CurrentCulture);

        private static string ShortDate(DateTime day) => day.ToString("MMM d", CultureInfo.CurrentCulture);

        private static string HourLabel(int hour) => new DateTime(2000, 1, 1, hour, 0, 0).ToString("HH", CultureInfo.CurrentCulture);

        private static string SessionsLine(int sessions) => Strings.Stats_Sessions + ": " + Number(sessions);

        private static string ShortDuration(TimeSpan time)
        {
            if (time.TotalMinutes < 60)
                return string.Format(Strings.Stats_Duration_Minutes, (int)time.TotalMinutes);
            return string.Format(Strings.Stats_Duration_Hours, (int)time.TotalHours);
        }

        private static string JoinsText(int joins) => joins == 1 ? Strings.Stats_Join : string.Format(Strings.Stats_Joins, joins);

        private static void SetChip(FrameworkElement chip, System.Windows.Controls.TextBlock text, string? value)
        {
            chip.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            text.Text = value ?? string.Empty;
        }

        private static void SetSelected(Wpf.Ui.Controls.Button button, bool selected)
        {
            button.Appearance = selected ? ControlAppearance.Primary : ControlAppearance.Secondary;
        }

        private void DrawDaily()
        {
            if (_stats == null)
                return;
            DateTime today = DateTime.Today;
            DateTime last = today.AddDays(-_rangeOffset * _rangeDays);
            DateTime first = last.AddDays(1 - _rangeDays);
            List<StatsBarItem> bars = new(_rangeDays);
            double total = 0;
            for (int i = 0; i < _rangeDays; i++)
            {
                DateTime day = first.AddDays(i);
                double minutes = _stats.MinutesOn(day);
                total += minutes;
                int sessions = _stats.SessionsOn(day);
                string detail = day.ToString("D", CultureInfo.CurrentCulture);
                if (sessions > 0)
                {
                    detail += "\n" + SessionsLine(sessions);
                    string game = _stats.GameOn(day);
                    if (!string.IsNullOrWhiteSpace(game))
                        detail += "\n" + game;
                }
                bars.Add(new StatsBarItem(ShortDate(day), minutes, Minutes(minutes), detail, day == today));
            }
            DailySubtitle.Text = Minutes(total) + " · " + string.Format(Strings.Stats_Range_To, ShortDate(first), ShortDate(last));
            DailyChart.ShowEveryNthLabel = _rangeDays <= 14 ? 1 : _rangeDays <= 30 ? 3 : 10;
            DailyChart.Items = bars;
            SetSelected(TwoWeeksButton, _rangeDays == 14);
            SetSelected(MonthButton, _rangeDays == 30);
            SetSelected(ThreeMonthsButton, _rangeDays == 90);
            LaterButton.IsEnabled = _rangeOffset > 0;
            EarliestButton.IsEnabled = _stats.FirstDay is DateTime firstPlayed && firstPlayed < first;
        }

        private void DrawPattern()
        {
            if (_stats == null)
                return;
            DateTimeFormatInfo format = CultureInfo.CurrentCulture.DateTimeFormat;
            DateTime now = DateTime.Now;
            List<StatsBarItem> bars = new(24);
            switch (_pattern)
            {
                case "hour":
                    for (int hour = 0; hour < 24; hour++)
                    {
                        string label = HourLabel(hour);
                        double minutes = _stats.MinutesByHour[hour];
                        bars.Add(new StatsBarItem(label, minutes, Minutes(minutes), label + ":00\n" + SessionsLine(_stats.SessionsByHour[hour]), hour == now.Hour));
                    }
                    PatternChart.ShowEveryNthLabel = 3;
                    break;
                case "month":
                    for (int month = 0; month < 12; month++)
                    {
                        double minutes = _stats.MinutesByMonth[month];
                        bars.Add(new StatsBarItem(format.AbbreviatedMonthNames[month], minutes, Minutes(minutes), format.MonthNames[month] + "\n" + SessionsLine(_stats.SessionsByMonth[month]), month == now.Month - 1));
                    }
                    PatternChart.ShowEveryNthLabel = 1;
                    break;
                default:
                    int todayIndex = ((int)now.DayOfWeek + 6) % 7;
                    for (int day = 0; day < 7; day++)
                    {
                        int index = (day + 1) % 7;
                        double minutes = _stats.MinutesByWeekday[day];
                        bars.Add(new StatsBarItem(format.AbbreviatedDayNames[index], minutes, Minutes(minutes), format.DayNames[index] + "\n" + SessionsLine(_stats.SessionsByWeekday[day]), day == todayIndex));
                    }
                    PatternChart.ShowEveryNthLabel = 1;
                    break;
            }
            PatternChart.Items = bars;
            SetSelected(HourButton, _pattern == "hour");
            SetSelected(DayButton, _pattern == "day");
            SetSelected(MonthPatternButton, _pattern == "month");
        }

        private void DrawLengths()
        {
            if (_stats == null)
                return;
            IReadOnlyList<int> counts = _stats.SessionsByLength;
            (TimeSpan Up, string _)[] buckets = PlayStatistics.LengthBuckets;
            int total = _stats.Sessions.Count;
            List<StatsBarItem> bars = new(buckets.Length);
            for (int i = 0; i < buckets.Length; i++)
            {
                string label;
                if (i == 0)
                    label = string.Format(Strings.Stats_Length_LessThan, ShortDuration(buckets[0].Up));
                else if (i == buckets.Length - 1)
                    label = string.Format(Strings.Stats_Length_MoreThan, ShortDuration(buckets[i - 1].Up));
                else
                    label = string.Format(Strings.Stats_Length_Between, ShortDuration(buckets[i - 1].Up), ShortDuration(buckets[i].Up));
                double percent = total == 0 ? 0 : counts[i] * 100.0 / total;
                string detail = SessionsLine(counts[i]) + "\n" + percent.ToString("0", CultureInfo.CurrentCulture) + "%";
                bars.Add(new StatsBarItem(label, counts[i], Number(counts[i]), detail));
            }
            LengthSubtitle.Text = total == 1 ? Strings.Stats_SessionLength_Description_One : string.Format(Strings.Stats_SessionLength_Description, total);
            LengthChart.Items = bars;
        }

        private void DrawGames()
        {
            if (_stats == null)
                return;
            IReadOnlyList<PlayStatistics.GameTotal> games = _stats.Games;
            int joins = games.Sum(game => game.Joins);
            if (games.Count == 1)
                GamesSubtitle.Text = string.Format(Strings.Stats_Games_Description_One, JoinsText(joins));
            else if (joins == 1)
                GamesSubtitle.Text = string.Format(Strings.Stats_Games_Description_OneJoin, games.Count);
            else
                GamesSubtitle.Text = string.Format(Strings.Stats_Games_Description, games.Count, joins);

            double longest = games.Count == 0 ? 1 : Math.Max(1, games[0].Time.TotalMinutes);
            List<StatsGameRow> rows = new(games.Count);
            for (int i = 0; i < games.Count; i++)
            {
                PlayStatistics.GameTotal game = games[i];
                double share = Math.Clamp(game.Time.TotalMinutes / longest, 0, 1);
                if (share > 0 && share < 0.02)
                    share = 0.02;
                string name = string.IsNullOrWhiteSpace(game.Name) ? Strings.Stats_UnknownGame : game.Name;
                string lastPlayed = Strings.Stats_LastPlayed + ": " + ShortDate(game.LastPlayed);
                string average = Strings.Stats_AvgPerJoin + ": " + Duration(game.AveragePerJoin);
                StatsGameRow row = new()
                {
                    UniverseId = game.UniverseId,
                    Rank = Number(i + 1),
                    Name = name,
                    TimeText = Duration(game.Time),
                    MetaText = JoinsText(game.Joins) + " · " + lastPlayed + " · " + average,
                    Details = name + "\n" + Duration(game.Time) + " · " + JoinsText(game.Joins) + "\n" + lastPlayed + "\n" + average,
                    FillWidth = new GridLength(share, GridUnitType.Star),
                    RestWidth = new GridLength(1 - share, GridUnitType.Star),
                };
                if (game.UniverseId > 0 && TryGetGameIconUrl(game.UniverseId, out string? cached) && cached is { Length: > 0 })
                    row.IconUrl = cached;
                rows.Add(row);
            }
            GamesList.ItemsSource = rows;

            int iconGeneration = ++_iconGeneration;
            List<StatsGameRow> needIcons = rows.Where(row => row.UniverseId > 0 && row.IconUrl == null).ToList();
            if (needIcons.Count > 0)
                _ = LoadGameIconsAsync(needIcons, iconGeneration);
        }

        private async Task LoadGameIconsAsync(List<StatsGameRow> rows, int generation)
        {
            CancellationToken token = _iconCts?.Token ?? CancellationToken.None;
            for (int attempt = 0; attempt < 2 && !token.IsCancellationRequested; attempt++)
            {
                List<long> missing = rows.Select(row => row.UniverseId).Where(id => !TryGetGameIconUrl(id, out _)).Distinct().ToList();
                if (missing.Count == 0)
                    break;
                if (attempt > 0)
                {
                    try
                    {
                        await Task.Delay(1500, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
                await FetchGameIconsAsync(missing, token);
            }
            if (token.IsCancellationRequested || generation != _iconGeneration || _released || Dispatcher.HasShutdownStarted)
                return;
            foreach (StatsGameRow row in rows)
            {
                if (TryGetGameIconUrl(row.UniverseId, out string? url) && url is { Length: > 0 })
                    row.IconUrl = url;
            }
        }

        private static async Task FetchGameIconsAsync(List<long> universeIds, CancellationToken token)
        {
            const string LOG_IDENT = "StatisticsPage::FetchGameIconsAsync";
            for (int i = 0; i < universeIds.Count; i += GameIconBatchSize)
            {
                if (token.IsCancellationRequested)
                    return;
                List<long> chunk = universeIds.GetRange(i, Math.Min(GameIconBatchSize, universeIds.Count - i));
                try
                {
                    string url = string.Format(CultureInfo.InvariantCulture, GameIconUrlFormat, string.Join(",", chunk));
                    using JsonDocument doc = JsonDocument.Parse(await Http.GetString(url, token));
                    if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                        continue;
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        long id = item.TryGetProperty("targetId", out JsonElement target) && target.TryGetInt64(out long value) ? value : 0;
                        if (id <= 0)
                            continue;
                        string state = item.TryGetProperty("state", out JsonElement stateElement) ? stateElement.GetString() ?? "" : "";
                        string image = item.TryGetProperty("imageUrl", out JsonElement imageElement) ? imageElement.GetString() ?? "" : "";
                        if (state == "Completed")
                            RememberGameIcon(id, image);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException(LOG_IDENT, ex);
                }
            }
        }

        private static bool TryGetGameIconUrl(long universeId, out string? url)
        {
            lock (GameIconGate)
                return GameIconUrls.TryGetValue(universeId, out url);
        }

        private static void RememberGameIcon(long universeId, string url)
        {
            lock (GameIconGate)
            {
                if (GameIconUrls.Count >= GameIconCacheLimit)
                    GameIconUrls.Clear();
                GameIconUrls[universeId] = url;
            }
        }

        private void Range_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days))
            {
                _rangeDays = days;
                _rangeOffset = 0;
                DrawDaily();
            }
        }

        private void Earlier_Click(object sender, RoutedEventArgs e)
        {
            _rangeOffset++;
            DrawDaily();
        }

        private void Later_Click(object sender, RoutedEventArgs e)
        {
            if (_rangeOffset > 0)
                _rangeOffset--;
            DrawDaily();
        }

        private void Pattern_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string tag })
            {
                _pattern = tag;
                DrawPattern();
            }
        }
    }
}
