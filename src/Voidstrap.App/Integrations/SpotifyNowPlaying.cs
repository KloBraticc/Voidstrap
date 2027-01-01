using System.Windows;
using System.Windows.Threading;
using Voidstrap.Models.Entities;

namespace Voidstrap.Integrations;

public static class SpotifyNowPlaying
{
    private const string LOG_IDENT = "SpotifyNowPlaying";

    private static readonly TimeSpan ReuseFor = TimeSpan.FromMilliseconds(700);

    private const int ConfirmReads = 4;

    private const int ConfirmDelayMs = 150;

    private static readonly SemaphoreSlim CommandGate = new(1, 1);

    private static long _volumeRequest;

    private static readonly object ReadSync = new();

    private static Task<SpotifyDesktopTrack?>? _reading;

    private static long _readVersion;

    private static SpotifyDesktopTrack? _lastTrack;

    private static DateTime _lastReadAt;

    private static bool _fromApp;

    private static long _lastReadGeneration;

    private static bool? _loggedSource;

    private static MusicPlaybackSnapshot? _current;

    private static long _revision;

    private static bool _appMuted;

    public static MusicPlaybackSnapshot? Current => Volatile.Read(ref _current);

    public static bool IsLive(MusicPlaybackSnapshot? snapshot)
    {
        if (snapshot is not { IsLive: true })
            return false;
        MusicPlaybackSnapshot? current = Volatile.Read(ref _current);
        if (current == null || current.FromApp != snapshot.FromApp || current.AppGeneration != snapshot.AppGeneration)
            return false;
        return !snapshot.FromApp
            || SpotifyEngine.Shared.IsRunning
                && snapshot.AppGeneration == SpotifyEngine.Shared.RunGeneration;
    }

    public static async Task<IReadOnlyList<MusicQueueEntry>?> GetUpNextAsync(int limit = 5)
    {
        MusicPlaybackSnapshot? snapshot = Volatile.Read(ref _current);
        if (snapshot is not { FromApp: true } || !IsLive(snapshot))
            return null;
        SpotifyEngine engine = SpotifyEngine.Shared;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (!engine.IsRunning || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return null;
        long generation = snapshot.AppGeneration;
        if (generation != engine.RunGeneration)
            return null;
        if (limit <= 0)
            return Array.Empty<MusicQueueEntry>();
        await CommandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            MusicPlaybackSnapshot? confirmed = Volatile.Read(ref _current);
            if (confirmed == null || !IsLive(confirmed) || confirmed.AppGeneration != generation)
                return null;
            if (engine.RunGeneration != generation)
                return null;
            List<SpotifyItem> queue;
            try
            {
                queue = dispatcher.CheckAccess()
                    ? await engine.GetQueueAsync().ConfigureAwait(false)
                    : await dispatcher.InvokeAsync(engine.GetQueueAsync).Task.Unwrap().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The embedded Spotify queue could not be read: " + ex.GetType().Name);
                return null;
            }
            confirmed = Volatile.Read(ref _current);
            if (!engine.IsRunning || engine.RunGeneration != generation
                || confirmed == null
                || confirmed.AppGeneration != generation || !IsLive(confirmed))
                return null;
            return ReadUpNext(queue, limit);
        }
        finally
        {
            CommandGate.Release();
        }
    }

    private static IReadOnlyList<MusicQueueEntry> ReadUpNext(List<SpotifyItem> queue, int limit)
    {
        List<MusicQueueEntry> entries = new(Math.Min(limit, queue.Count));
        int start = queue.Count > 0 ? 1 : 0;
        for (int index = start; index < queue.Count && entries.Count < limit; index++)
        {
            SpotifyItem item = queue[index];
            if (item.IsCurrent || string.IsNullOrWhiteSpace(item.Name))
                continue;
            entries.Add(new MusicQueueEntry(item.Name.Trim(), item.Detail.Trim(), item.Image));
        }
        return entries;
    }

    public static event Action<MusicPlaybackSnapshot?>? CurrentChanged;

    public static event Action<MusicFeedback>? Feedback;

