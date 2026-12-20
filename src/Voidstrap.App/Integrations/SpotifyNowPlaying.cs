using System.Windows;
using System.Windows.Threading;

namespace Voidstrap.Integrations;

public static class SpotifyNowPlaying
{
    private const string LOG_IDENT = "SpotifyNowPlaying";

    private static readonly TimeSpan ReuseFor = TimeSpan.FromMilliseconds(700);

    private static Task<SpotifyDesktopTrack?>? _reading;

    private static SpotifyDesktopTrack? _lastTrack;

    private static DateTime _lastReadAt;

    private static bool _fromApp;

    private static bool? _loggedSource;

    private static double _knownVolume = 1;

    public static async Task<SpotifyDesktopTrack?> ReadAsync(string? knownTitle)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return null;
        SpotifyDesktopTrack? track = await ReadSharedAsync();
        return track != null && track.Title == knownTitle ? track with { Cover = null } : track;
    }

    private static Task<SpotifyDesktopTrack?> ReadSharedAsync()
    {
        Task<SpotifyDesktopTrack?>? reading = _reading;
        if (reading is { IsCompleted: false })
            return reading;
        if (DateTime.UtcNow - _lastReadAt < ReuseFor)
            return Task.FromResult(_lastTrack);
        reading = ReadFreshAsync();
        _reading = reading;
        return reading;
    }

    private static async Task<SpotifyDesktopTrack?> ReadFreshAsync()
    {
        SpotifyDesktopTrack? app = null;
        SpotifyDesktopTrack? desktop = null;
        try
        {
            app = await ReadAppAsync();
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The Voidstrap Spotify player could not be read: " + ex.GetType().Name);
        }
        try
        {
            desktop = await SpotifyDesktopSession.ReadAsync(null);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The desktop media session could not be read: " + ex.GetType().Name);
        }
        SpotifyDesktopTrack? chosen;
        if (desktop is { Playing: true })
            chosen = desktop;
        else if (app is { Playing: true })
            chosen = app;
        else if (app != null && desktop != null)
            chosen = _fromApp && app.Title != desktop.Title ? app : desktop;
        else
            chosen = app ?? desktop;
        _lastTrack = chosen;
        _lastReadAt = DateTime.UtcNow;
        if (chosen == null)
            return null;
        _knownVolume = Math.Clamp(chosen.Volume, 0, 1);
        _fromApp = ReferenceEquals(chosen, app);
        if (_loggedSource != _fromApp)
        {
            _loggedSource = _fromApp;
            App.Logger.WriteLine(LOG_IDENT, _fromApp ? "Following the Voidstrap Spotify player" : "Following the Spotify desktop app");
        }
        return chosen;
    }

    public static Task ToggleAsync()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return Task.CompletedTask;
        _lastReadAt = DateTime.MinValue;
        return _fromApp ? PressAsync("control-button-playpause") : SpotifyDesktopSession.ToggleAsync();
    }

    public static Task SkipAsync(bool next)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return Task.CompletedTask;
        _lastReadAt = DateTime.MinValue;
        return _fromApp ? PressAsync(next ? "control-button-skip-forward" : "control-button-skip-back") : SpotifyDesktopSession.SkipAsync(next);
    }

    public static async Task SeekRelativeAsync(TimeSpan delta)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return;
        SpotifyDesktopTrack? track = await ReadAsync(null).ConfigureAwait(false);
        if (track is not { Duration.Ticks: > 0 })
            return;
        double position = track.PositionNow.TotalSeconds + delta.TotalSeconds;
        double progress = Math.Clamp(position / track.Duration.TotalSeconds, 0, 1);
        if (_fromApp)
        {
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || !SpotifyEngine.Shared.IsRunning)
                return;
            if (dispatcher.CheckAccess())
                await SpotifyEngine.Shared.SeekAsync(progress).ConfigureAwait(false);
            else
                await dispatcher.InvokeAsync(() => SpotifyEngine.Shared.SeekAsync(progress)).Task.Unwrap();
        }
        else
            await SpotifyDesktopSession.SeekAsync(progress, track.Duration).ConfigureAwait(false);
    }

    public static async Task SetVolumeAsync(double volume)
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return;
        volume = Math.Clamp(volume, 0, 1);
        _knownVolume = volume;
        if (_fromApp)
        {
            Dispatcher? dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || !SpotifyEngine.Shared.IsRunning)
                return;
            if (dispatcher.CheckAccess())
                await SpotifyEngine.Shared.SetVolumeAsync(volume).ConfigureAwait(false);
            else
                await dispatcher.InvokeAsync(() => SpotifyEngine.Shared.SetVolumeAsync(volume)).Task.Unwrap();
        }
        else
            await SpotifyDesktopSession.SetVolumeAsync(volume).ConfigureAwait(false);
    }

    private static bool _muted;
    private static double _volumeBeforeMute = 1;

    public static async Task ToggleMuteAsync()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
            return;
        await ReadAsync(null).ConfigureAwait(false);
        if (_fromApp)
        {
            _muted = !_muted;
            await SetAppMutedAsync(_muted).ConfigureAwait(false);
            return;
        }
        if (_muted)
        {
            await SetVolumeAsync(_volumeBeforeMute).ConfigureAwait(false);
            _muted = false;
            return;
        }
        _volumeBeforeMute = _knownVolume > 0 ? _knownVolume : 1;
        await SetVolumeAsync(0).ConfigureAwait(false);
        _muted = true;
    }

    public static async Task ChangeVolumeAsync(double delta)
    {
        await SetVolumeAsync(_knownVolume + delta).ConfigureAwait(false);
        if (_muted && _fromApp)
            await SetAppMutedAsync(false).ConfigureAwait(false);
        _muted = false;
    }

    private static async Task SetAppMutedAsync(bool muted)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted)
            return;
        if (dispatcher.CheckAccess())
            SpotifyEngine.Shared.SetMuted(muted);
        else
            await dispatcher.InvokeAsync(() => SpotifyEngine.Shared.SetMuted(muted));
    }

    private static async Task PressAsync(string control)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted || !SpotifyEngine.Shared.IsRunning)
            return;
        if (dispatcher.CheckAccess())
            await SpotifyEngine.Shared.PressAsync(control);
        else
            await dispatcher.InvokeAsync(() => SpotifyEngine.Shared.PressAsync(control)).Task.Unwrap();
    }

    private static async Task<SpotifyDesktopTrack?> ReadAppAsync()
    {
        SpotifyEngine engine = SpotifyEngine.Shared;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (!engine.IsRunning || dispatcher == null || dispatcher.HasShutdownStarted)
            return null;
        SpotifyState? state = dispatcher.CheckAccess()
            ? await engine.GetStateAsync()
            : await dispatcher.InvokeAsync(engine.GetStateAsync).Task.Unwrap();
        if (state == null || !state.SignedIn || string.IsNullOrWhiteSpace(state.Title))
            return null;
        TimeSpan position = ParseClock(state.Position);
        TimeSpan duration = ParseClock(state.Duration);
        if (duration < TimeSpan.Zero)
            duration = position - duration;
        if (position < TimeSpan.Zero)
            position = TimeSpan.Zero;
        byte[]? cover = await SpotifyCovers.ReadAsync(state.Image);
        return new SpotifyDesktopTrack(state.Title, state.Artist, state.Playing, cover, position, duration, state.Volume);
    }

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
