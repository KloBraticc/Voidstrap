using System;
using System.Collections.Generic;
using System.Linq;

namespace Voidstrap.Integrations;

public sealed class PlayStatistics
{
    private const long JoinGapSeconds = 90;

    public sealed record Session(DateTime Start, DateTime End)
    {
        public TimeSpan Length => End > Start ? End - Start : TimeSpan.Zero;
    }

    public sealed record GameTotal(long UniverseId, string Name, TimeSpan Time, int Joins, DateTime LastPlayed, TimeSpan AveragePerJoin);

    private readonly Dictionary<DateTime, double> _minutesByDay = new();
    private readonly Dictionary<DateTime, int> _sessionsByDay = new();
    private readonly Dictionary<DateTime, string> _gameByDay = new();
    private readonly double[] _minutesByHour = new double[24];
    private readonly double[] _minutesByWeekday = new double[7];
    private readonly double[] _minutesByMonth = new double[12];
    private readonly int[] _sessionsByHour = new int[24];
    private readonly int[] _sessionsByWeekday = new int[7];
    private readonly int[] _sessionsByMonth = new int[12];
    private readonly int[] _sessionsByLength = new int[LengthBuckets.Length];

    public IReadOnlyList<Session> Sessions { get; }

    public TimeSpan Total { get; }

    public TimeSpan Average { get; }

    public TimeSpan Longest { get; }

    public int DaysPlayed { get; }

    public int CurrentStreak { get; }

    public int BestStreak { get; }

    public IReadOnlyList<GameTotal> Games { get; }

    public DateTime? FirstDay { get; }

    public int PeakHour { get; }

    public int FavoriteWeekday { get; }

    public DateTime? MostActiveDay { get; }

    public double MostActiveDayMinutes { get; }

