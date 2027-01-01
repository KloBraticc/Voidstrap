using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Controls;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class StatisticsPage : UiPage
    {
        private const double WideLayoutWidth = 860;

        private const double StackedLayoutWidth = 620;

        private const double WideChartSize = 340;

        private const double CompactChartSize = 290;

        private const double SpotlightLayoutWidth = 720;

        private const int ArtworkCandidates = 3;

        private const int RecentDays = 30;

        private const int FirstGameRows = 8;

        private const int GameRowBatch = 4;

        private const int SavedGameIcons = 12;

        private const string ArtworkFolder = "GameArt";

        private readonly SavedAccount _account;

        private static readonly Duration LegendFade = new(TimeSpan.FromMilliseconds(160));

        private readonly record struct ShownState((DateTime WrittenUtc, long Length) Sessions, DateTime Day, string Language, Color Accent);

        private ShownState? _shown;

        private List<StatsGameRow> _gameRows = new();

        private ObservableCollection<StatsGameRow> _shownGameRows = new();

        private List<StatsRing> _rings = new();

        private PlayStatistics? _stats;

        private int _rangeDays = 14;

        private int _rangeOffset;

        private string _pattern = "day";

        private int _reloadGeneration;

        private string? _artworkUrl;

        private string? _spotlightIconUrl;

        private string? _avatarUrl;

        private CancellationTokenSource? _imageCts = new();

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

        internal long UserId => _account.UserId;

        internal async Task PrepareAsync(Size size)
        {
            if (_released || IsLoaded)
                return;
            if (_shown != CurrentState() && !await ShowStatisticsAsync())
                return;
            if (!IsLoaded && size.Width > 0 && size.Height > 0)
            {
                Measure(size);
                Arrange(new Rect(size));
            }
            await RefreshPicturesAsync();
            IEnumerable<string?> pictures =
            [
                DynamicRenderSystem.GetLazyImageSource(AvatarImage),
                DynamicRenderSystem.GetLazyImageSource(SpotlightIcon),
                .. _shownGameRows.Select(static row => row.IconUrl),
            ];
            DynamicRenderSystem.Prefetch(pictures.OfType<string>(), DynamicRenderSystem.FallbackDecodeWidth);
        }

        public void Release()
        {
            if (_released)
                return;
            _released = true;
            _reloadGeneration++;
            _imageCts?.Cancel();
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
            if (ImageToken.IsCancellationRequested)
            {
                _imageCts?.Dispose();
                _imageCts = new CancellationTokenSource();
            }
            ApplyLayout(PageRoot.ActualWidth);
            if (_shown == CurrentState())
                _ = CompleteAsync();
            else
                _ = ReloadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            PlaySessionLog.Recorded -= OnRecorded;
            _imageCts?.Cancel();
        }

        private Color AccentColor => TryFindResource("AccentFillColorDefaultBrush") is SolidColorBrush brush ? brush.Color : Color.FromRgb(96, 160, 255);

        private ShownState CurrentState() => new(PlaySessionLog.Stamp, DateTime.Today, CultureInfo.CurrentUICulture.Name, AccentColor);

        private CancellationToken ImageToken => _imageCts?.Token ?? new CancellationToken(true);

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
            bool stacked = width < StackedLayoutWidth;
            double chartSize = stacked ? Math.Clamp(width - 64, 200, WideChartSize) : wide ? WideChartSize : CompactChartSize;
            RadialHost.Width = chartSize;
            RadialHost.Height = chartSize;
            RadialHost.Margin = stacked ? new Thickness(0, 4, 0, 16) : new Thickness(4, 4, 32, 4);
            RadialHost.HorizontalAlignment = stacked ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            ChartColumn.Width = stacked ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            LegendColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(LegendList, stacked ? 0 : 1);
            Grid.SetRow(LegendList, stacked ? 1 : 0);
            LegendList.Tag = wide ? 2 : 1;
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
            if (await ShowStatisticsAsync())
                await CompleteAsync();
        }

        private Task CompleteAsync() => Task.WhenAll(AddGameRowsAsync(_reloadGeneration), RefreshPicturesAsync());

        private async Task<bool> ShowStatisticsAsync()
        {
            const string LOG_IDENT = "StatisticsPage::ShowStatisticsAsync";
            int generation = ++_reloadGeneration;
            long userId = _account.UserId;
            ShownState state = CurrentState();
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
                return false;

            _stats = stats;
            _shown = state;
            Apply();
            return true;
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

            DrawRings();
            DrawSpotlight();
            DrawDaily();
            DrawPattern();
            DrawLengths();
            DrawGames();
            ShowPictures();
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

        private void DrawRings()
        {
            if (_stats == null)
                return;
            PlayStatistics stats = _stats;
            DateTime today = DateTime.Today;
            int sessions = stats.Sessions.Count;
            int recent = stats.Sessions.Count(session => session.Start.Date > today.AddDays(-RecentDays));
            double topShare = stats.Games.Count == 0 ? 0 : Ratio(stats.Games[0].Time.TotalMinutes, stats.Total.TotalMinutes);
            int daysSinceStart = stats.FirstDay is DateTime first ? (today - first.Date).Days + 1 : 0;
            DateTime lastPlayed = stats.Games.Count == 0 ? DateTime.MinValue : stats.Games.Max(game => game.LastPlayed);
            int daysAgo = lastPlayed == DateTime.MinValue ? -1 : Math.Max(0, (today - lastPlayed.Date).Days);

            double sessionsRatio = Ratio(recent, sessions);
            double averageRatio = Ratio(stats.Average.TotalMinutes, stats.Longest.TotalMinutes);
            double longestRatio = Ratio(stats.Longest.TotalMinutes, stats.Total.TotalMinutes);
            double streakRatio = Ratio(stats.CurrentStreak, stats.BestStreak);
            double bestRatio = Ratio(stats.BestStreak, stats.DaysPlayed);
            double daysRatio = Ratio(stats.DaysPlayed, daysSinceStart);
            double recencyRatio = daysAgo < 0 ? 0 : Math.Clamp(1 - (double)daysAgo / RecentDays, 0, 1);

            (SymbolRegular Symbol, string Label, string Value, double Ratio, string Caption)[] rings =
            {
                (SymbolRegular.Play24, Strings.Stats_Sessions, Number(sessions), sessionsRatio, string.Format(Strings.Stats_Ring_Last30Days, Number(recent))),
                (SymbolRegular.Timer24, Strings.Stats_AvgSession, Duration(stats.Average), averageRatio, string.Format(Strings.Stats_Ring_OfLongest, Percent(averageRatio))),
                (SymbolRegular.Trophy24, Strings.Stats_LongestSession, Duration(stats.Longest), longestRatio, string.Format(Strings.Stats_ShareOfPlaytime, Percent(longestRatio))),
                (SymbolRegular.Games24, Strings.Stats_Games, Number(stats.Games.Count), topShare, string.Format(Strings.Stats_Ring_TopGame, Percent(topShare))),
                (SymbolRegular.Fire24, Strings.Stats_DayStreak, string.Format(Strings.Stats_Days, stats.CurrentStreak), streakRatio, string.Format(Strings.Stats_Ring_OfBest, Percent(streakRatio))),
                (SymbolRegular.Star24, Strings.Stats_BestStreak, string.Format(Strings.Stats_Days, stats.BestStreak), bestRatio, string.Format(Strings.Stats_Ring_OfDaysPlayed, Percent(bestRatio))),
                (SymbolRegular.CalendarLtr24, Strings.Stats_DaysPlayed, Number(stats.DaysPlayed), daysRatio, string.Format(Strings.Stats_Ring_OfDaysSinceStart, Percent(daysRatio))),
                (SymbolRegular.History24, Strings.Stats_LastPlayed, daysAgo < 0 ? Duration(TimeSpan.Zero) : ShortDate(lastPlayed), recencyRatio, DaysAgoText(daysAgo)),
            };

            Color accent = AccentColor;
            _rings = rings
                .Select((ring, index) => new StatsRing(index, ring.Symbol, ring.Label, ring.Value, ring.Ratio * 100, ring.Caption, StatsRadialChart.RingColor(accent, index, rings.Length)))
                .ToList();
            LegendList.ItemsSource = _rings;
            RadialChart.SetRings(_rings);
        }

        private void RadialChart_HoverChanged(object? sender, EventArgs e)
        {
            int hover = RadialChart.HoverIndex;
            if (_rings.Count == 0)
                return;
            StatsRing ring = _rings[hover >= 0 && hover < _rings.Count ? hover : 0];
            CenterIcon.Symbol = ring.Symbol;
            CenterIcon.Foreground = ring.Brush;
            CenterValue.Text = ring.Value;
            CenterLabel.Text = ring.Label;
            CenterPercent.Text = Percent(ring.Percent / 100);
            for (int i = 0; i < _rings.Count; i++)
            {
                if (LegendList.ItemContainerGenerator.ContainerFromIndex(i) is UIElement row)
                    row.BeginAnimation(OpacityProperty, new DoubleAnimation(hover < 0 || hover == i ? 1 : 0.4, LegendFade));
            }
        }

        private void LegendRow_MouseEnter(object sender, MouseEventArgs e)
        {
            if (sender is FrameworkElement { Tag: int index })
                RadialChart.Highlight(index);
        }

        private void LegendRow_MouseLeave(object sender, MouseEventArgs e) => RadialChart.Highlight(-1);

        private static double Ratio(double part, double whole) => whole <= 0 ? 0 : Math.Clamp(part / whole, 0, 1);

        private static string DaysAgoText(int days) => days switch
        {
            < 0 => string.Empty,
            0 => Strings.Library_Today,
            1 => Strings.Library_Yesterday,
            _ => string.Format(Strings.Stats_Ring_DaysAgo, days),
        };

        private void DrawSpotlight()
        {
            if (_stats == null)
                return;
            UpdateSpotlightVisibility(PageRoot.ActualWidth);
            if (_stats.Games.Count == 0)
                return;
            PlayStatistics.GameTotal top = _stats.Games[0];
            double share = Ratio(top.Time.TotalMinutes, _stats.Total.TotalMinutes);
            SpotlightName.Text = GameName(top);
            SpotlightMeta.Text = Duration(top.Time) + " · " + JoinsText(top.Joins);
            SpotlightShare.Text = string.Format(Strings.Stats_ShareOfPlaytime, Percent(share));
            SpotlightBar.Value = share * 100;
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
                    ShareText = Percent(Ratio(game.Time.TotalMinutes, totalMinutes)),
                    MetaText = JoinsText(game.Joins) + " · " + lastPlayed + " · " + average,
                    Details = name + "\n" + Duration(game.Time) + " · " + JoinsText(game.Joins) + "\n" + lastPlayed + "\n" + average,
                    Fill = fill * 100,
                });
            }
            _gameRows = rows;
            _shownGameRows = new ObservableCollection<StatsGameRow>(rows.Take(Math.Max(FirstGameRows, _shownGameRows.Count)));
            GamesList.ItemsSource = _shownGameRows;
        }

        private async Task AddGameRowsAsync(int generation)
        {
            while (_shownGameRows.Count < _gameRows.Count)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (generation != _reloadGeneration || _released || !IsLoaded)
                    return;
                foreach (StatsGameRow row in _gameRows.Skip(_shownGameRows.Count).Take(GameRowBatch).ToList())
                    _shownGameRows.Add(row);
            }
        }

        private void ShowPictures()
        {
            if (_stats == null)
                return;
            ShowPicture(ref _avatarUrl, AccountPageCache.Find(_account.UserId)?.AvatarUrl, AccountRow.AvatarFolder, url => DynamicRenderSystem.SetLazyImageSource(AvatarImage, url));
            ShowPicture(ref _artworkUrl, ArtworkGames().Select(AccountPageCache.FindArtwork).FirstOrDefault(static url => url != null), ArtworkFolder, url => DynamicRenderSystem.SetBrushImageSource(HeroArt, url));
            ShowPicture(ref _spotlightIconUrl, _stats.Games.Count == 0 ? null : AccountPageCache.FindIcon(_stats.Games[0].UniverseId), AccountsViewModel.GameIconFolder, url => DynamicRenderSystem.SetLazyImageSource(SpotlightIcon, url));
            for (int i = 0; i < _gameRows.Count; i++)
            {
                StatsGameRow row = _gameRows[i];
                string? icon = AccountPageCache.FindIcon(row.UniverseId);
                if (icon == row.RemoteIconUrl)
                    continue;
                row.RemoteIconUrl = icon;
                row.IconUrl = icon != null && i < SavedGameIcons ? DiskImageCache.Resolve(icon, AccountsViewModel.GameIconFolder) : icon;
            }
        }

        private static void ShowPicture(ref string? shown, string? url, string folder, Action<string?> show)
        {
            if (shown == url)
                return;
            shown = url;
            show(url == null ? null : DiskImageCache.Resolve(url, folder));
        }

        private IEnumerable<long> ArtworkGames() =>
            (_stats?.Games ?? []).Select(static game => game.UniverseId).Where(static id => id > 0).Take(ArtworkCandidates);

        private async Task RefreshPicturesAsync()
        {
            const string LOG_IDENT = "StatisticsPage::RefreshPicturesAsync";
            CancellationToken token = ImageToken;
            try
            {
                await Task.WhenAll(
                    RefreshIconsAsync(),
                    RefreshAsync(AccountPageCache.RefreshArtworkAsync(ArtworkGames().ToList(), token)),
                    RefreshAsync(RefreshAvatarAsync(token))
                );
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Some pictures could not be loaded: " + ex.Message);
            }

            async Task RefreshIconsAsync()
            {
                List<long> games = _gameRows.Select(static row => row.UniverseId).ToList();
                await RefreshAsync(AccountPageCache.RefreshIconsAsync(games.Take(FirstGameRows), token));
                await RefreshAsync(AccountPageCache.RefreshIconsAsync(games, token));
            }

            async Task RefreshAsync(Task refresh)
            {
                await refresh;
                if (!token.IsCancellationRequested && !_released && !Dispatcher.HasShutdownStarted)
                    ShowPictures();
            }
        }

        private async Task RefreshAvatarAsync(CancellationToken token)
        {
            Dictionary<long, string> avatars = await SavedAccounts.GetAvatarsAsync([_account.UserId], token);
            if (avatars.TryGetValue(_account.UserId, out string? url))
                AccountPageCache.Update(_account.UserId, saved => saved with { AvatarUrl = url });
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
