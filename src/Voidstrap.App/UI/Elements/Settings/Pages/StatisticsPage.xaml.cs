using System.Windows;
using System.Windows.Controls;
using Voidstrap.Integrations;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class StatisticsPage : UiPage
    {
        private const double WideLayoutWidth = 860;

        private const double MediumLayoutWidth = 520;

        private const double SpotlightLayoutWidth = 720;

        private const int ArtworkCandidates = 3;

        private readonly SavedAccount _account;

        private readonly Dictionary<long, string> _iconUrls = new();

        private PlayStatistics? _stats;

        private int _rangeDays = 14;

        private int _rangeOffset;

        private string _pattern = "day";

        private int _reloadGeneration;

        private int _imageGeneration;

        private long _artworkFor = -1;

        private bool _avatarRequested;

        private CancellationTokenSource? _imageCts;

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
            CancelImages();
            _imageCts?.Dispose();
            _imageCts = null;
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
            _imageCts?.Dispose();
            _imageCts = new CancellationTokenSource();
            _artworkFor = -1;
            ApplyLayout(PageRoot.ActualWidth);
            LoadAvatar();
            _ = ReloadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            PlaySessionLog.Recorded -= OnRecorded;
            CancelImages();
        }

        private void CancelImages()
        {
            _imageGeneration++;
            _imageCts?.Cancel();
            _avatarRequested = false;
        }

        private CancellationToken ImageToken => _imageCts?.Token ?? new CancellationToken(true);

        private bool IsCurrent(int generation) =>
            generation == _imageGeneration && !_released && !Dispatcher.HasShutdownStarted;

        private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.WidthChanged)
                ApplyLayout(e.NewSize.Width);
        }

        private void ApplyLayout(double width)
        {
            if (width <= 0)
                return;
            bool wide = width >= WideLayoutWidth;
            TileList.Tag = wide ? 4 : width >= MediumLayoutWidth ? 2 : 1;
            ChartsGapColumn.Width = new GridLength(wide ? 14 : 0);
            ChartsSecondColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(LengthCard, wide ? 2 : 0);
            Grid.SetRow(LengthCard, wide ? 0 : 1);
            UpdateSpotlightVisibility(width);
        }

        private void UpdateSpotlightVisibility(double width)
        {
            bool hasGame = _stats is { Games.Count: > 0 };
            Spotlight.Visibility = hasGame && width >= SpotlightLayoutWidth ? Visibility.Visible : Visibility.Collapsed;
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

            DateTimeFormatInfo format = CultureInfo.CurrentCulture.DateTimeFormat;
            SetChip(PeakHourChip, PeakHourText, stats.PeakHour >= 0 ? HourLabel(stats.PeakHour) + ":00" : null);
            SetChip(FavoriteDayChip, FavoriteDayText, stats.FavoriteWeekday >= 0 ? format.DayNames[(stats.FavoriteWeekday + 1) % 7] : null);
            SetChip(MostActiveChip, MostActiveText, stats.MostActiveDay is DateTime active
                ? ShortDate(active) + " · " + Duration(TimeSpan.FromMinutes(stats.MostActiveDayMinutes))
                : null);

            DrawTiles();
            DrawSpotlight();
            DrawDaily();
            DrawPattern();
            DrawLengths();
            DrawGames();
            LoadArtwork();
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

        private static string Percent(double share) => share.ToString("P0", CultureInfo.CurrentCulture);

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

        private static string GameName(PlayStatistics.GameTotal game) =>
            string.IsNullOrWhiteSpace(game.Name) ? Strings.Stats_UnknownGame : game.Name;

        private static void SetChip(FrameworkElement chip, System.Windows.Controls.TextBlock text, string? value)
        {
            chip.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            text.Text = value ?? string.Empty;
        }

        private void DrawTiles()
        {
            if (_stats == null)
                return;
            PlayStatistics stats = _stats;
            DateTime lastPlayed = stats.Games.Count == 0 ? DateTime.MinValue : stats.Games.Max(game => game.LastPlayed);
            TileList.ItemsSource = new List<StatsTile>
            {
                new(SymbolRegular.Play24, Strings.Stats_Sessions, Number(stats.Sessions.Count)),
                new(SymbolRegular.Timer24, Strings.Stats_AvgSession, Duration(stats.Average)),
                new(SymbolRegular.Trophy24, Strings.Stats_LongestSession, Duration(stats.Longest)),
                new(SymbolRegular.Games24, Strings.Stats_Games, Number(stats.Games.Count)),
                new(SymbolRegular.Fire24, Strings.Stats_DayStreak, string.Format(Strings.Stats_Days, stats.CurrentStreak)),
                new(SymbolRegular.Star24, Strings.Stats_BestStreak, string.Format(Strings.Stats_Days, stats.BestStreak)),
                new(SymbolRegular.CalendarLtr24, Strings.Stats_DaysPlayed, Number(stats.DaysPlayed)),
                new(SymbolRegular.History24, Strings.Stats_LastPlayed, lastPlayed == DateTime.MinValue ? Duration(TimeSpan.Zero) : ShortDate(lastPlayed)),
            };
        }

        private void DrawSpotlight()
        {
            if (_stats == null)
                return;
            UpdateSpotlightVisibility(PageRoot.ActualWidth);
            if (_stats.Games.Count == 0)
                return;
            PlayStatistics.GameTotal top = _stats.Games[0];
            double share = _stats.Total.TotalMinutes <= 0 ? 0 : Math.Clamp(top.Time.TotalMinutes / _stats.Total.TotalMinutes, 0, 1);
            SpotlightName.Text = GameName(top);
            SpotlightMeta.Text = Duration(top.Time) + " · " + JoinsText(top.Joins);
            SpotlightShare.Text = string.Format(Strings.Stats_ShareOfPlaytime, Percent(share));
            SpotlightFill.Width = new GridLength(share, GridUnitType.Star);
            SpotlightRest.Width = new GridLength(1 - share, GridUnitType.Star);
            DynamicRenderSystem.SetBrushImageSource(SpotlightIcon, _iconUrls.TryGetValue(top.UniverseId, out string? icon) ? icon : null);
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
            TwoWeeksButton.IsChecked = _rangeDays == 14;
            MonthButton.IsChecked = _rangeDays == 30;
            ThreeMonthsButton.IsChecked = _rangeDays == 90;
            LaterButton.IsEnabled = _rangeOffset > 0;
            EarlierButton.IsEnabled = _stats.FirstDay is DateTime firstPlayed && firstPlayed < first;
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
            HourButton.IsChecked = _pattern == "hour";
            DayButton.IsChecked = _pattern == "day";
            MonthPatternButton.IsChecked = _pattern == "month";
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
                double share = total == 0 ? 0 : (double)counts[i] / total;
                bars.Add(new StatsBarItem(label, counts[i], Number(counts[i]), SessionsLine(counts[i]) + "\n" + Percent(share)));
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
            double totalMinutes = Math.Max(1, _stats.Total.TotalMinutes);
            List<StatsGameRow> rows = new(games.Count);
            for (int i = 0; i < games.Count; i++)
            {
                PlayStatistics.GameTotal game = games[i];
                double fill = Math.Clamp(game.Time.TotalMinutes / longest, 0, 1);
                if (fill > 0 && fill < 0.02)
                    fill = 0.02;
                string name = GameName(game);
                string lastPlayed = Strings.Stats_LastPlayed + ": " + ShortDate(game.LastPlayed);
                string average = Strings.Stats_AvgPerJoin + ": " + Duration(game.AveragePerJoin);
                rows.Add(new StatsGameRow
                {
                    UniverseId = game.UniverseId,
                    Rank = Number(i + 1),
                    IsTop = i == 0,
                    Name = name,
                    TimeText = Duration(game.Time),
                    ShareText = Percent(Math.Clamp(game.Time.TotalMinutes / totalMinutes, 0, 1)),
                    MetaText = JoinsText(game.Joins) + " · " + lastPlayed + " · " + average,
                    Details = name + "\n" + Duration(game.Time) + " · " + JoinsText(game.Joins) + "\n" + lastPlayed + "\n" + average,
                    FillWidth = new GridLength(fill, GridUnitType.Star),
                    RestWidth = new GridLength(1 - fill, GridUnitType.Star),
                    IconUrl = _iconUrls.TryGetValue(game.UniverseId, out string? icon) ? icon : null,
                });
            }
            GamesList.ItemsSource = rows;

            List<long> missing = rows.Where(row => row.UniverseId > 0 && row.IconUrl == null).Select(row => row.UniverseId).Distinct().ToList();
            if (missing.Count > 0)
                _ = LoadIconsAsync(rows, missing, _imageGeneration);
        }

        private async Task LoadIconsAsync(List<StatsGameRow> rows, List<long> missing, int generation)
        {
            const string LOG_IDENT = "StatisticsPage::LoadIconsAsync";
            Dictionary<long, string> icons;
            try
            {
                icons = await UniverseDetails.FetchIconUrlsAsync(missing, ImageToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                return;
            }
            if (!IsCurrent(generation))
                return;
            foreach ((long id, string url) in icons)
                _iconUrls[id] = url;
            foreach (StatsGameRow row in rows)
            {
                if (row.IconUrl == null && _iconUrls.TryGetValue(row.UniverseId, out string? url))
                    row.IconUrl = url;
            }
            if (_stats is { Games.Count: > 0 } stats && _iconUrls.TryGetValue(stats.Games[0].UniverseId, out string? top))
                DynamicRenderSystem.SetBrushImageSource(SpotlightIcon, top);
        }

        private void LoadArtwork()
        {
            if (_stats == null)
                return;
            List<long> candidates = _stats.Games.Select(game => game.UniverseId).Where(id => id > 0).Take(ArtworkCandidates).ToList();
            long key = candidates.Count == 0 ? 0 : candidates[0];
            if (key == _artworkFor)
                return;
            _artworkFor = key;
            if (candidates.Count == 0)
            {
                DynamicRenderSystem.SetBrushImageSource(HeroArt, null);
                return;
            }
            _ = LoadArtworkAsync(candidates, _imageGeneration);
        }

        private async Task LoadArtworkAsync(List<long> candidates, int generation)
        {
            const string LOG_IDENT = "StatisticsPage::LoadArtworkAsync";
            Dictionary<long, string> artwork;
            try
            {
                artwork = await UniverseDetails.FetchArtworkUrlsAsync(candidates, ImageToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                _artworkFor = -1;
                return;
            }
            if (!IsCurrent(generation))
                return;
            string? url = candidates.Select(id => artwork.TryGetValue(id, out string? found) ? found : null).FirstOrDefault(found => found != null);
            DynamicRenderSystem.SetBrushImageSource(HeroArt, url);
        }

        private void LoadAvatar()
        {
            if (_avatarRequested || _account.UserId <= 0)
                return;
            _avatarRequested = true;
            _ = LoadAvatarAsync(_imageGeneration);
        }

        private async Task LoadAvatarAsync(int generation)
        {
            const string LOG_IDENT = "StatisticsPage::LoadAvatarAsync";
            Dictionary<long, string> avatars;
            try
            {
                avatars = await SavedAccounts.GetAvatarsAsync(new[] { _account.UserId }, ImageToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                return;
            }
            if (IsCurrent(generation) && avatars.TryGetValue(_account.UserId, out string? url))
                DynamicRenderSystem.SetBrushImageSource(AvatarImage, url);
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