    public PlayStatistics(IReadOnlyList<PlaySessionLog.Entry> entries, DateTime today)
    {
        List<PlaySessionLog.Entry> ordered = (entries ?? Array.Empty<PlaySessionLog.Entry>())
            .Where(entry => entry.End > entry.Start)
            .OrderBy(entry => entry.Start)
            .ToList();

        List<(long Start, long End)> merged = new();
        foreach (PlaySessionLog.Entry entry in ordered)
        {
            if (merged.Count > 0 && entry.Start - merged[^1].End <= JoinGapSeconds)
            {
                (long start, long end) = merged[^1];
                merged[^1] = (start, Math.Max(end, entry.End));
            }
            else
            {
                merged.Add((entry.Start, entry.End));
            }
        }

        List<Session> sessions = new(merged.Count);
        long totalSessionSeconds = 0;
        long longestSeconds = 0;
        foreach ((long start, long end) in merged)
        {
            DateTime localStart = ToLocal(start);
            sessions.Add(new Session(localStart, ToLocal(end)));
            long length = end - start;
            totalSessionSeconds += length;
            longestSeconds = Math.Max(longestSeconds, length);
            DateTime day = localStart.Date;
            _sessionsByDay[day] = (_sessionsByDay.TryGetValue(day, out int count) ? count : 0) + 1;
            _sessionsByHour[localStart.Hour]++;
            _sessionsByWeekday[WeekdayIndex(localStart)]++;
            _sessionsByMonth[localStart.Month - 1]++;
            TimeSpan span = TimeSpan.FromSeconds(length);
            for (int i = 0; i < LengthBuckets.Length; i++)
            {
                if (span < LengthBuckets[i].Up)
                {
                    _sessionsByLength[i]++;
                    break;
                }
            }
        }
        Sessions = sessions;
        Longest = TimeSpan.FromSeconds(longestSeconds);

        Dictionary<DateTime, Dictionary<long, double>> gameMinutesByDay = new();
        Dictionary<long, long> placeUniverse = new();
        foreach (PlaySessionLog.Entry entry in ordered)
        {
            if (entry.PlaceId > 0 && entry.UniverseId > 0)
                placeUniverse[entry.PlaceId] = entry.UniverseId;
        }

        long coveredEnd = long.MinValue;
        foreach (PlaySessionLog.Entry entry in ordered)
        {
            long start = Math.Max(entry.Start, coveredEnd);
            coveredEnd = Math.Max(coveredEnd, entry.End);
            if (start >= entry.End)
                continue;
            AddSpread(start, entry.End, ResolveKey(entry, placeUniverse), gameMinutesByDay);
        }

        double totalMinutes = _minutesByDay.Values.Sum();
        Total = TimeSpan.FromMinutes(totalMinutes);
        Average = sessions.Count == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)totalSessionSeconds / sessions.Count);

        List<IGrouping<long, PlaySessionLog.Entry>> groups = ordered.GroupBy(entry => ResolveKey(entry, placeUniverse)).ToList();
        Dictionary<long, string> names = new();
        List<GameTotal> games = new(groups.Count);
        foreach (IGrouping<long, PlaySessionLog.Entry> group in groups)
        {
            string name = group
                .OrderByDescending(entry => entry.End)
                .Select(entry => entry.Name)
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
            names[group.Key] = name;
            TimeSpan time = GameTime(group);
            int joins = group.Count();
            games.Add(new GameTotal(
                group.Key,
                name,
                time,
                joins,
                ToLocal(group.Max(entry => entry.End)),
                joins == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(time.Ticks / joins)));
        }
        Games = games.OrderByDescending(game => game.Time).ToList();

        foreach (KeyValuePair<DateTime, Dictionary<long, double>> day in gameMinutesByDay)
        {
            long top = day.Value.OrderByDescending(pair => pair.Value).First().Key;
            if (names.TryGetValue(top, out string? name) && !string.IsNullOrWhiteSpace(name))
                _gameByDay[day.Key] = name;
        }

        List<DateTime> played = _minutesByDay.Where(day => day.Value > 0).Select(day => day.Key).OrderBy(day => day).ToList();
        DaysPlayed = played.Count;
        FirstDay = played.Count == 0 ? null : played[0];

        int best = 0;
        int run = 0;
        for (int i = 0; i < played.Count; i++)
        {
            run = i > 0 && played[i - 1].AddDays(1) == played[i] ? run + 1 : 1;
            best = Math.Max(best, run);
        }
        BestStreak = best;

        HashSet<DateTime> playedSet = played.ToHashSet();
        DateTime from = playedSet.Contains(today.Date) ? today.Date : today.Date.AddDays(-1);
        int current = 0;
        while (playedSet.Contains(from.AddDays(-current)))
            current++;
        CurrentStreak = current;

        PeakHour = totalMinutes > 0 ? MaxIndex(_minutesByHour) : -1;
        FavoriteWeekday = totalMinutes > 0 ? MaxIndex(_minutesByWeekday) : -1;
        if (played.Count > 0)
        {
            KeyValuePair<DateTime, double> top = _minutesByDay.OrderByDescending(day => day.Value).ThenBy(day => day.Key).First();
            MostActiveDay = top.Key;
            MostActiveDayMinutes = top.Value;
        }
    }

    private static DateTime ToLocal(long unixSeconds) => DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime;

    private static int WeekdayIndex(DateTime time) => ((int)time.DayOfWeek + 6) % 7;

    private static int MaxIndex(double[] values)
    {
        int index = 0;
        for (int i = 1; i < values.Length; i++)
        {
            if (values[i] > values[index])
                index = i;
        }
        return index;
    }

    private static long ResolveKey(PlaySessionLog.Entry entry, Dictionary<long, long> placeUniverse)
    {
        if (entry.UniverseId > 0)
            return entry.UniverseId;
        if (entry.PlaceId > 0 && placeUniverse.TryGetValue(entry.PlaceId, out long universeId))
            return universeId;
        return -entry.PlaceId;
    }

    private static TimeSpan GameTime(IEnumerable<PlaySessionLog.Entry> group)
    {
        long coveredEnd = long.MinValue;
        long seconds = 0;
        foreach (PlaySessionLog.Entry entry in group.OrderBy(entry => entry.Start))
        {
            long start = Math.Max(entry.Start, coveredEnd);
            coveredEnd = Math.Max(coveredEnd, entry.End);
            if (start < entry.End)
                seconds += entry.End - start;
        }
        return TimeSpan.FromSeconds(seconds);
    }

    private void AddSpread(long startUnix, long endUnix, long gameKey, Dictionary<DateTime, Dictionary<long, double>> gameMinutesByDay)
    {
        DateTimeOffset cursor = DateTimeOffset.FromUnixTimeSeconds(startUnix);
        DateTimeOffset end = DateTimeOffset.FromUnixTimeSeconds(endUnix);
        while (cursor < end)
        {
            DateTime local = cursor.ToLocalTime().DateTime;
            TimeSpan toNextHour = TimeSpan.FromHours(1) - new TimeSpan(0, local.Minute, local.Second);
            DateTimeOffset pieceEnd = cursor + toNextHour < end ? cursor + toNextHour : end;
            double minutes = (pieceEnd - cursor).TotalMinutes;
            DateTime day = local.Date;
            _minutesByDay[day] = (_minutesByDay.TryGetValue(day, out double sum) ? sum : 0) + minutes;
            _minutesByHour[local.Hour] += minutes;
            _minutesByWeekday[WeekdayIndex(local)] += minutes;
            _minutesByMonth[local.Month - 1] += minutes;
            if (!gameMinutesByDay.TryGetValue(day, out Dictionary<long, double>? perGame))
                gameMinutesByDay[day] = perGame = new Dictionary<long, double>();
            perGame[gameKey] = (perGame.TryGetValue(gameKey, out double gameSum) ? gameSum : 0) + minutes;
            cursor = pieceEnd;
        }
    }

    public double MinutesOn(DateTime day) => _minutesByDay.TryGetValue(day.Date, out double minutes) ? minutes : 0;

    public int SessionsOn(DateTime day) => _sessionsByDay.TryGetValue(day.Date, out int count) ? count : 0;

    public string GameOn(DateTime day) => _gameByDay.TryGetValue(day.Date, out string? name) ? name : string.Empty;

    public IReadOnlyList<double> MinutesByHour => _minutesByHour;

    public IReadOnlyList<double> MinutesByWeekday => _minutesByWeekday;

    public IReadOnlyList<double> MinutesByMonth => _minutesByMonth;

    public IReadOnlyList<int> SessionsByHour => _sessionsByHour;

    public IReadOnlyList<int> SessionsByWeekday => _sessionsByWeekday;

    public IReadOnlyList<int> SessionsByMonth => _sessionsByMonth;

    public static readonly (TimeSpan Up, string Key)[] LengthBuckets =
    [
        (TimeSpan.FromMinutes(15), "<15m"),
        (TimeSpan.FromMinutes(30), "15m-30m"),
        (TimeSpan.FromHours(1), "30m-1h"),
        (TimeSpan.FromHours(2), "1h-2h"),
        (TimeSpan.FromHours(4), "2h-4h"),
        (TimeSpan.MaxValue, "4h+"),
    ];

    public IReadOnlyList<int> SessionsByLength => _sessionsByLength;

    public static string FormatDuration(TimeSpan time)
    {
        if (time.TotalMinutes < 1)
            return "0m";
        if (time.TotalHours < 1)
            return ((int)time.TotalMinutes) + "m";
        if (time.TotalHours < 100)
            return ((int)time.TotalHours) + "h " + time.Minutes + "m";
        return ((int)time.TotalHours) + "h";
    }
}
