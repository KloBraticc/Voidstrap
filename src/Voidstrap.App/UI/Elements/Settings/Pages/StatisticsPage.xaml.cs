using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Voidstrap.Integrations;
using Voidstrap.Resources;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages
{
    public partial class StatisticsPage : UiPage
    {
        private const string LOG_IDENT = "StatisticsPage";

        private readonly SavedAccount _account;

        private PlayStatistics? _stats;

        private int _rangeDays = 14;

        private int _rangeOffset;

        private string _pattern = "day";

        private int _reloadGeneration;

        private bool _released;

        public StatisticsPage(SavedAccount account)
        {
            _account = account;
            InitializeComponent();
            AccountText.Text = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Username : account.DisplayName;
            Loaded += OnPageLoaded;
            Unloaded += OnPageUnloaded;
        }

        public void Release()
        {
            if (_released)
                return;
            _released = true;
            _reloadGeneration++;
            PlaySessionLog.Recorded -= OnRecorded;
            Loaded -= OnPageLoaded;
            Unloaded -= OnPageUnloaded;
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            if (_released)
                return;
            PlaySessionLog.Recorded -= OnRecorded;
            PlaySessionLog.Recorded += OnRecorded;
            _ = ReloadAsync();
        }

        private void OnPageUnloaded(object sender, RoutedEventArgs e)
        {
            PlaySessionLog.Recorded -= OnRecorded;
        }

        private void OnRecorded(object? sender, long userId)
        {
            if (userId != _account.UserId || _released)
                return;
            if (Dispatcher.HasShutdownStarted)
                return;
            Dispatcher.BeginInvoke(new System.Action(() => _ = ReloadAsync()));
        }

        private async Task ReloadAsync()
        {
            int generation = ++_reloadGeneration;
            long userId = _account.UserId;
            PlayStatistics stats;
            try
            {
                stats = await Task.Run(() => new PlayStatistics(PlaySessionLog.ForAccount(userId), System.DateTime.Now));
            }
            catch (System.Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT + "::ReloadAsync", ex);
                stats = new PlayStatistics(System.Array.Empty<PlaySessionLog.Entry>(), System.DateTime.Now);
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

            bool empty = _stats.Sessions.Count == 0;
            EmptyBar.IsOpen = empty;
            EmptyBar.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            TotalText.Text = Duration(_stats.Total);
            TotalSessionsText.Text = OverSessionsText(_stats.Sessions.Count);
            SessionsText.Text = _stats.Sessions.Count.ToString(CultureInfo.CurrentCulture);
            AverageText.Text = Duration(_stats.Average);
            LongestText.Text = Duration(_stats.Longest);
            StreakText.Text = string.Format(Strings.Stats_Days, _stats.CurrentStreak);
            BestStreakText.Text = string.Format(Strings.Stats_Days, _stats.BestStreak);
            DaysPlayedText.Text = _stats.DaysPlayed.ToString(CultureInfo.CurrentCulture);
            GamesCountText.Text = _stats.Games.Count.ToString(CultureInfo.CurrentCulture);

            DrawDaily();
            DrawPattern();
            DrawLengths();
            DrawGames();
        }

        public static string Duration(System.TimeSpan time)
        {
            if (time <= System.TimeSpan.Zero)
                return string.Format(Strings.Stats_Duration_Minutes, 0);
            if (time.TotalMinutes < 1)
                return Strings.Stats_Duration_UnderMinute;
            if (time.TotalHours < 1)
                return string.Format(Strings.Stats_Duration_Minutes, (int)time.TotalMinutes);
            if (time.TotalHours < 100)
                return string.Format(Strings.Stats_Duration_HoursMinutes, (int)time.TotalHours, time.Minutes);
            return string.Format(Strings.Stats_Duration_Hours, (int)time.TotalHours);
        }

        private static string ShortDuration(System.TimeSpan time)
        {
            if (time.TotalMinutes < 60)
                return string.Format(Strings.Stats_Duration_Minutes, (int)time.TotalMinutes);
            return string.Format(Strings.Stats_Duration_Hours, (int)time.TotalHours);
        }

        private static string OverSessionsText(int sessions)
        {
            return sessions == 1 ? Strings.Stats_OverSessions_One : string.Format(Strings.Stats_OverSessions, sessions);
        }

        private static string LengthText(int sessions)
        {
            return sessions == 1 ? Strings.Stats_SessionLength_Description_One : string.Format(Strings.Stats_SessionLength_Description, sessions);
        }

        private static string JoinsText(int joins)
        {
            return joins == 1 ? Strings.Stats_Join : string.Format(Strings.Stats_Joins, joins);
        }

        private static string GamesDescription(int games, int joins)
        {
            if (games == 1)
                return string.Format(Strings.Stats_Games_Description_One, JoinsText(joins));
            if (joins == 1)
                return string.Format(Strings.Stats_Games_Description_OneJoin, games);
            return string.Format(Strings.Stats_Games_Description, games, joins);
        }

        private void DrawDaily()
        {
            if (_stats == null)
                return;
            System.DateTime last = System.DateTime.Today.AddDays(-_rangeOffset * _rangeDays);
            System.DateTime first = last.AddDays(1 - _rangeDays);
            List<(string Label, double Value, string Tip)> bars = new();
            double total = 0;
            int labelEvery = _rangeDays <= 14 ? 1 : _rangeDays <= 30 ? 3 : 10;
            for (int i = 0; i < _rangeDays; i++)
            {
                System.DateTime day = first.AddDays(i);
                double minutes = _stats.MinutesOn(day);
                total += minutes;
                string date = day.ToString("MMM d", CultureInfo.CurrentCulture);
                bars.Add((i % labelEvery == 0 ? date : string.Empty, minutes, date + " · " + Duration(System.TimeSpan.FromMinutes(minutes))));
            }
            DailySubtitle.Text = Duration(System.TimeSpan.FromMinutes(total)) + " · "
                + string.Format(
                    Strings.Stats_Range_To,
                    first.ToString("MMM d", CultureInfo.CurrentCulture),
                    last.ToString("MMM d", CultureInfo.CurrentCulture));
            DrawBars(DailyChart, bars);
            SetSelected(TwoWeeksButton, _rangeDays == 14);
            SetSelected(MonthButton, _rangeDays == 30);
            SetSelected(ThreeMonthsButton, _rangeDays == 90);
            LaterButton.IsEnabled = _rangeOffset > 0;
            EarliestButton.IsEnabled = _stats.FirstDay is System.DateTime firstPlayed && firstPlayed < first;
        }

        private void DrawPattern()
        {
            if (_stats == null)
                return;
            DateTimeFormatInfo format = CultureInfo.CurrentCulture.DateTimeFormat;
            List<(string, double, string)> bars = new();
            switch (_pattern)
            {
                case "hour":
                    for (int hour = 0; hour < 24; hour++)
                    {
                        string label = new System.DateTime(2000, 1, 1, hour, 0, 0).ToString("HH", CultureInfo.CurrentCulture);
                        double minutes = _stats.MinutesByHour[hour];
                        bars.Add((hour % 3 == 0 ? label : string.Empty, minutes, label + ":00 · " + Duration(System.TimeSpan.FromMinutes(minutes))));
                    }
                    break;
                case "month":
                    for (int month = 0; month < 12; month++)
                    {
                        double minutes = _stats.MinutesByMonth[month];
                        bars.Add((format.AbbreviatedMonthNames[month], minutes, format.MonthNames[month] + " · " + Duration(System.TimeSpan.FromMinutes(minutes))));
                    }
                    break;
                default:
                    for (int day = 0; day < 7; day++)
                    {
                        int index = (day + 1) % 7;
                        double minutes = _stats.MinutesByWeekday[day];
                        bars.Add((format.AbbreviatedDayNames[index], minutes, format.DayNames[index] + " · " + Duration(System.TimeSpan.FromMinutes(minutes))));
                    }
                    break;
            }
            DrawBars(PatternChart, bars);
            SetSelected(HourButton, _pattern == "hour");
            SetSelected(DayButton, _pattern == "day");
            SetSelected(MonthPatternButton, _pattern == "month");
        }

        private void DrawLengths()
        {
            if (_stats == null)
                return;
            IReadOnlyList<int> counts = _stats.SessionsByLength;
            (System.TimeSpan Up, string _)[] buckets = PlayStatistics.LengthBuckets;
            List<(string, double, string)> bars = new();
            for (int i = 0; i < buckets.Length; i++)
            {
                string label;
                if (i == 0)
                    label = string.Format(Strings.Stats_Length_LessThan, ShortDuration(buckets[0].Up));
                else if (i == buckets.Length - 1)
                    label = string.Format(Strings.Stats_Length_MoreThan, ShortDuration(buckets[i - 1].Up));
                else
                    label = string.Format(Strings.Stats_Length_Between, ShortDuration(buckets[i - 1].Up), ShortDuration(buckets[i].Up));
                bars.Add((label, counts[i], label + " · " + counts[i].ToString(CultureInfo.CurrentCulture)));
            }
            LengthSubtitle.Text = LengthText(_stats.Sessions.Count);
            DrawBars(LengthChart, bars, countAxis: true, wrapLabels: true);
        }

        private void DrawGames()
        {
            if (_stats == null)
                return;
            GamesList.Children.Clear();
            IReadOnlyList<PlayStatistics.GameTotal> games = _stats.Games;
            GamesSubtitle.Text = GamesDescription(games.Count, games.Sum(game => game.Joins));
            double longest = games.Count == 0 ? 1 : System.Math.Max(1, games[0].Time.TotalMinutes);
            foreach (PlayStatistics.GameTotal game in games)
            {
                Grid row = new() { Margin = new Thickness(0, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                string name = string.IsNullOrWhiteSpace(game.Name) ? Strings.Stats_UnknownGame : game.Name;
                TextBlock label = new()
                {
                    Text = name,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 12, 0),
                    ToolTip = name,
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
                Grid track = new() { Height = 10, VerticalAlignment = VerticalAlignment.Center };
                Border back = new() { CornerRadius = new CornerRadius(5) };
                back.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
                Border fill = new() { CornerRadius = new CornerRadius(5) };
                fill.SetResourceReference(Border.BackgroundProperty, "SystemAccentColorPrimaryBrush");
                double share = longest <= 0 ? 0 : game.Time.TotalMinutes / longest;
                share = System.Math.Clamp(share, 0, 1);
                if (share > 0 && share < 0.01)
                    share = 0.01;
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
                track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
                Grid.SetColumnSpan(back, 2);
                Grid.SetColumn(fill, 1);
                track.Children.Add(back);
                track.Children.Add(fill);
                TextBlock time = new()
                {
                    Text = Duration(game.Time) + " · " + JoinsText(game.Joins),
                    FontSize = 12,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                time.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                Grid.SetColumn(track, 1);
                Grid.SetColumn(time, 2);
                row.Children.Add(label);
                row.Children.Add(track);
                row.Children.Add(time);
                GamesList.Children.Add(row);
            }
        }

        private static void DrawBars(Grid host, IReadOnlyList<(string Label, double Value, string Tip)> bars, bool countAxis = false, bool wrapLabels = false)
        {
            host.Children.Clear();
            host.ColumnDefinitions.Clear();
            host.RowDefinitions.Clear();
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            double max = bars.Count == 0 ? 0 : bars.Max(bar => bar.Value);

            DockPanel axisPanel = new() { LastChildFill = false, Margin = new Thickness(0, 0, 8, 0) };
            TextBlock top = AxisText(max <= 0 ? string.Empty : countAxis ? ((int)max).ToString(CultureInfo.CurrentCulture) : Duration(System.TimeSpan.FromMinutes(max)));
            TextBlock bottom = AxisText(countAxis ? "0" : Duration(System.TimeSpan.Zero));
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            axisPanel.Children.Add(top);
            axisPanel.Children.Add(bottom);
            host.Children.Add(axisPanel);

            for (int i = 0; i < bars.Count; i++)
            {
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                (string label, double value, string tip) = bars[i];
                Grid slot = new() { Background = Brushes.Transparent, ToolTip = tip, Margin = new Thickness(2, 0, 2, 0) };
                Border track = new() { CornerRadius = new CornerRadius(3), Opacity = 0.35 };
                track.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
                Border bar = new() { CornerRadius = new CornerRadius(3), MaxWidth = 34, VerticalAlignment = VerticalAlignment.Stretch };
                bar.SetResourceReference(Border.BackgroundProperty, "SystemAccentColorPrimaryBrush");
                double share = max <= 0 ? 0 : System.Math.Clamp(value / max, 0, 1);
                if (share > 0 && share < 0.02)
                    share = 0.02;
                slot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - share, GridUnitType.Star) });
                slot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(share, GridUnitType.Star) });
                Grid.SetRowSpan(track, 2);
                Grid.SetRow(bar, 1);
                slot.Children.Add(track);
                slot.Children.Add(bar);
                Grid.SetColumn(slot, i + 1);
                host.Children.Add(slot);

                TextBlock text = AxisText(label);
                text.HorizontalAlignment = HorizontalAlignment.Center;
                text.TextAlignment = TextAlignment.Center;
                text.Margin = new Thickness(0, 6, 0, 0);
                if (wrapLabels)
                {
                    text.TextWrapping = TextWrapping.Wrap;
                    text.MaxWidth = 64;
                }
                else
                {
                    text.TextTrimming = TextTrimming.None;
                }
                Grid.SetColumn(text, i + 1);
                Grid.SetRow(text, 1);
                host.Children.Add(text);
            }
        }

        private static TextBlock AxisText(string text)
        {
            TextBlock block = new() { Text = text, FontSize = 11 };
            block.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
            return block;
        }

        private static void SetSelected(Wpf.Ui.Controls.Button button, bool selected)
        {
            button.Appearance = selected ? Wpf.Ui.Common.ControlAppearance.Primary : Wpf.Ui.Common.ControlAppearance.Secondary;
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
