#if CROSSPLAT
using System.Collections.Concurrent;
using Tmds.DBus;
#else
using Windows.Media;
using Windows.Media.Control;
using Windows.Storage.Streams;
#endif

namespace Voidstrap.Integrations;

public sealed record SpotifyDesktopTrack(
    string Title,
    string Artist,
    bool Playing,
    byte[]? Cover,
    TimeSpan Position = default,
    TimeSpan Duration = default,
    double Volume = 1,
    bool Shuffle = false,
    string LoopStatus = "None",
    bool CanSeek = false,
    string? TrackId = null,
    bool CanControl = false,
    bool CanGoNext = false,
    bool CanGoPrevious = false,
    bool CanSetVolume = false,
    bool CanSetShuffle = false,
    bool CanSetLoopStatus = false,
    bool Muted = false,
    bool CanMute = false,
    bool Liked = false
)
{
    public DateTime SampledAt { get; init; } = DateTime.UtcNow;

    public bool IsAdvertisement { get; init; }

    public TimeSpan PositionNow
    {
        get
        {
            TimeSpan position = Playing ? Position + (DateTime.UtcNow - SampledAt) : Position;
            if (position < TimeSpan.Zero)
                return TimeSpan.Zero;
            return Duration > TimeSpan.Zero && position > Duration ? Duration : position;
        }
    }
}

public static class SpotifyDesktopSession
{
    private const string LOG_IDENT = "SpotifyDesktopSession";

    private static readonly string[] SpotifyClients = ["ncspot", "psst", "spot", "spotube", "spotifast", "librespot"];

    internal static bool IsSpotifyClientName(string client) =>
        client.Contains("spoti", StringComparison.OrdinalIgnoreCase)
        || SpotifyClients.Contains(client, StringComparer.OrdinalIgnoreCase);

    public static string? ToSpotifyUri(string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
            return null;
        string clean = href.Trim();
        int queryIndex = clean.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
            clean = clean[..queryIndex];
        string[] parts = clean.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[1]))
            return null;
        string kind = parts[0].ToLowerInvariant();
        return kind is "track" or "playlist" or "album" or "artist" or "episode" or "show"
            ? "spotify:" + kind + ":" + parts[1]
            : null;
    }