    public static async Task<MusicPlaybackSnapshot?> RefreshAsync(string? knownTitle = null)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return null;
        (Task<SpotifyDesktopTrack?> reading, long version, long appGeneration) = GetOrStartRead();
        SpotifyDesktopTrack? track = await reading.ConfigureAwait(false);
        if (track != null && track.Title == knownTitle)
            track = track with { Cover = null };
        return PublishSnapshot(track, version, appGeneration);
    }

    public static Task<MusicCommandResult> ExecuteAsync(MusicCommand command, double? value = null, TimeSpan? target = null) =>
        ExecuteCoreAsync(command, value, target, notify: false);

    public static Task<MusicCommandResult> ExecuteShortcutAsync(MusicCommand command, double? value = null, TimeSpan? target = null) =>
        ExecuteCoreAsync(command, value, target, notify: true);

    private static async Task<MusicCommandResult> ExecuteCoreAsync(MusicCommand command, double? value, TimeSpan? target, bool notify)
    {
        long volumeRequest = command == MusicCommand.SetVolume ? Interlocked.Increment(ref _volumeRequest) : 0;
        await CommandGate.WaitAsync().ConfigureAwait(false);
        MusicPlaybackSnapshot? snapshot = Current;
        try
        {
            if (command == MusicCommand.SetVolume && volumeRequest != Interlocked.Read(ref _volumeRequest))
                return Finish(command, MusicCommandStatus.Accepted, snapshot, notify: false);
            snapshot = await RefreshAsync(null).ConfigureAwait(false);
            if (snapshot == null)
                return Finish(command, MusicCommandStatus.Unavailable, null, notify);
            return command switch
            {
                MusicCommand.PlayPause => await TogglePlaybackAsync(snapshot, notify).ConfigureAwait(false),
                MusicCommand.Previous => await SkipTrackAsync(snapshot, false, notify).ConfigureAwait(false),
                MusicCommand.Next => await SkipTrackAsync(snapshot, true, notify).ConfigureAwait(false),
                MusicCommand.SeekBackward or MusicCommand.SeekForward or MusicCommand.SeekTo => await SeekAsync(snapshot, command, value, target, notify).ConfigureAwait(false),
                MusicCommand.VolumeDown or MusicCommand.VolumeUp or MusicCommand.SetVolume => await ChangeVolumeAsync(snapshot, command, value, notify).ConfigureAwait(false),
                MusicCommand.Mute => await ToggleMuteAsync(snapshot, notify).ConfigureAwait(false),
                MusicCommand.Shuffle => await ToggleShuffleAsync(snapshot, notify).ConfigureAwait(false),
                MusicCommand.Repeat => await ToggleRepeatAsync(snapshot, notify).ConfigureAwait(false),
                MusicCommand.Like => await ToggleLikeAsync(snapshot, notify).ConfigureAwait(false),
                _ => Finish(command, MusicCommandStatus.Unavailable, snapshot, notify),
            };
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The music command could not be completed: " + ex.GetType().Name);
            return Finish(command, MusicCommandStatus.Failed, snapshot ?? Current, notify);
        }
        finally
        {
            CommandGate.Release();
        }
    }

    private static async Task<MusicCommandResult> TogglePlaybackAsync(MusicPlaybackSnapshot snapshot, bool notify)
    {
        if (!snapshot.CanControl)
            return Finish(MusicCommand.PlayPause, MusicCommandStatus.Unavailable, snapshot, notify);
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(engine => engine.PressAsync("control-button-playpause")).ConfigureAwait(false)
            : await SpotifyDesktopSession.ToggleAsync().ConfigureAwait(false);
        if (!accepted)
            return Finish(MusicCommand.PlayPause, MusicCommandStatus.Failed, snapshot, notify);
        return await ConfirmAsync(MusicCommand.PlayPause, snapshot, fresh => fresh.Playing != snapshot.Playing, notify).ConfigureAwait(false);
    }

    private static async Task<MusicCommandResult> SkipTrackAsync(MusicPlaybackSnapshot snapshot, bool next, bool notify)
    {
        MusicCommand command = next ? MusicCommand.Next : MusicCommand.Previous;
        if (next ? !snapshot.CanGoNext : !snapshot.CanGoPrevious)
            return Finish(command, MusicCommandStatus.Unavailable, snapshot, notify);
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(engine => engine.PressAsync(next ? "control-button-skip-forward" : "control-button-skip-back")).ConfigureAwait(false)
            : await SpotifyDesktopSession.SkipAsync(next).ConfigureAwait(false);
        if (!accepted)
            return Finish(command, MusicCommandStatus.Failed, snapshot, notify);
        MusicPlaybackSnapshot? fresh = await RefreshAfterCommandAsync(track =>
                track.Artist.Length > 0
                && (track.Title != snapshot.Title || track.Artist != snapshot.Artist || !next && track.PositionNow < TimeSpan.FromSeconds(2))
            )
            .ConfigureAwait(false);
        bool changed = fresh != null && (fresh.Title != snapshot.Title || fresh.Artist != snapshot.Artist);
        return Finish(command, changed ? MusicCommandStatus.Accepted : MusicCommandStatus.Pending, fresh ?? snapshot, notify);
    }

    private static async Task<MusicCommandResult> SeekAsync(MusicPlaybackSnapshot snapshot, MusicCommand command, double? value, TimeSpan? target, bool notify)
    {
        if (!snapshot.CanSeek || snapshot.Duration <= TimeSpan.Zero)
            return Finish(command, MusicCommandStatus.Unavailable, snapshot, notify);
        double seconds;
        if (target.HasValue)
        {
            seconds = target.Value.TotalSeconds;
        }
        else if (command == MusicCommand.SeekTo)
        {
            seconds = value ?? double.NaN;
        }
        else
        {
            double step = value.HasValue ? Math.Abs(value.Value) : 10;
            if (!double.IsFinite(step) || step <= 0)
                return Finish(command, MusicCommandStatus.Failed, snapshot, notify);
            seconds = snapshot.PositionNow.TotalSeconds + (command == MusicCommand.SeekForward ? step : -step);
        }
        if (!double.IsFinite(seconds))
            return Finish(command, MusicCommandStatus.Failed, snapshot, notify);
        TimeSpan requested = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, snapshot.Duration.TotalSeconds));
        double progress = requested.TotalSeconds / snapshot.Duration.TotalSeconds;
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(engine => engine.SeekAsync(progress)).ConfigureAwait(false)
            : await SpotifyDesktopSession.SeekAsync(progress, snapshot.Duration).ConfigureAwait(false);
        if (!accepted)
            return Finish(command, MusicCommandStatus.Failed, snapshot, notify);
        MusicPlaybackSnapshot? fresh = await RefreshAfterCommandAsync(track => Math.Abs((track.PositionNow - requested).TotalSeconds) <= 1.5).ConfigureAwait(false);
        TimeSpan reported = fresh?.PositionNow ?? snapshot.PositionNow;
        bool moved = Math.Abs((reported - requested).TotalSeconds) <= 1.5;
        MusicCommandStatus status = moved ? MusicCommandStatus.Accepted : MusicCommandStatus.Pending;
        TimeSpan duration = fresh?.Duration ?? snapshot.Duration;
        return Finish(command, status, fresh ?? snapshot, notify, position: moved ? reported : requested, duration: duration);
    }

    private static async Task<MusicCommandResult> ChangeVolumeAsync(MusicPlaybackSnapshot snapshot, MusicCommand command, double? value, bool notify)
    {
        if (!snapshot.CanSetVolume)
            return Finish(command, MusicCommandStatus.Unavailable, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
        double target;
        bool atLimit = false;
        if (command == MusicCommand.SetVolume)
        {
            if (!value.HasValue || !double.IsFinite(value.Value))
                return Finish(command, MusicCommandStatus.Failed, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
            target = Math.Clamp(value.Value, 0, 1);
        }
        else
        {
            double step = value.HasValue ? Math.Abs(value.Value) : 0.05;
            if (!double.IsFinite(step) || step <= 0)
                return Finish(command, MusicCommandStatus.Failed, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
            target = Math.Clamp(snapshot.Volume + (command == MusicCommand.VolumeUp ? step : -step), 0, 1);
            atLimit = (command == MusicCommand.VolumeUp && snapshot.Volume >= 1 - 0.0001)
                || (command == MusicCommand.VolumeDown && snapshot.Volume <= 0.0001);
        }
        if (atLimit)
            return Finish(command, MusicCommandStatus.Accepted, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted, atLimit: true);
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(engine => engine.SetVolumeAsync(target)).ConfigureAwait(false)
            : await SpotifyDesktopSession.SetVolumeAsync(target).ConfigureAwait(false);
        if (!accepted)
            return Finish(command, MusicCommandStatus.Failed, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
        bool nowMuted = snapshot.Muted;
        if (snapshot.FromApp && _appMuted)
        {
            if (SetEngineMuted(false))
                _appMuted = false;
            nowMuted = _appMuted;
        }
        else if (!snapshot.FromApp && snapshot.Muted && Voidstrap.Utility.Platform.IsWindows)
        {
            nowMuted = !await SpotifyDesktopSession.SetMutedAsync(false).ConfigureAwait(false);
        }
        MusicPlaybackSnapshot? fresh = await RefreshAfterCommandAsync(track => Math.Abs(track.Volume - target) < 0.02).ConfigureAwait(false);
        bool applied = fresh != null && Math.Abs(fresh.Volume - target) < 0.02;
        double level = applied && fresh != null ? fresh.Volume : target;
        bool muted = fresh?.Muted ?? nowMuted;
        return Finish(command, applied ? MusicCommandStatus.Accepted : MusicCommandStatus.Pending, fresh ?? snapshot, notify, level: level, muted: muted);
    }

    private static async Task<MusicCommandResult> ToggleMuteAsync(MusicPlaybackSnapshot snapshot, bool notify)
    {
        if (!snapshot.CanToggleMute)
            return Finish(MusicCommand.Mute, MusicCommandStatus.Unavailable, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
        bool target = !snapshot.Muted;
        if (!(snapshot.FromApp ? SetEngineMuted(target) : await SpotifyDesktopSession.SetMutedAsync(target).ConfigureAwait(false)))
            return Finish(MusicCommand.Mute, MusicCommandStatus.Failed, snapshot, notify, level: snapshot.Volume, muted: snapshot.Muted);
        if (snapshot.FromApp)
            _appMuted = target;
        MusicPlaybackSnapshot? fresh = await RefreshAfterCommandAsync(track => track.Muted == target).ConfigureAwait(false);
        bool applied = fresh?.Muted == target;
        return Finish(MusicCommand.Mute, applied ? MusicCommandStatus.Accepted : MusicCommandStatus.Pending, fresh ?? snapshot, notify, level: fresh?.Volume ?? snapshot.Volume, muted: target);
    }

    private static async Task<MusicCommandResult> ToggleShuffleAsync(MusicPlaybackSnapshot snapshot, bool notify)
    {
        if (!snapshot.CanShuffle)
            return Finish(MusicCommand.Shuffle, MusicCommandStatus.Unavailable, snapshot, notify);
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(static engine => engine.ToggleShuffleAsync()).ConfigureAwait(false)
            : await SpotifyDesktopSession.ToggleShuffleAsync().ConfigureAwait(false);
        return accepted
            ? await ConfirmAsync(MusicCommand.Shuffle, snapshot, fresh => fresh.Shuffle != snapshot.Shuffle, notify).ConfigureAwait(false)
            : Finish(MusicCommand.Shuffle, MusicCommandStatus.Failed, snapshot, notify);
    }

    private static async Task<MusicCommandResult> ToggleRepeatAsync(MusicPlaybackSnapshot snapshot, bool notify)
    {
        if (!snapshot.CanRepeat)
            return Finish(MusicCommand.Repeat, MusicCommandStatus.Unavailable, snapshot, notify);
        bool accepted = snapshot.FromApp
            ? await RunEngineAsync(static engine => engine.PressAsync("control-button-repeat")).ConfigureAwait(false)
            : await SpotifyDesktopSession.ToggleRepeatAsync().ConfigureAwait(false);
        return accepted
            ? await ConfirmAsync(MusicCommand.Repeat, snapshot, fresh => fresh.Repeat != snapshot.Repeat, notify).ConfigureAwait(false)
            : Finish(MusicCommand.Repeat, MusicCommandStatus.Failed, snapshot, notify);
    }

    private static async Task<MusicCommandResult> ToggleLikeAsync(MusicPlaybackSnapshot snapshot, bool notify)
    {
        if (!snapshot.CanLike)
            return Finish(MusicCommand.Like, MusicCommandStatus.Unavailable, snapshot, notify);
        return await RunEngineAsync(static engine => engine.ToggleLikeAsync()).ConfigureAwait(false)
            ? await ConfirmAsync(MusicCommand.Like, snapshot, fresh => fresh.Liked != snapshot.Liked, notify).ConfigureAwait(false)
            : Finish(MusicCommand.Like, MusicCommandStatus.Failed, snapshot, notify);
    }

    private static async Task<MusicCommandResult> ConfirmAsync(
        MusicCommand command,
        MusicPlaybackSnapshot snapshot,
        Func<MusicPlaybackSnapshot, bool> applied,
        bool notify
    )
    {
        MusicPlaybackSnapshot? fresh = await RefreshAfterCommandAsync(applied).ConfigureAwait(false);
        MusicCommandStatus status = fresh != null && applied(fresh) ? MusicCommandStatus.Accepted : MusicCommandStatus.Pending;
        return Finish(command, status, fresh ?? snapshot, notify);
    }

    private static MusicCommandResult Finish(
        MusicCommand command,
        MusicCommandStatus status,
        MusicPlaybackSnapshot? snapshot,
        bool notify,
        double? level = null,
        bool? muted = null,
        TimeSpan? position = null,
        TimeSpan? duration = null,
        bool atLimit = false)
    {
        MusicFeedback feedback = new(
            command,
            status,
            level,
            muted,
            position,
            duration,
            snapshot?.Title,
            atLimit
        );
        if (notify)
            Dispatch(() => Feedback?.Invoke(feedback));
        return new MusicCommandResult(status, feedback, snapshot);
    }

    private static async Task<MusicPlaybackSnapshot?> RefreshAfterCommandAsync(Func<MusicPlaybackSnapshot, bool> applied)
    {
        MusicPlaybackSnapshot? fresh = await RefreshUncachedAsync().ConfigureAwait(false);
        for (int read = 1; read < ConfirmReads && (fresh == null || !applied(fresh)); read++)
        {
            await Task.Delay(ConfirmDelayMs).ConfigureAwait(false);
            fresh = await RefreshUncachedAsync().ConfigureAwait(false);
        }
        return fresh;
    }

    private static async Task<MusicPlaybackSnapshot?> RefreshUncachedAsync()
    {
        Task<SpotifyDesktopTrack?>? reading = _reading;
        if (reading is { IsCompleted: false })
        {
            try
            {
                await reading.ConfigureAwait(false);
            }
            catch { }
        }
        InvalidateReadCache();
        return await RefreshAsync(null).ConfigureAwait(false);
    }

    private static void InvalidateReadCache()
    {
        lock (ReadSync)
        {
            _readVersion++;
            _reading = null;
            _lastReadAt = DateTime.MinValue;
        }
    }

    private static MusicPlaybackSnapshot? PublishSnapshot(SpotifyDesktopTrack? track, long version, long appGeneration)
    {
        MusicPlaybackSnapshot? snapshot = null;
        bool changed = false;
        lock (ReadSync)
        {
            if (version != _readVersion)
                return Current;
            MusicPlaybackSnapshot? previous = _current;
            if (track == null)
            {
                changed = previous != null;
                if (changed)
                    Volatile.Write(ref _current, null);
            }
            else
            {
                byte[]? cover = track.Cover
                    ?? (previous != null && previous.Title == track.Title && previous.Artist == track.Artist ? previous.Cover : null);
                bool fromApp = _fromApp;
                long generation = fromApp ? appGeneration : 0;
                snapshot = new(
                    track.Title,
                    track.Artist,
                    cover,
                    track.Playing,
                    track.Position,
                    track.SampledAt,
                    track.Duration,
                    Math.Clamp(track.Volume, 0, 1),
                    fromApp ? _appMuted : track.Muted,
                    fromApp || track.CanControl,
                    fromApp || track.CanSeek,
                    fromApp || track.CanGoNext,
                    fromApp || track.CanGoPrevious,
                    fromApp || track.CanSetVolume,
                    fromApp || track.CanMute,
                    Interlocked.Increment(ref _revision),
                    fromApp,
                    true,
                    generation,
                    track.Shuffle,
                    track.LoopStatus switch
                    {
                        "Playlist" => MusicRepeat.All,
                        "Track" => MusicRepeat.One,
                        _ => MusicRepeat.Off,
                    },
                    track.Liked,
                    fromApp || track.CanSetShuffle,
                    fromApp || track.CanSetLoopStatus,
                    fromApp
                );
                Volatile.Write(ref _current, snapshot);
                changed = true;
            }
        }
        if (changed)
            Dispatch(() => CurrentChanged?.Invoke(snapshot));
        return snapshot;
    }

    private static void Dispatch(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            RunListener(action);
            return;
        }
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return;
        if (dispatcher.CheckAccess())
            RunListener(action);
        else
        {
            try
            {
                dispatcher.BeginInvoke(() => RunListener(action));
            }
            catch (InvalidOperationException) { }
        }
    }

    private static void RunListener(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A music status listener could not be updated: " + ex.GetType().Name);
        }
    }

    private static async Task<bool> RunEngineAsync(Func<SpotifyEngine, Task> action)
    {
        SpotifyEngine engine = SpotifyEngine.Shared;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (!engine.IsRunning || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return false;
        try
        {
            if (dispatcher.CheckAccess())
                await action(engine).ConfigureAwait(false);
            else
                await dispatcher.InvokeAsync(() => action(engine)).Task.Unwrap().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The Voidstrap Spotify player could not take the command: " + ex.GetType().Name);
            return false;
        }
    }

    private static bool SetEngineMuted(bool muted)
    {
        SpotifyEngine engine = SpotifyEngine.Shared;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (!engine.IsRunning || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            return false;
        try
        {
            if (dispatcher.CheckAccess())
                engine.SetMuted(muted);
            else
                dispatcher.Invoke(() => engine.SetMuted(muted));
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The Voidstrap Spotify player could not change its mute state: " + ex.GetType().Name);
            return false;
        }
    }

    public static async Task<SpotifyDesktopTrack?> ReadAsync(string? knownTitle)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return null;
        SpotifyDesktopTrack? track = await ReadSharedAsync().ConfigureAwait(false);
        return track != null && track.Title == knownTitle ? track with { Cover = null } : track;
    }

    private static Task<SpotifyDesktopTrack?> ReadSharedAsync() => GetOrStartRead().Reading;

    private static (Task<SpotifyDesktopTrack?> Reading, long Version, long AppGeneration) GetOrStartRead()
    {
        lock (ReadSync)
        {
            Task<SpotifyDesktopTrack?>? reading = _reading;
            if (reading is { IsCompleted: false })
                return (reading, _readVersion, _lastReadGeneration);
            long appGeneration = SpotifyEngine.Shared.RunGeneration;
            bool cacheCurrent = !_fromApp || appGeneration == _lastReadGeneration && SpotifyEngine.Shared.IsRunning;
            if (cacheCurrent && DateTime.UtcNow - _lastReadAt < ReuseFor)
                return (Task.FromResult(_lastTrack), _readVersion, _lastReadGeneration);
            long version = ++_readVersion;
            _lastReadGeneration = appGeneration;
            reading = Task.Run(() => ReadFreshAsync(version, appGeneration));
            _reading = reading;
            return (reading, version, appGeneration);
        }
    }

    private static async Task<SpotifyDesktopTrack?> ReadFreshAsync(long version, long appGeneration)
    {
        SpotifyDesktopTrack? app = null;
        SpotifyDesktopTrack? desktop = null;
        try
        {
            app = await ReadAppAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The Voidstrap Spotify player could not be read: " + ex.GetType().Name);
        }
        try
        {
            desktop = await SpotifyDesktopSession.ReadAsync(null).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop media session could not be read: " + ex.GetType().Name);
        }
        SpotifyDesktopTrack? chosen;
        if (app is { IsAdvertisement: true, Playing: true })
            chosen = app;
        else if (desktop is { Playing: true })
            chosen = desktop;
        else if (app is { Playing: true })
            chosen = app;
        else if (app != null && desktop != null)
            chosen = _fromApp && app.Title != desktop.Title ? app : desktop;
        else
            chosen = app ?? desktop;
        bool sourceChanged = false;
        bool fromApp = ReferenceEquals(chosen, app);
        lock (ReadSync)
        {
            if (version != _readVersion)
                return chosen;
            _lastTrack = chosen;
            _lastReadAt = DateTime.UtcNow;
            _lastReadGeneration = appGeneration;
            if (chosen != null)
            {
                _fromApp = fromApp;
                sourceChanged = _loggedSource != _fromApp;
                _loggedSource = _fromApp;
            }
        }
        if (sourceChanged)
            App.Logger.WriteLine(LOG_IDENT, fromApp ? "Following the Voidstrap Spotify player" : "Following the Spotify desktop app");
        return chosen;
    }

    public static Task ToggleAsync() => ExecuteWithoutResultAsync(MusicCommand.PlayPause);

    public static Task SkipAsync(bool next) => ExecuteWithoutResultAsync(next ? MusicCommand.Next : MusicCommand.Previous);

    public static Task SeekRelativeAsync(TimeSpan delta) =>
        Math.Abs(delta.TotalSeconds) < 0.001
            ? Task.CompletedTask
            : ExecuteWithoutResultAsync(delta < TimeSpan.Zero ? MusicCommand.SeekBackward : MusicCommand.SeekForward, Math.Abs(delta.TotalSeconds));

    public static Task SetVolumeAsync(double volume) => ExecuteWithoutResultAsync(MusicCommand.SetVolume, Math.Clamp(volume, 0, 1));

    public static Task ChangeVolumeAsync(double delta) =>
        Math.Abs(delta) < 0.0001
            ? Task.CompletedTask
            : ExecuteWithoutResultAsync(delta < 0 ? MusicCommand.VolumeDown : MusicCommand.VolumeUp, Math.Abs(delta));

    public static Task ToggleMuteAsync() => ExecuteWithoutResultAsync(MusicCommand.Mute);

    private static async Task ExecuteWithoutResultAsync(MusicCommand command, double? value = null)
    {
        await ExecuteAsync(command, value).ConfigureAwait(false);
    }

    private static async Task<SpotifyDesktopTrack?> ReadAppAsync()
    {
        SpotifyEngine engine = SpotifyEngine.Shared;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (!engine.IsRunning || dispatcher == null || dispatcher.HasShutdownStarted)
            return null;
        SpotifyState? state = dispatcher.CheckAccess()
            ? await engine.GetStateAsync().ConfigureAwait(false)
            : await dispatcher.InvokeAsync(engine.GetStateAsync).Task.Unwrap().ConfigureAwait(false);
        if (state == null || !state.SignedIn)
            return null;
        bool advertisement = string.IsNullOrWhiteSpace(state.Title) && state.Playing;
        if (advertisement)
        {
            MusicPlaybackSnapshot? previous = Current;
            if (previous is not { FromApp: true } || previous.AppGeneration != engine.RunGeneration)
                return null;
            return new SpotifyDesktopTrack(
                previous.Title,
                previous.Artist,
                true,
                previous.Cover,
                previous.Position,
                previous.Duration,
                previous.Volume,
                previous.Shuffle,
                ToLoopStatus(state.Repeat),
                Liked: previous.Liked
            )
            {
                IsAdvertisement = true,
            };
        }
        if (string.IsNullOrWhiteSpace(state.Title))
            return null;
        TimeSpan position = ParseClock(state.Position);
        TimeSpan duration = ParseClock(state.Duration);
        if (duration < TimeSpan.Zero)
            duration = position - duration;
        if (position < TimeSpan.Zero)
            position = TimeSpan.Zero;
        byte[]? cover = await SpotifyCovers.ReadAsync(state.Image).ConfigureAwait(false);
        return new SpotifyDesktopTrack(
            state.Title,
            state.Artist,
            state.Playing,
            cover,
            position,
            duration,
            state.Volume,
            state.Shuffle,
            ToLoopStatus(state.Repeat),
            Liked: state.Liked
        );
    }

    private static string ToLoopStatus(string repeat) => repeat switch
    {
        "true" => "Playlist",
        "mixed" => "Track",
        _ => "None",
    };

    private static TimeSpan ParseClock(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return TimeSpan.Zero;
        string value = text.Trim();
        bool negative = value.StartsWith('-');
        if (negative)
            value = value[1..];
        double seconds = 0;
        foreach (string part in value.Split(':'))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                return TimeSpan.Zero;
            seconds = seconds * 60 + number;
        }
        return TimeSpan.FromSeconds(negative ? -seconds : seconds);
    }
}
