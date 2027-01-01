using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Voidstrap.Integrations.MusicDucking;

internal sealed class WindowsMusicDuckingAudio : IMusicDuckingAudio
{
    private const string LOG_IDENT = "WindowsMusicDuckingAudio";
    private const string GameSource = "Game";
    private const string WebPlayerProcess = "msedgewebview2";

    private readonly List<AudioSessionControl> _game = [];
    private readonly Dictionary<string, AudioSessionControl> _sessions = new(StringComparer.Ordinal);
    private readonly List<MusicStream> _music = [];
    private Dictionary<uint, string?> _sources = [];
    private bool _failureLogged;

    public bool GamePresent => _game.Count > 0;

    public IReadOnlyList<MusicStream> Music => _music;

    public Task RefreshAsync(CancellationToken token)
    {
        ReleaseSessions();
        Dictionary<uint, string?> sources = [];
        try
        {
            using MMDeviceEnumerator enumerator = new();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                    CollectSessions(device, sources);
            }
            _failureLogged = false;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!_failureLogged)
                App.Logger?.WriteWarning(LOG_IDENT, "Windows audio could not be read: " + ex.Message);
            _failureLogged = true;
        }
        _sources = sources;
        return Task.CompletedTask;
    }

    public float TakeGamePeak()
    {
        float peak = 0f;
        foreach (AudioSessionControl session in _game)
        {
            try
            {
                if (!session.SimpleAudioVolume.Mute)
                    peak = Math.Max(peak, session.AudioMeterInformation.MasterPeakValue * session.SimpleAudioVolume.Volume);
            }
            catch (COMException) { }
        }
        return peak;
    }

    public Task<float?> ReadVolumeAsync(MusicStream stream, CancellationToken token)
    {
        try
        {
            return Task.FromResult(_sessions.TryGetValue(stream.Id, out AudioSessionControl? session) ? session.SimpleAudioVolume.Volume : (float?)null);
        }
        catch (COMException)
        {
            return Task.FromResult<float?>(null);
        }
    }

    public Task<bool> WriteVolumeAsync(MusicStream stream, float volume, CancellationToken token)
    {
        if (!_sessions.TryGetValue(stream.Id, out AudioSessionControl? session))
            return Task.FromResult(false);
        try
        {
            session.SimpleAudioVolume.Volume = Math.Clamp(volume, 0f, 1f);
            return Task.FromResult(true);
        }
        catch (COMException)
        {
            return Task.FromResult(false);
        }
    }

    public bool ReadMuted(MusicStream stream)
    {
        try
        {
            return _sessions.TryGetValue(stream.Id, out AudioSessionControl? session) && session.SimpleAudioVolume.Mute;
        }
        catch (COMException)
        {
            return false;
        }
    }

    public bool WriteMuted(MusicStream stream, bool muted)
    {
        if (!_sessions.TryGetValue(stream.Id, out AudioSessionControl? session))
            return false;
        try
        {
            session.SimpleAudioVolume.Mute = muted;
            return true;
        }
        catch (COMException)
        {
            return false;
        }
    }

    public void Dispose() => ReleaseSessions();

    private void CollectSessions(MMDevice device, Dictionary<uint, string?> sources)
    {
        SessionCollection sessions = device.AudioSessionManager.Sessions;
        for (int i = 0; i < sessions.Count; i++)
        {
            AudioSessionControl session = sessions[i];
            bool kept = false;
            try
            {
                uint processId = session.GetProcessID;
                if (!sources.TryGetValue(processId, out string? source))
                {
                    source = _sources.TryGetValue(processId, out string? known) ? known : FindSource((int)processId);
                    sources[processId] = source;
                }
                if (source == GameSource)
                {
                    _game.Add(session);
                    kept = true;
                }
                else if (source != null)
                {
                    string id = device.ID + "|" + session.GetSessionInstanceIdentifier;
                    kept = _sessions.TryAdd(id, session);
                    if (kept)
                        _music.Add(new MusicStream(id, source));
                }
            }
            catch (COMException) { }
            finally
            {
                if (!kept)
                    session.Dispose();
            }
        }
    }

    private static string? FindSource(int processId)
    {
        string name;
        try
        {
            using Process process = Process.GetProcessById(processId);
            name = process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
        if (IsProcess(name, App.RobloxPlayerAppName) || IsProcess(name, Path.GetFileNameWithoutExtension(App.RobloxRenamedExecutable)))
            return GameSource;
        if (IsProcess(name, App.SpotifyAppName))
            return App.SpotifyAppName;
        return
            IsProcess(name, WebPlayerProcess)
            && ProcessScan.ReadCommandLine(processId)?.Contains(SpotifyEngine.UserDataFolder, StringComparison.OrdinalIgnoreCase) == true
            ? WebPlayerProcess
            : null;
    }

    private static bool IsProcess(string name, string expected) => name.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private void ReleaseSessions()
    {
        foreach (AudioSessionControl session in _game)
            session.Dispose();
        foreach (AudioSessionControl session in _sessions.Values)
            session.Dispose();
        _game.Clear();
        _sessions.Clear();
        _music.Clear();
    }
}