#if CROSSPLAT
    private const double SilentVolume = 0.001;

    private const string MprisPrefix = "org.mpris.MediaPlayer2.";

    private static readonly ObjectPath MprisPath = new("/org/mpris/MediaPlayer2");

    private static readonly ConcurrentDictionary<string, byte> InaccessiblePlayers = new(StringComparer.Ordinal);

    private static readonly TimeSpan BusTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan MacDeniedPause = TimeSpan.FromSeconds(30);

    private static readonly string[] MacScript =
    [
        "if application \"Spotify\" is running then",
        "tell application \"Spotify\"",
        "set s to player state as string",
        "if s is \"stopped\" then return s",
        "return s & linefeed & (name of current track) & linefeed & (artist of current track) & linefeed & (player position as string) & linefeed & (duration of current track as string) & linefeed & (artwork url of current track)",
        "end tell",
        "end if",
    ];

    private static readonly SemaphoreSlim BusGate = new(1, 1);

    private static double? _volumeBeforeMute;

    private static Connection? _bus;

    private static string? _player;

    private static string? _currentTrackId;

    private static bool _busFailureLogged;

    private static DateTime _macPausedUntil;

    private static bool _macDeniedLogged;

    private sealed record ProcessResult(int ExitCode, string Output, string Error);

    public static async Task<SpotifyDesktopTrack?> ReadAsync(string? knownTitle)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return null;
        SpotifyDesktopTrack? track = null;
        try
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                track = await ReadLinuxAsync().ConfigureAwait(false);
        }
        catch (DBusException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not be read: " + ex.ErrorName);
        }
        catch (Exception ex)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                ResetBus(ex);
            else
                App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not be read: " + ex.GetType().Name);
        }
        return track != null && track.Title == knownTitle ? track with { Cover = null } : track;
    }

    public static Task<bool> ToggleAsync() => ControlAsync(static player => player.PlayPauseAsync());

    public static Task<bool> SkipAsync(bool next) =>
        next ? ControlAsync(static player => player.NextAsync()) : ControlAsync(static player => player.PreviousAsync());

    public static async Task<bool> OpenUriAsync(string uri)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || string.IsNullOrWhiteSpace(uri))
            return false;
        try
        {
            if (_player == null)
                await ReadLinuxAsync().ConfigureAwait(false);
            string? player = _player;
            Connection? bus = player != null ? await GetBusAsync().ConfigureAwait(false) : null;
            if (bus == null || player == null)
                return false;
            await WithTimeout(bus.CreateProxy<IMprisPlayer>(player, MprisPath).OpenUriAsync(uri)).ConfigureAwait(false);
            return true;
        }
        catch (DBusException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player did not open the item: " + ex.ErrorName);
            return false;
        }
        catch (Exception ex)
        {
            ResetBus(ex);
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not open the item: " + ex.GetType().Name);
            return false;
        }
    }

    private static async Task<bool> ControlAsync(Func<IMprisPlayer, Task> linux)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            return false;
        try
        {
            string? player = _player;
            Connection? bus = player != null ? await GetBusAsync().ConfigureAwait(false) : null;
            if (bus != null && player != null)
            {
                await WithTimeout(linux(bus.CreateProxy<IMprisPlayer>(player, MprisPath))).ConfigureAwait(false);
                return true;
            }
            return false;
        }
        catch (DBusException ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player did not take the command: " + ex.ErrorName);
            return false;
        }
        catch (Exception ex)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                ResetBus(ex);
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not be controlled: " + ex.GetType().Name);
            return false;
        }
    }

    public static async Task<bool> SeekAsync(double progress, TimeSpan duration)
    {
#if CROSSPLAT
        if (duration <= TimeSpan.Zero || _player == null)
            return false;
        try
        {
            SpotifyDesktopTrack? track = await ReadLinuxAsync().ConfigureAwait(false);
            string? player = _player;
            string? trackId = _currentTrackId;
            Connection? bus = player == null ? null : await GetBusAsync().ConfigureAwait(false);
            if (track == null || !track.CanSeek || string.IsNullOrEmpty(trackId) || bus == null || player == null)
                return false;
            long position = (long)(duration.Ticks * Math.Clamp(progress, 0, 1) / 10d);
            await WithTimeout(bus.CreateProxy<IMprisPlayer>(player, MprisPath).SetPositionAsync(new ObjectPath(trackId), position)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not seek: " + ex.GetType().Name);
            return false;
        }
#else
        await Task.CompletedTask;
        return false;
#endif
    }

    public static async Task<bool> SetVolumeAsync(double value)
    {
#if CROSSPLAT
        return await SetPlayerPropertyAsync("Volume", Math.Clamp(value, 0, 1)).ConfigureAwait(false);
#else
        await Task.CompletedTask;
        return false;
#endif
    }

    public static async Task<bool> SetMutedAsync(bool muted)
    {
        if (!muted)
        {
            double volume = _volumeBeforeMute ?? 1;
            _volumeBeforeMute = null;
            return await SetVolumeAsync(volume).ConfigureAwait(false);
        }
        SpotifyDesktopTrack? track = await ReadAsync(null).ConfigureAwait(false);
        if (track == null)
            return false;
        _volumeBeforeMute = track.Volume > SilentVolume ? track.Volume : 1;
        return await SetVolumeAsync(0).ConfigureAwait(false);
    }

    public static async Task<bool> ToggleShuffleAsync()
    {
        SpotifyDesktopTrack? track = await ReadAsync(null).ConfigureAwait(false);
        return track != null && await SetPlayerPropertyAsync("Shuffle", !track.Shuffle).ConfigureAwait(false);
    }

    private static string NextLoopStatus(string current) => current switch
    {
        "None" => "Playlist",
        "Playlist" => "Track",
        _ => "None",
    };

    public static async Task<bool> ToggleRepeatAsync()
    {
        SpotifyDesktopTrack? track = await ReadAsync(null).ConfigureAwait(false);
        return track != null && await SetPlayerPropertyAsync("LoopStatus", NextLoopStatus(track.LoopStatus)).ConfigureAwait(false);
    }

    private static async Task<bool> SetPlayerPropertyAsync(string property, object value)
    {
#if CROSSPLAT
        try
        {
            SpotifyDesktopTrack? track = await ReadLinuxAsync().ConfigureAwait(false);
            string? player = _player;
            Connection? bus = player == null ? null : await GetBusAsync().ConfigureAwait(false);
            if (track == null || player == null || bus == null)
                return false;
            await WithTimeout(bus.CreateProxy<IMprisPlayer>(player, MprisPath)
                .SetAsync(property, value)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            ResetBus(ex);
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not change " + property + ": " + ex.GetType().Name);
            return false;
        }
#else
        await Task.CompletedTask;
        return false;
#endif
    }

    private static bool IsMacSpotifyRunning()
    {
        Process[] processes = Process.GetProcessesByName("Spotify");
        foreach (Process process in processes)
            process.Dispose();
        return processes.Length > 0;
    }

    private static async Task<SpotifyDesktopTrack?> ReadMacAsync()
    {
        if (DateTime.UtcNow < _macPausedUntil || !IsMacSpotifyRunning())
            return null;
        string[] args = new string[MacScript.Length * 2];
        for (int i = 0; i < MacScript.Length; i++)
        {
            args[i * 2] = "-e";
            args[i * 2 + 1] = MacScript[i];
        }
        ProcessResult? result = await RunAsync("osascript", args).ConfigureAwait(false);
        if (result == null)
            return null;
        if (result.ExitCode != 0)
        {
            if (result.Error.Contains("-1743", StringComparison.Ordinal) || result.Error.Contains("Not authorized", StringComparison.OrdinalIgnoreCase))
            {
                _macPausedUntil = DateTime.UtcNow + MacDeniedPause;
                if (!_macDeniedLogged)
                {
                    _macDeniedLogged = true;
                    App.Logger.WriteWarning(LOG_IDENT, "macOS blocked access to Spotify, allow Voidstrap under System Settings, Privacy and Security, Automation");
                }
            }
            return null;
        }
        string[] lines = result.Output.TrimEnd().Split('\n');
        if (lines.Length < 3 || string.IsNullOrWhiteSpace(lines[1]))
            return null;
        TimeSpan position = lines.Length > 3 && TryParseNumber(lines[3], out double seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        TimeSpan duration = lines.Length > 4 && TryParseNumber(lines[4], out double millis) ? TimeSpan.FromMilliseconds(millis) : TimeSpan.Zero;
        byte[]? cover = lines.Length > 5 ? await SpotifyCovers.ReadAsync(lines[5].Trim()).ConfigureAwait(false) : null;
        return new SpotifyDesktopTrack(lines[1].Trim(), lines[2].Trim(), lines[0].Trim() == "playing", cover, position, duration);
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static async Task<Connection?> GetBusAsync()
    {
        Connection? bus = _bus;
        if (bus != null)
            return bus;
        string? address = Voidstrap.Utility.LinuxSessionBus.Address;
        if (string.IsNullOrEmpty(address))
            return null;
        await BusGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_bus != null)
                return _bus;
            Connection connection = Voidstrap.Utility.LinuxSessionBus.Open(address);
            try
            {
                await WithTimeout(connection.ConnectAsync()).ConfigureAwait(false);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
            _bus = connection;
            _busFailureLogged = false;
            return connection;
        }
        finally
        {
            BusGate.Release();
        }
    }

    private static void ResetBus(Exception ex)
    {
        Connection? bus = Interlocked.Exchange(ref _bus, null);
        bus?.Dispose();
        if (_busFailureLogged)
            return;
        _busFailureLogged = true;
        App.Logger.WriteWarning(LOG_IDENT, "The session bus connection was lost: " + ex.GetType().Name);
    }

    private static async Task WithTimeout(Task task)
    {
        if (await Task.WhenAny(task, Task.Delay(BusTimeout)).ConfigureAwait(false) != task)
            throw new TimeoutException();
        await task.ConfigureAwait(false);
    }

    private static async Task<T> WithTimeout<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(BusTimeout)).ConfigureAwait(false) != task)
            throw new TimeoutException();
        return await task.ConfigureAwait(false);
    }

    private static async Task<SpotifyDesktopTrack?> ReadLinuxAsync()
    {
        Connection? bus = await GetBusAsync().ConfigureAwait(false);
        if (bus == null)
            return null;
        string[] services = await WithTimeout(bus.ListServicesAsync()).ConfigureAwait(false);
        foreach (string unavailable in InaccessiblePlayers.Keys)
        {
            if (!services.Contains(unavailable, StringComparer.Ordinal))
                InaccessiblePlayers.TryRemove(unavailable, out _);
        }
        (string Name, MprisTrack Track)? playing = null;
        (string Name, MprisTrack Track)? followed = null;
        (string Name, MprisTrack Track)? first = null;
        foreach (string name in services)
        {
            if (!name.StartsWith(MprisPrefix, StringComparison.Ordinal))
                continue;
            MprisTrack? track = await ReadPlayerAsync(bus, name).ConfigureAwait(false);
            if (track == null || (!IsSpotifyClient(name) && !track.FromSpotifyWeb))
                continue;
            first ??= (name, track);
            if (name == _player)
                followed = (name, track);
            if (track.Playing)
            {
                playing = (name, track);
                break;
            }
        }
        (string Name, MprisTrack Track)? chosen = playing ?? followed ?? first;
        if (chosen == null)
        {
            _player = null;
            _currentTrackId = null;
            return null;
        }
        if (chosen.Value.Name != _player)
        {
            _player = chosen.Value.Name;
            App.Logger.WriteLine(LOG_IDENT, "Following the desktop player " + chosen.Value.Name[MprisPrefix.Length..]);
        }
        MprisTrack picked = chosen.Value.Track;
        _currentTrackId = picked.TrackId;
        byte[]? cover = await SpotifyCovers.ReadAsync(picked.ArtUrl).ConfigureAwait(false);
        return new SpotifyDesktopTrack(
            picked.Title,
            picked.Artist,
            picked.Playing,
            cover,
            picked.Position,
            picked.Duration,
            picked.Volume,
            picked.Shuffle,
            picked.LoopStatus,
            picked.CanSeek,
            picked.TrackId,
            picked.CanControl,
            picked.CanGoNext,
            picked.CanGoPrevious,
            picked.CanSetVolume,
            picked.CanSetShuffle,
            picked.CanSetLoopStatus,
            picked.CanSetVolume && picked.Volume <= SilentVolume,
            picked.CanSetVolume
        );
    }

    private static bool IsSpotifyClient(string name)
    {
        string client = name[MprisPrefix.Length..];
        int dot = client.IndexOf('.');
        if (dot >= 0)
            client = client[..dot];
        return IsSpotifyClientName(client);
    }

    private sealed record MprisTrack(
        string Title,
        string Artist,
        bool Playing,
        string? ArtUrl,
        bool FromSpotifyWeb,
        TimeSpan Position,
        TimeSpan Duration,
        double Volume,
        bool Shuffle,
        string LoopStatus,
        bool CanSeek,
        string? TrackId,
        bool CanControl,
        bool CanGoNext,
        bool CanGoPrevious,
        bool CanSetVolume,
        bool CanSetShuffle,
        bool CanSetLoopStatus
    );

    private static async Task<MprisTrack?> ReadPlayerAsync(Connection bus, string name)
    {
        if (InaccessiblePlayers.ContainsKey(name))
            return null;
        IDictionary<string, object> properties;
        try
        {
            if (!IsSpotifyClient(name) && !IsPotentialWebClient(name))
                return null;
            properties = await WithTimeout(bus.CreateProxy<IMprisPlayer>(name, MprisPath)
                .GetAllAsync()).ConfigureAwait(false);
        }
        catch (DBusException ex) when (ex.ErrorName == "org.freedesktop.DBus.Error.AccessDenied")
        {
            if (InaccessiblePlayers.TryAdd(name, 0))
                App.Logger.WriteLine(LOG_IDENT, "Skipping the desktop media service blocked by the session security policy: " + name[MprisPrefix.Length..]);
            return null;
        }
        catch (Exception ex) when (ex is DBusException or TimeoutException)
        {
            return null;
        }
        if (!properties.TryGetValue("Metadata", out object? value) || value is not IDictionary<string, object> metadata)
            return null;
        string title = metadata.TryGetValue("xesam:title", out object? rawTitle) ? rawTitle as string ?? string.Empty : string.Empty;
        if (IsPlaceholderTitle(title))
            return null;
        string artist = string.Empty;
        if (metadata.TryGetValue("xesam:artist", out object? rawArtist))
        {
            artist = rawArtist switch
            {
                string[] names => string.Join(", ", names.Where(static item => !string.IsNullOrEmpty(item))),
                string single => single,
                _ => string.Empty,
            };
        }
        string? artUrl = metadata.TryGetValue("mpris:artUrl", out object? rawArt) ? rawArt as string : null;
        string? url = metadata.TryGetValue("xesam:url", out object? rawUrl) ? rawUrl as string : null;
        bool fromWeb =
            (url != null && url.Contains("open.spotify.com", StringComparison.OrdinalIgnoreCase))
            || (artUrl != null && artUrl.Contains("scdn.co", StringComparison.OrdinalIgnoreCase));
        bool playing = properties.TryGetValue("PlaybackStatus", out object? status) && status as string == "Playing";
        TimeSpan duration = metadata.TryGetValue("mpris:length", out object? length) ? Microseconds(length) : TimeSpan.Zero;
        TimeSpan position = properties.TryGetValue("Position", out object? at) ? Microseconds(at) : TimeSpan.Zero;
        string? trackId = metadata.TryGetValue("mpris:trackid", out object? rawTrackId)
            ? rawTrackId switch { ObjectPath path => path.ToString(), string trackPath => trackPath, _ => null }
            : null;
        double volume = properties.TryGetValue("Volume", out object? rawVolume) ? Number(rawVolume, 1) : 1;
        bool shuffle = properties.TryGetValue("Shuffle", out object? rawShuffle) && rawShuffle is true;
        string loopStatus = properties.TryGetValue("LoopStatus", out object? rawLoop) ? rawLoop as string ?? "None" : "None";
        bool canControl = Bool(properties, "CanControl");
        bool canGoNext = Bool(properties, "CanGoNext");
        bool canGoPrevious = Bool(properties, "CanGoPrevious");
        bool canSetVolume = properties.ContainsKey("Volume");
        bool canSetShuffle = properties.ContainsKey("Shuffle");
        bool canSetLoopStatus = properties.ContainsKey("LoopStatus");
        bool canSeek = Bool(properties, "CanSeek") && trackId != null;
        return new MprisTrack(title, artist, playing, artUrl, fromWeb, position, duration, volume, shuffle, loopStatus, canSeek, trackId, canControl, canGoNext, canGoPrevious, canSetVolume, canSetShuffle, canSetLoopStatus);
    }

    private static bool IsPlaceholderTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return true;
        foreach (char c in title.Trim())
        {
            if (c is not ('-' or '–' or '—' or '―' or '.'))
                return false;
        }
        return true;
    }

    private static bool IsPotentialWebClient(string name)
    {
        string client = name[MprisPrefix.Length..].Split('.')[0];
        return client.Contains("chrom", StringComparison.OrdinalIgnoreCase)
            || client.Contains("firefox", StringComparison.OrdinalIgnoreCase)
            || client.Contains("brave", StringComparison.OrdinalIgnoreCase)
            || client.Contains("vivaldi", StringComparison.OrdinalIgnoreCase)
            || client.Contains("opera", StringComparison.OrdinalIgnoreCase)
            || client.Contains("edge", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Bool(IDictionary<string, object> properties, string name) =>
        properties.TryGetValue(name, out object? value) && value is true;

    private static double Number(object value, double fallback) => value switch
    {
        double number => number,
        float number => number,
        int number => number,
        uint number => number,
        long number => number,
        _ => fallback,
    };

    private static TimeSpan Microseconds(object? value)
    {
        long micros = value switch
        {
            long signed => signed,
            ulong unsigned => unsigned > long.MaxValue ? 0 : (long)unsigned,
            int small => small,
            uint smallUnsigned => smallUnsigned,
            double real => (long)real,
            _ => 0,
        };
        return micros > 0 && micros < TimeSpan.MaxValue.Ticks / 10 ? TimeSpan.FromTicks(micros * 10) : TimeSpan.Zero;
    }

    private static async Task<ProcessResult?> RunAsync(string file, params string[] args)
    {
        ProcessStartInfo info = new(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        using Process? process = Process.Start(info);
        if (process == null)
            return null;
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));
        Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            return null;
        }
    }
