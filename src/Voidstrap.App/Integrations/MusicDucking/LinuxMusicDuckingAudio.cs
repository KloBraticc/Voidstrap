using Voidstrap.Platform.Linux;

namespace Voidstrap.Integrations.MusicDucking;

internal sealed class LinuxMusicDuckingAudio : IMusicDuckingAudio
{
    private const string LOG_IDENT = "LinuxMusicDuckingAudio";

    private readonly Dictionary<string, int> _nodes = new(StringComparer.Ordinal);
    private readonly List<MusicStream> _music = [];
    private readonly Dictionary<long, LinuxAudioLevelMeter> _meters = [];
    private bool _failureLogged;

    public bool GamePresent { get; private set; }

    public IReadOnlyList<MusicStream> Music => _music;

    public async Task RefreshAsync(CancellationToken token)
    {
        LinuxGameMusicStreams? streams = await LinuxAudioSessions
            .FindGameMusicStreamsAsync(SpotifyDesktopSession.IsSpotifyClientName, token)
            .ConfigureAwait(false);
        if (streams == null)
            return;
        _nodes.Clear();
        _music.Clear();
        foreach (LinuxAudioStream stream in streams.Music)
        {
            string id = stream.Serial.ToString(CultureInfo.InvariantCulture);
            _nodes[id] = stream.NodeId;
            _music.Add(new MusicStream(id, App.SpotifyAppName));
        }
        GamePresent = streams.Game.Count > 0;
        UpdateMeters(_music.Count > 0 ? streams.Game : []);
    }

    public float TakeGamePeak()
    {
        float peak = 0f;
        foreach (LinuxAudioLevelMeter meter in _meters.Values)
            peak = Math.Max(peak, meter.TakePeak());
        return peak;
    }

    public Task<float?> ReadVolumeAsync(MusicStream stream, CancellationToken token) =>
        _nodes.TryGetValue(stream.Id, out int node) ? LinuxAudioSessions.ReadVolumeAsync(node, token) : Task.FromResult<float?>(null);

    public Task<bool> WriteVolumeAsync(MusicStream stream, float volume, CancellationToken token) =>
        _nodes.TryGetValue(stream.Id, out int node) ? LinuxAudioSessions.SetVolumeAsync(node, volume, token) : Task.FromResult(false);

    public void Dispose() => UpdateMeters([]);

    private void UpdateMeters(IReadOnlyList<LinuxAudioStream> game)
    {
        foreach ((long serial, LinuxAudioLevelMeter meter) in _meters.ToArray())
        {
            if (meter.IsRunning && game.Any(stream => stream.Serial == serial))
                continue;
            meter.Dispose();
            _meters.Remove(serial);
        }
        foreach (LinuxAudioStream stream in game)
        {
            if (_meters.ContainsKey(stream.Serial))
                continue;
            if (LinuxAudioLevelMeter.TryStart(stream.Serial) is { } meter)
            {
                _meters[stream.Serial] = meter;
                _failureLogged = false;
            }
            else if (!_failureLogged)
            {
                _failureLogged = true;
                App.Logger?.WriteWarning(LOG_IDENT, "The loudness of Roblox could not be measured");
            }
        }
    }
}
