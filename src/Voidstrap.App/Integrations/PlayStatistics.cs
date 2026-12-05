using System;
using System.Collections.Generic;
using System.Linq;

namespace Voidstrap.Integrations;

// Works out the numbers on the account Statistics page from the raw session
// log. Back to back sessions (a teleport, a rejoin within a minute and a half)
// count as one session, and playtime that crosses midnight is split between
// the days it belongs to.
public sealed class PlayStatistics
{
    private static readonly TimeSpan JoinGap = TimeSpan.FromSeconds(90);

    public sealed record Session(DateTime Start, DateTime End)
    {
        public TimeSpan Length => End - Start;
    }

    public sealed record GameTotal(long UniverseId, string Name, TimeSpan Time, int Joins);

    private readonly IReadOnlyList<PlaySessionLog.Entry> _entries;
    private readonly Dictionary<DateTime, double> _minutesByDay = new();
    private readonly double[] _minutesByHour = new double[24];
    private readonly double[] _minutesByWeekday = new double[7];
    private readonly double[] _minutesByMonth = new double[12];

    public IReadOnlyList<Session> Sessions { get; }

    public TimeSpan Total { get; }

    public TimeSpan Average => Sessions.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Total.Ticks / Sessions.Count);

    public TimeSpan Longest => Sessions.Count == 0 ? TimeSpan.Zero : Sessions.Max(session => session.Length);

    public int DaysPlayed => _minutesByDay.Count(day => day.Value > 0);

    public int CurrentStreak { get; }

    public int BestStreak { get; }

    public IReadOnlyList<GameTotal> Games { get; }

    public DateTime? FirstDay => _minutesByDay.Count == 0 ? null : _minutesByDay.Keys.Min();

    public PlayStatistics(IReadOnlyList<PlaySessionLog.Entry> entries, DateTime today)
    {
        _entries = entries;
        List<Session> sessions = new();
        foreach (PlaySessionLog.Entry entry in entries.OrderBy(entry => entry.Start))
        {
            DateTime start = entry.StartUtc.LocalDateTime;
            DateTime end = entry.EndUtc.LocalDateTime;
            if (sessions.Count > 0 && start - sessions[^1].End <= JoinGap)
            {
                Session last = sessions[^1];
                sessions[^1] = last with { End = end > last.End ? end : last.End };
            }
            else
            {
                sessions.Add(new Session(start, end));
            }
            AddSpread(start, end);
        }
        Sessions = sessions;
        Total = TimeSpan.FromTicks(sessions.Sum(session => session.Length.Ticks));

        Games = entries
            .GroupBy(entry => entry.UniverseId > 0 ? entry.UniverseId : -entry.PlaceId)
            .Select(group => new GameTotal(
                group.Key,
                group.OrderByDescending(entry => entry.End).Select(entry => entry.Name).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name)) ?? string.Empty,
                TimeSpan.FromSeconds(group.Sum(entry => entry.End - entry.Start)),
                group.Count()))
            .OrderByDescending(game => game.Time)
            .ToList();

        HashSet<DateTime> played = _minutesByDay.Where(day => day.Value > 0).Select(day => day.Key).ToHashSet();
        int best = 0;
        foreach (DateTime day in played.OrderBy(day => day))
        {
            if (played.Contains(day.AddDays(-1)))
                continue;
            int run = 0;
            while (played.Contains(day.AddDays(run)))
                run++;
            best = Math.Max(best, run);
        }
        BestStreak = best;
        DateTime from = played.Contains(today.Date) ? today.Date : today.Date.AddDays(-1);
        int current = 0;
        while (played.Contains(from.AddDays(-current)))
            current++;
        CurrentStreak = current;
    }

    private void AddSpread(DateTime start, DateTime end)
    {
        DateTime cursor = start;
        while (cursor < end)
        {
            DateTime nextHour = new DateTime(cursor.Year, cursor.Month, cursor.Day, cursor.Hour, 0, 0, cursor.Kind).AddHours(1);
            DateTime pieceEnd = nextHour < end ? nextHour : end;
            double minutes = (pieceEnd - cursor).TotalMinutes;
            DateTime day = cursor.Date;
            _minutesByDay[day] = (_minutesByDay.TryGetValue(day, out double sum) ? sum : 0) + minutes;
            _minutesByHour[cursor.Hour] += minutes;
            _minutesByWeekday[((int)cursor.DayOfWeek + 6) % 7] += minutes;
            _minutesByMonth[cursor.Month - 1] += minutes;
            cursor = pieceEnd;
        }
    }

    public double MinutesOn(DateTime day) => _minutesByDay.TryGetValue(day.Date, out double minutes) ? minutes : 0;

    public IReadOnlyList<double> MinutesByHour => _minutesByHour;

    // Monday first.
    public IReadOnlyList<double> MinutesByWeekday => _minutesByWeekday;

    public IReadOnlyList<double> MinutesByMonth => _minutesByMonth;

    public static readonly (TimeSpan Up, string Key)[] LengthBuckets =
    [
        (TimeSpan.FromMinutes(15), "<15m"),
        (TimeSpan.FromMinutes(30), "15m-30m"),
        (TimeSpan.FromHours(1), "30m-1h"),
        (TimeSpan.FromHours(2), "1h-2h"),
        (TimeSpan.FromHours(4), "2h-4h"),
        (TimeSpan.MaxValue, "4h+"),
    ];

    public IReadOnlyList<int> SessionsByLength
    {
        get
        {
            int[] counts = new int[LengthBuckets.Length];
            foreach (Session session in Sessions)
            {
                for (int i = 0; i < LengthBuckets.Length; i++)
                {
                    if (session.Length < LengthBuckets[i].Up)
                    {
                        counts[i]++;
                        break;
                    }
                }
            }
            return counts;
        }
    }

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
