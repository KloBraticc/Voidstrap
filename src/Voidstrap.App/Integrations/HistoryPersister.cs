using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Extensions;
using Voidstrap.Models.Entities;
using Voidstrap.Utility;

namespace Voidstrap.Integrations;

public static class PlayTimeStore
{
    private const int MaxStoreBytes = 16777216;

    private const int MaxUniverseEntries = 2000;

    private const int MaxSessionEntries = 500;

    private static readonly object _lock = new object();

    private static readonly string _filePath = Paths.PlayTimeStore;

    public sealed class UniverseTime
    {
        public double Minutes { get; set; }

        public DateTime? LastPlayed { get; set; }
    }

    public sealed class StoreData
    {
        public Dictionary<long, UniverseTime> Universes { get; set; } = new();

        public Dictionary<string, double> Sessions { get; set; } = new();

        public Dictionary<string, DateTime> SessionSeen { get; set; } = new();
    }

    public static StoreData Read()
    {
        lock (_lock)
        {
            return ReadCore();
        }
    }

    private static StoreData ReadCore()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new StoreData();
            }
            if (new FileInfo(_filePath).Length > MaxStoreBytes)
            {
                return new StoreData();
            }
            StoreData data = JsonFile.Deserialize<StoreData>(_filePath, JsonOptions.Tolerant, MaxStoreBytes);
            data.Universes = (data.Universes ?? new Dictionary<long, UniverseTime>())
                .Where((KeyValuePair<long, UniverseTime> item) => item.Key > 0 && item.Value != null)
                .OrderByDescending((KeyValuePair<long, UniverseTime> item) => item.Value.LastPlayed ?? DateTime.MinValue)
                .Take(MaxUniverseEntries)
                .ToDictionary((KeyValuePair<long, UniverseTime> item) => item.Key, (KeyValuePair<long, UniverseTime> item) => item.Value);
            data.SessionSeen ??= new Dictionary<string, DateTime>();
            data.Sessions = (data.Sessions ?? new Dictionary<string, double>())
                .Where(item => !string.IsNullOrWhiteSpace(item.Key))
                .OrderByDescending(item => data.SessionSeen.TryGetValue(item.Key, out DateTime seen) ? seen : DateTime.MinValue)
                .Take(MaxSessionEntries)
                .ToDictionary(item => item.Key, item => item.Value);
            data.SessionSeen = data
                .SessionSeen.Where(item => data.Sessions.ContainsKey(item.Key))
                .ToDictionary(item => item.Key, item => item.Value);
            return data;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("PlayTimeStore", "Read failed: " + ex.Message);
            return new StoreData();
        }
    }

    public static void RemoveUniverse(long universeId, IEnumerable<string>? sessionKeys = null)
    {
        lock (_lock)
        {
            try
            {
                StoreData data = ReadCore();
                bool changed = data.Universes.Remove(universeId);
                if (sessionKeys != null)
                {
                    foreach (string key in sessionKeys)
                    {
                        if (data.Sessions.Remove(key) | data.SessionSeen.Remove(key))
                        {
                            changed = true;
                        }
                        foreach (
                            string matchingKey in data
                                .Sessions.Keys.Where(candidate => candidate.StartsWith(key + "_", StringComparison.Ordinal))
                                .ToArray()
                        )
                        {
                            data.Sessions.Remove(matchingKey);
                            data.SessionSeen.Remove(matchingKey);
                            changed = true;
                        }
                    }
                }
                if (changed)
                {
                    Directory.CreateDirectory(Paths.Library);
                    JsonFile.SerializeAtomic(_filePath, data, JsonOptions.Indented);
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("PlayTimeStore", "Remove failed: " + ex.Message);
            }
        }
    }

    public static void MergeRemote(Dictionary<long, UniverseTime> remote, bool replace)
    {
        lock (_lock)
        {
            try
            {
                StoreData data = ReadCore();
                bool changed = false;
                if (replace && data.Universes.Count > 0)
                {
                    data.Universes.Clear();
                    changed = true;
                }
                foreach (KeyValuePair<long, UniverseTime> kv in remote)
                {
                    if (kv.Key <= 0 || kv.Value == null)
                    {
                        continue;
                    }
                    if (!data.Universes.TryGetValue(kv.Key, out UniverseTime? entry))
                    {
                        data.Universes[kv.Key] = new UniverseTime { Minutes = kv.Value.Minutes, LastPlayed = kv.Value.LastPlayed };
                        changed = true;
                        continue;
                    }
                    if (kv.Value.Minutes > entry.Minutes)
                    {
                        entry.Minutes = kv.Value.Minutes;
                        changed = true;
                    }
                    if (kv.Value.LastPlayed.HasValue && (!entry.LastPlayed.HasValue || kv.Value.LastPlayed.Value > entry.LastPlayed.Value))
                    {
                        entry.LastPlayed = kv.Value.LastPlayed;
                        changed = true;
                    }
                }
                if (changed)
                {
                    Directory.CreateDirectory(Paths.Library);
                    JsonFile.SerializeAtomic(_filePath, data, JsonOptions.Indented);
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("PlayTimeStore", "MergeRemote failed: " + ex.Message);
            }
        }
    }

    public static void Accumulate(IEnumerable<ActivityData> sessions, string? liveKey = null)
    {
        lock (_lock)
        {
            try
            {
                StoreData data = ReadCore();
                bool changed = false;
                foreach (ActivityData session in sessions)
                {
                    if (session == null || session.UniverseId == 0)
                    {
                        continue;
                    }
                    string key = GetSessionKey(session);
                    if (!data.Universes.TryGetValue(session.UniverseId, out UniverseTime? entry))
                    {
                        entry = new UniverseTime();
                        data.Universes[session.UniverseId] = entry;
                        changed = true;
                    }
                    DateTime? end = session.TimeLeft;
                    if (!end.HasValue && liveKey != null && key == liveKey && session.TimeJoined != default)
                    {
                        end = DateTime.Now;
                    }
                    DateTime seen = end ?? session.TimeJoined;
                    if (seen != default && (entry.LastPlayed == null || seen > entry.LastPlayed.Value))
                    {
                        entry.LastPlayed = seen;
                        changed = true;
                    }
                    if (!end.HasValue || end.Value <= session.TimeJoined)
                    {
                        continue;
                    }
                    double minutes = Math.Min((end.Value - session.TimeJoined).TotalMinutes, 1440.0);
                    double counted = data.Sessions.TryGetValue(key, out double c) ? c : 0.0;
                    if (minutes > counted)
                    {
                        entry.Minutes += minutes - counted;
                        data.Sessions[key] = minutes;
                        changed = true;
                    }
                    DateTime now = DateTime.UtcNow;
                    if (!data.SessionSeen.TryGetValue(key, out DateTime lastSeen) || now - lastSeen > TimeSpan.FromMinutes(1))
                    {
                        data.SessionSeen[key] = now;
                        changed = true;
                    }
                }
                string[] stale = data
                    .Sessions.Keys.OrderByDescending(key => data.SessionSeen.TryGetValue(key, out DateTime seen) ? seen : DateTime.MinValue)
                    .Skip(MaxSessionEntries)
                    .ToArray();
                foreach (string key in stale)
                {
                    data.Sessions.Remove(key);
                    data.SessionSeen.Remove(key);
                    changed = true;
                }
                if (changed)
                {
                    Directory.CreateDirectory(Paths.Library);
                    JsonFile.SerializeAtomic(_filePath, data, JsonOptions.Indented);
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("PlayTimeStore", "Accumulate failed: " + ex.Message);
            }
        }
    }

    public static string GetSessionKey(ActivityData session)
    {
        return $"{session.PlaceId}_{session.JobId}_{session.TimeJoined.ToUniversalTime().Ticks}";
    }
}

public sealed class HistoryPersister : IDisposable
{
    private const int MaxHistoryEntries = 100;

    private const long MaxHistoryBytes = 16 * 1024 * 1024;

    private static readonly TimeSpan DesktopHistoryRetention = TimeSpan.FromDays(5);

    private const int LockedFileAttempts = 5;

    private const int DamagedFileAttempts = 2;

    private static readonly TimeSpan ReadRetryDelay = TimeSpan.FromMilliseconds(60);

    private static readonly JsonDocumentOptions EntryOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private const string LOG_IDENT = "HistoryPersister";

    private readonly ActivityWatcher _activityWatcher;

    private readonly SemaphoreSlim _saveLock = new SemaphoreSlim(1, 1);

    private readonly CancellationTokenSource _lifetimeCancellation = new CancellationTokenSource();

    private readonly CancellationToken _lifetimeToken;

    private readonly string _historyFilePath = Paths.ServerHistory;

    private readonly Timer _liveTimer;

    private bool _disposed;

    public HistoryPersister(ActivityWatcher activityWatcher)
    {
        _activityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));
        _lifetimeToken = _lifetimeCancellation.SafeToken();
        _activityWatcher.OnGameLeave += OnActivityChanged;
        _activityWatcher.OnGameJoin += OnActivityChanged;
        _liveTimer = new Timer(OnLiveTick, null, TimeSpan.FromMinutes(10.0), TimeSpan.FromMinutes(10.0));
    }

    internal static async Task<List<ActivityData>> ReadStoredAsync(CancellationToken token = default)
    {
        string path = Paths.ServerHistory;
        List<ActivityData> sessions = [];
        for (int attempt = 1; File.Exists(path); attempt++)
        {
            try
            {
                sessions = Parse(JsonFile.ReadText(path, MaxHistoryBytes));
                break;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException && attempt < LockedFileAttempts
                || ex is JsonException or InvalidDataException && attempt < DamagedFileAttempts
            )
            {
                await Task.Delay(ReadRetryDelay * attempt, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The saved play history is damaged, using its backup: " + ex.Message);
                sessions = ReadBackup(path + ".bak");
                break;
            }
        }
        return sessions
            .Where(IsWithinDesktopRetention)
            .OrderByDescending(static session => session.TimeJoined)
            .Take(MaxHistoryEntries)
            .ToList();
    }

    private static List<ActivityData> ReadBackup(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(JsonFile.ReadText(path, MaxHistoryBytes)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The backup of the play history could not be read: " + ex.Message);
            return [];
        }
    }

    private static List<ActivityData> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<ActivityData>>(json, JsonOptions.Tolerant) ?? [];
        }
        catch (JsonException)
        {
            using JsonDocument document = JsonDocument.Parse(json, EntryOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw;
            List<ActivityData> sessions = [];
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                try
                {
                    if (item.Deserialize<ActivityData>(JsonOptions.Tolerant) is { } session)
                        sessions.Add(session);
                }
                catch (JsonException ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Skipped a damaged entry of the play history: " + ex.Message);
                }
            }
            return sessions;
        }
    }

    public static bool IsWithinDesktopRetention(ActivityData? activity)
    {
        if (activity == null)
            return false;
        DateTime latest = (activity.TimeLeft ?? activity.TimeJoined).ToLocalTime();
        return activity.PlaceId > 0
            && activity.TimeJoined != default
            && latest >= DateTime.Now.Subtract(DesktopHistoryRetention)
            && activity.TimeJoined.ToLocalTime() <= DateTime.Now.AddMinutes(5)
            && latest <= DateTime.Now.AddMinutes(5);
    }

    private void OnActivityChanged(object? sender, EventArgs e)
    {
        _ = SaveHistoryAsync(_lifetimeToken);
    }

    private void OnLiveTick(object? state)
    {
        try
        {
            if (!_disposed && _activityWatcher.InGame)
            {
                List<ActivityData> sessions;
                lock (_activityWatcher.History)
                {
                    sessions = _activityWatcher.History.Where(x => x != null && x.PlaceId != 0).ToList();
                }
                ActivityData live = _activityWatcher.Data;
                if (live != null && live.PlaceId != 0 && !sessions.Contains(live))
                {
                    sessions.Add(live);
                }
                string? liveKey = live == null || live.PlaceId == 0 ? null : PlayTimeStore.GetSessionKey(live);
                _ = Task.Run(() => PlayTimeStore.Accumulate(sessions, liveKey), _lifetimeToken);
            }
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("HistoryPersister::OnLiveTick", ex);
        }
    }

    private async Task SaveHistoryAsync(CancellationToken token)
    {
        bool acquired = false;
        if (_disposed || token.IsCancellationRequested)
        {
            return;
        }
        try
        {
            await _saveLock.WaitAsync(token).ConfigureAwait(continueOnCapturedContext: false);
            acquired = true;
            token.ThrowIfCancellationRequested();
            await Task.Run(() => SaveHistoryCoreAsync(token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("HistoryPersister", ex);
        }
        finally
        {
            if (acquired)
            {
                _saveLock.Release();
            }
        }
    }

    private async Task SaveHistoryCoreAsync(CancellationToken token)
    {
        List<ActivityData> current;
        lock (_activityWatcher.History)
        {
            current = _activityWatcher.History.Where((ActivityData x) => x != null && x.PlaceId != 0).ToList();
        }
        string? liveKey = null;
        ActivityData live = _activityWatcher.Data;
        if (_activityWatcher.InGame && live != null && live.PlaceId != 0 && live.TimeJoined != default)
        {
            liveKey = PlayTimeStore.GetSessionKey(live);
            if (!current.Contains(live))
            {
                current.Add(live);
            }
        }
        List<ActivityData> stored = await ReadStoredAsync(token).ConfigureAwait(false);
        foreach (ActivityData session in stored)
            TrimLogs(session);
        List<ActivityData> value = Merge(stored, current);
        Directory.CreateDirectory(Paths.Library);
        token.ThrowIfCancellationRequested();
        JsonFile.SerializeAtomic(_historyFilePath, value, JsonOptions.Indented);
        if (current.Count != 0)
        {
            LibrarySessionCounts.Record(value, current);
            await Task.Run(() => PlayTimeStore.Accumulate(value, liveKey), token).ConfigureAwait(continueOnCapturedContext: false);
        }
    }

    internal static List<ActivityData> Merge(IEnumerable<ActivityData> existing, IEnumerable<ActivityData> incoming)
    {
        Dictionary<string, ActivityData> sessions = new(StringComparer.Ordinal);
        foreach (ActivityData item in existing.Concat(incoming).Where(IsWithinDesktopRetention))
        {
            string key = PlayTimeStore.GetSessionKey(item);
            if (sessions.TryGetValue(key, out ActivityData? previous))
            {
                if (previous.TimeLeft.HasValue && (!item.TimeLeft.HasValue || previous.TimeLeft > item.TimeLeft))
                    continue;
                item.UniverseDetails ??= previous.UniverseDetails;
                if (item.UniverseId <= 0)
                    item.UniverseId = previous.UniverseId;
                if (string.IsNullOrWhiteSpace(item.AccessCode))
                    item.AccessCode = previous.AccessCode;
                item.LocalPlaySessionKey ??= previous.LocalPlaySessionKey;
            }
            sessions[key] = item;
        }
        return sessions.Values.OrderByDescending(item => item.TimeJoined).Take(MaxHistoryEntries).ToList();
    }

    private static void TrimLogs(ActivityData activity)
    {
        TrimDictionary(activity.PlayerLogs, ActivityWatcher.MaxPlayerLogEntries);
        TrimDictionary(activity.MessageLogs, ActivityWatcher.MaxMessageLogEntries);
    }

    private static void TrimDictionary<T>(Dictionary<int, T> values, int limit)
    {
        if (values.Count <= limit)
        {
            return;
        }
        KeyValuePair<int, T>[] retained = values
            .OrderByDescending((KeyValuePair<int, T> x) => x.Key)
            .Take(limit)
            .OrderBy((KeyValuePair<int, T> x) => x.Key)
            .ToArray();
        values.Clear();
        foreach (KeyValuePair<int, T> item in retained)
        {
            values[item.Key] = item.Value;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            _liveTimer.Dispose();
        }
        catch { }
        try
        {
            _activityWatcher.OnGameLeave -= OnActivityChanged;
            _activityWatcher.OnGameJoin -= OnActivityChanged;
        }
        catch { }
        _lifetimeCancellation.Cancel();
        bool acquired = false;
        try
        {
            _activityWatcher.FinishSession();
            acquired = _saveLock.Wait(TimeSpan.FromSeconds(2));
            if (acquired)
                SaveHistoryCoreAsync(CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("HistoryPersister::Dispose", ex);
        }
        finally
        {
            if (acquired)
            {
                _saveLock.Release();
            }
        }
        _lifetimeCancellation.Dispose();
        if (acquired)
        {
            _saveLock.Dispose();
        }
        else
        {
            _ = DisposeSaveLockWhenIdleAsync();
        }
        GC.SuppressFinalize(this);
    }

    private async Task DisposeSaveLockWhenIdleAsync()
    {
        try
        {
            await _saveLock.WaitAsync().ConfigureAwait(false);
            _saveLock.Dispose();
        }
        catch { }
    }
}
