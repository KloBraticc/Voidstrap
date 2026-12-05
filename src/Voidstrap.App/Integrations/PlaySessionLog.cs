using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using Voidstrap.Models.Entities;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

// Keeps every finished game session per Roblox account (start, end, game) so
// the account Statistics page can show playtime over time. ActivityWatcher
// finishes sessions the same way on Windows, macOS and Linux, so this works on
// every platform Voidstrap tracks activity on.
public static class PlaySessionLog
{
    private const int MaxStoreBytes = 32 * 1024 * 1024;
    private const int MaxEntriesPerAccount = 20000;
    private static readonly TimeSpan ShortestSession = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestSession = TimeSpan.FromDays(2);
    private static readonly object Gate = new();

    public sealed class Entry
    {
        [JsonPropertyName("s")]
        public long Start { get; set; }

        [JsonPropertyName("e")]
        public long End { get; set; }

        [JsonPropertyName("p")]
        public long PlaceId { get; set; }

        [JsonPropertyName("u")]
        public long UniverseId { get; set; }

        [JsonPropertyName("n")]
        public string Name { get; set; } = string.Empty;

        [JsonIgnore]
        public DateTimeOffset StartUtc => DateTimeOffset.FromUnixTimeSeconds(Start);

        [JsonIgnore]
        public DateTimeOffset EndUtc => DateTimeOffset.FromUnixTimeSeconds(End);
    }

    public sealed class StoreData
    {
        public Dictionary<string, List<Entry>> Accounts { get; set; } = new();
    }

    public static event EventHandler<long>? Recorded;

    private static string FilePath => Path.Combine(Paths.Library, "PlaySessions.json");

    public static void Record(ActivityData session)
    {
        try
        {
            if (session.UserId <= 0 || session.PlaceId <= 0 || session.TimeJoined == default)
                return;
            DateTimeOffset start = new DateTimeOffset(session.TimeJoined.ToUniversalTime(), TimeSpan.Zero);
            DateTimeOffset end = new DateTimeOffset((session.TimeLeft ?? DateTime.Now).ToUniversalTime(), TimeSpan.Zero);
            TimeSpan length = end - start;
            if (length < ShortestSession || length > LongestSession)
                return;
            Entry entry = new()
            {
                Start = start.ToUnixTimeSeconds(),
                End = end.ToUnixTimeSeconds(),
                PlaceId = session.PlaceId,
                UniverseId = session.UniverseId,
                Name = session.GameName,
            };
            lock (Gate)
            {
                StoreData data = ReadCore();
                string key = session.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!data.Accounts.TryGetValue(key, out List<Entry>? entries))
                    data.Accounts[key] = entries = new List<Entry>();
                entries.Add(entry);
                if (entries.Count > MaxEntriesPerAccount)
                    entries.RemoveRange(0, entries.Count - MaxEntriesPerAccount);
                JsonFile.SerializeAtomic(FilePath, data);
            }
            Recorded?.Invoke(null, session.UserId);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("PlaySessionLog", "The play session could not be saved: " + ex.Message);
        }
    }

    public static IReadOnlyList<Entry> ForAccount(long userId)
    {
        if (userId <= 0)
            return Array.Empty<Entry>();
        lock (Gate)
        {
            StoreData data = ReadCore();
            return data.Accounts.TryGetValue(userId.ToString(System.Globalization.CultureInfo.InvariantCulture), out List<Entry>? entries)
                ? entries.Where(entry => entry.End > entry.Start).OrderBy(entry => entry.Start).ToList()
                : Array.Empty<Entry>();
        }
    }

    private static StoreData ReadCore()
    {
        try
        {
            if (!File.Exists(FilePath) || new FileInfo(FilePath).Length > MaxStoreBytes)
                return new StoreData();
            StoreData data = JsonFile.Deserialize<StoreData>(FilePath, JsonOptions.Tolerant, MaxStoreBytes);
            data.Accounts ??= new Dictionary<string, List<Entry>>();
            return data;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("PlaySessionLog", "The play session log could not be read: " + ex.Message);
            return new StoreData();
        }
    }
}