#else
    private const uint MaximumCoverBytes = 2 * 1024 * 1024;

    private static GlobalSystemMediaTransportControlsSessionManager? _manager;

    private static string? _coverKey;

    private static byte[]? _coverBytes;

    private static string? _followedApp;

    private static async Task<GlobalSystemMediaTransportControlsSession?> FindAsync()
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().ConfigureAwait(false);
        GlobalSystemMediaTransportControlsSession[] sessions = [.. _manager.GetSessions().Where(static session => IsSpotifyApp(session.SourceAppUserModelId))];
        GlobalSystemMediaTransportControlsSession? chosen =
            sessions.FirstOrDefault(static session => session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            ?? sessions.FirstOrDefault(static session => session.SourceAppUserModelId == _followedApp)
            ?? sessions.FirstOrDefault();
        if (chosen != null && chosen.SourceAppUserModelId != _followedApp)
        {
            _followedApp = chosen.SourceAppUserModelId;
            App.Logger.WriteLine(LOG_IDENT, "Following the desktop player " + _followedApp);
        }
        return chosen;
    }

    private static bool IsSpotifyApp(string? appId) => appId != null && appId.Contains("spoti", StringComparison.OrdinalIgnoreCase);

    public static async Task<SpotifyDesktopTrack?> ReadAsync(string? knownTitle)
    {
        try
        {
            GlobalSystemMediaTransportControlsSession? session = await FindAsync().ConfigureAwait(false);
            if (session == null)
                return null;
            GlobalSystemMediaTransportControlsSessionMediaProperties media = await session.TryGetMediaPropertiesAsync().AsTask().ConfigureAwait(false);
            if (string.IsNullOrEmpty(media.Title))
                return null;
            GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
            bool playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            (double Volume, bool Muted)? sound = await SpotifyDesktopVolume.ReadAsync().ConfigureAwait(false);
            byte[]? cover = media.Title == knownTitle ? null : await ReadCoverAsync(media).ConfigureAwait(false);
            GlobalSystemMediaTransportControlsSessionTimelineProperties timeline = session.GetTimelineProperties();
            TimeSpan duration = timeline.EndTime - timeline.StartTime;
            TimeSpan position = timeline.Position - timeline.StartTime;
            DateTime sampled = timeline.LastUpdatedTime.UtcDateTime;
            if (sampled.Year < 2000 || sampled > DateTime.UtcNow)
                sampled = DateTime.UtcNow;
            return new SpotifyDesktopTrack(
                media.Title,
                media.Artist,
                playing,
                cover,
                position,
                duration,
                sound?.Volume ?? 1,
                playback.IsShuffleActive == true,
                playback.AutoRepeatMode switch
                {
                    MediaPlaybackAutoRepeatMode.List => "Playlist",
                    MediaPlaybackAutoRepeatMode.Track => "Track",
                    _ => "None",
                },
                playback.Controls.IsPlaybackPositionEnabled && duration > TimeSpan.Zero,
                CanControl: playback.Controls.IsPlayPauseToggleEnabled,
                CanGoNext: playback.Controls.IsNextEnabled,
                CanGoPrevious: playback.Controls.IsPreviousEnabled,
                CanSetVolume: sound != null,
                CanSetShuffle: playback.Controls.IsShuffleEnabled,
                CanSetLoopStatus: playback.Controls.IsRepeatEnabled,
                Muted: sound?.Muted == true,
                CanMute: sound != null
            )
            {
                SampledAt = sampled,
            };
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not be read: " + ex.GetType().Name);
            return null;
        }
    }

    private static async Task<byte[]?> ReadCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties media)
    {
        string key = media.Title + "\n" + media.Artist;
        if (key == _coverKey)
            return _coverBytes;
        if (media.Thumbnail == null)
            return null;
        using IRandomAccessStreamWithContentType stream = await media.Thumbnail.OpenReadAsync().AsTask().ConfigureAwait(false);
        if (stream.Size == 0 || stream.Size > MaximumCoverBytes)
            return null;
        using DataReader reader = new(stream.GetInputStreamAt(0));
        uint size = (uint)stream.Size;
        await reader.LoadAsync(size).AsTask().ConfigureAwait(false);
        byte[] bytes = new byte[size];
        reader.ReadBytes(bytes);
        _coverBytes = bytes;
        _coverKey = key;
        return bytes;
    }

    public static Task<bool> SkipAsync(bool next) =>
        ControlAsync(
            next ? "next track" : "previous track",
            session => (next ? session.TrySkipNextAsync() : session.TrySkipPreviousAsync()).AsTask()
        );

    public static Task<bool> ToggleAsync() => ControlAsync("play pause", static session => session.TryTogglePlayPauseAsync().AsTask());

    public static Task<bool> SeekAsync(double progress, TimeSpan duration) =>
        ControlAsync(
            "seek",
            session =>
            {
                TimeSpan start = session.GetTimelineProperties().StartTime;
                return session.TryChangePlaybackPositionAsync((start + duration * Math.Clamp(progress, 0, 1)).Ticks).AsTask();
            }
        );

    public static Task<bool> ToggleShuffleAsync() =>
        ControlAsync("shuffle", static session => session.TryChangeShuffleActiveAsync(session.GetPlaybackInfo().IsShuffleActive != true).AsTask());

    public static Task<bool> ToggleRepeatAsync() =>
        ControlAsync(
            "repeat",
            static session =>
                session
                    .TryChangeAutoRepeatModeAsync(
                        session.GetPlaybackInfo().AutoRepeatMode switch
                        {
                            MediaPlaybackAutoRepeatMode.List => MediaPlaybackAutoRepeatMode.Track,
                            MediaPlaybackAutoRepeatMode.Track => MediaPlaybackAutoRepeatMode.None,
                            _ => MediaPlaybackAutoRepeatMode.List,
                        }
                    )
                    .AsTask()
        );

    public static Task<bool> SetVolumeAsync(double value) => SpotifyDesktopVolume.SetVolumeAsync(Math.Clamp(value, 0, 1));

    public static Task<bool> SetMutedAsync(bool muted) => SpotifyDesktopVolume.SetMutedAsync(muted);

    private static async Task<bool> ControlAsync(string command, Func<GlobalSystemMediaTransportControlsSession, Task<bool>> change)
    {
        try
        {
            GlobalSystemMediaTransportControlsSession? session = await FindAsync().ConfigureAwait(false);
            if (session == null)
                return false;
            bool accepted = await change(session).ConfigureAwait(false);
            if (!accepted)
                App.Logger.WriteWarning(LOG_IDENT, "The desktop player " + session.SourceAppUserModelId + " refused the " + command + " command");
            return accepted;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The desktop player could not run the " + command + " command: " + ex.GetType().Name);
            return false;
        }
    }

    public static Task<bool> OpenUriAsync(string uri) => Task.FromResult(false);
#endif
}
#if CROSSPLAT

[DBusInterface("org.mpris.MediaPlayer2.Player")]
public interface IMprisPlayer : IDBusObject
{
    Task<IDictionary<string, object>> GetAllAsync();

    Task SetAsync(string propertyName, object value);

    Task PlayPauseAsync();

    Task NextAsync();

    Task PreviousAsync();

    Task SetPositionAsync(ObjectPath trackId, long position);

    Task OpenUriAsync(string uri);
}
#endif
