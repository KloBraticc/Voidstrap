using System.Collections.Concurrent;

namespace Voidstrap.Integrations.MusicDucking;

internal static class MusicDucker
{
    private sealed class StreamState(float normal, float written)
    {
        public float Normal { get; set; } = normal;

        public float Written { get; set; } = written;

        public long WrittenAt { get; set; }
    }

    private const string LOG_IDENT = "MusicDucker";
    private const int SampleMs = 50;
    private const int RefreshMs = 3000;
    private const int RetryMs = 10000;
    private const int SettleMs = 700;
    private const int ShutdownWaitMs = 3000;
    private const double LongestStepMs = 250;
    private const float WriteStep = 0.03f;

    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, float> NormalVolumes = new(StringComparer.Ordinal);
    private static CancellationTokenSource? _cts;
    private static Task _loop = Task.CompletedTask;

    private static string RecordFile => Path.Combine(Paths.Data, "MusicDucking.json");

    public static bool Wanted => Voidstrap.Utility.Platform.SupportsAudioDucking && App.Settings.Prop.MusicDucking;

    public static float? NormalVolume(string source) => NormalVolumes.TryGetValue(source, out float volume) ? volume : null;

    public static void Reconcile()
    {
        if (!Voidstrap.Utility.Platform.SupportsAudioDucking)
            return;
        if (Wanted || File.Exists(RecordFile))
            Start();
        else
            Stop();
    }

    public static void Stop()
    {
        lock (Gate)
        {
            _ = _cts?.CancelAsync();
            _cts = null;
        }
    }

    public static void Shutdown()
    {
        Stop();
        Task loop;
        lock (Gate)
            loop = _loop;
        if (!loop.Wait(ShutdownWaitMs))
            App.Logger?.WriteWarning(LOG_IDENT, "The music volume was not put back in time, it will be put back in the next game");
    }

    private static void Start()
    {
        lock (Gate)
        {
            if (_cts != null)
                return;
            CancellationTokenSource source = new();
            Task previous = _loop;
            _cts = source;
            _loop = Task.Run(() => RunAsync(previous, source));
        }
    }

    private static async Task RunAsync(Task previous, CancellationTokenSource source)
    {
        await previous.ConfigureAwait(false);
        try
        {
            while (!source.IsCancellationRequested && !await FollowGameAsync(source.Token).ConfigureAwait(false))
                await Task.Delay(RetryMs, source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (Gate)
            {
                if (ReferenceEquals(_cts, source))
                    _cts = null;
            }
            source.Dispose();
        }
    }

    private static async Task<bool> FollowGameAsync(CancellationToken token)
    {
        IMusicDuckingAudio? audio = null;
        Dictionary<string, StreamState> states = new(StringComparer.Ordinal);
        Dictionary<string, MusicVolumeRecord> records = LoadRecords();
        try
        {
            audio = Voidstrap.Utility.Platform.IsWindows ? new WindowsMusicDuckingAudio() : new LinuxMusicDuckingAudio();
            MusicDuckingEnvelope? envelope = null;
            long refreshAt = 0;
            long lastTick = Environment.TickCount64;
            while (Wanted || records.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                long now = Environment.TickCount64;
                if (now >= refreshAt)
                {
                    await audio.RefreshAsync(token).ConfigureAwait(false);
                    refreshAt = now + RefreshMs;
                    foreach (string gone in states.Keys.Where(id => audio.Music.All(stream => stream.Id != id)).ToList())
                        states.Remove(gone);
                }
                if (!Wanted || !audio.GamePresent || audio.Music.Count == 0)
                {
                    if (envelope != null)
                        App.Logger?.WriteLine(LOG_IDENT, "Music no longer follows the game");
                    envelope = null;
                    await RestoreAsync(audio, states, records, token).ConfigureAwait(false);
                    if (Wanted || records.Count > 0)
                        await Task.Delay(RefreshMs, token).ConfigureAwait(false);
                    lastTick = Environment.TickCount64;
                    continue;
                }

                MusicDuckingMode mode = App.Settings.Prop.MusicDuckingMode;
                int amount = App.Settings.Prop.MusicDuckingAmount;
                if (envelope == null)
                {
                    envelope = new MusicDuckingEnvelope(mode == MusicDuckingMode.Lower ? 0f : 1f);
                    App.Logger?.WriteLine(LOG_IDENT, $"Music follows the game, mode {mode}, change {amount} percent");
                }
                envelope.Advance(audio.TakeGamePeak(), Math.Min(now - lastTick, LongestStepMs), App.Settings.Prop.MusicDuckingSensitivity);
                lastTick = now;
                float gain = MusicDuckingEnvelope.Gain(mode, amount, envelope.Level);
                float lowestGain = MusicDuckingEnvelope.Gain(mode, amount, mode == MusicDuckingMode.Lower ? 1f : 0f);
                foreach (MusicStream stream in audio.Music)
                    await ApplyAsync(audio, stream, states, records, gain, lowestGain, envelope.Settled, token).ConfigureAwait(false);
                await Task.Delay(SampleMs, token).ConfigureAwait(false);
            }
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Logger?.WriteException(LOG_IDENT + "::FollowGame", ex);
            return false;
        }
        finally
        {
            if (audio != null)
            {
                using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
                try
                {
                    await RestoreAsync(audio, states, records, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    App.Logger?.WriteWarning(LOG_IDENT, "The music volume could not be put back: " + ex.Message);
                }
                audio.Dispose();
            }
        }
    }

    private static bool Differs(float volume, float expected) =>
        Math.Abs(volume - expected) > Math.Clamp(expected * 0.15f, 0.006f, 0.04f);

    private static async Task<StreamState?> TrackAsync(
        IMusicDuckingAudio audio,
        MusicStream stream,
        Dictionary<string, StreamState> states,
        Dictionary<string, MusicVolumeRecord> records,
        CancellationToken token
    )
    {
        if (states.TryGetValue(stream.Id, out StreamState? state))
            return state;
        if (await audio.ReadVolumeAsync(stream, token).ConfigureAwait(false) is not float live)
            return null;
        bool leftLowered =
            records.TryGetValue(stream.Source, out MusicVolumeRecord? record)
            && live < record.Normal
            && (live >= record.Lowest || !Differs(live, record.Lowest));
        state = new StreamState(leftLowered ? record!.Normal : live, live);
        states[stream.Id] = state;
        return state;
    }

    private static async Task ApplyAsync(
        IMusicDuckingAudio audio,
        MusicStream stream,
        Dictionary<string, StreamState> states,
        Dictionary<string, MusicVolumeRecord> records,
        float gain,
        float lowestGain,
        bool settled,
        CancellationToken token
    )
    {
        StreamState? state = await TrackAsync(audio, stream, states, records, token).ConfigureAwait(false);
        if (state == null)
            return;
        float change = Math.Abs(state.Normal * gain - state.Written);
        if (change < 0.002f || (!settled && change < WriteStep))
            return;
        if (Environment.TickCount64 - state.WrittenAt > SettleMs)
        {
            if (await audio.ReadVolumeAsync(stream, token).ConfigureAwait(false) is not float live)
                return;
            if (Differs(live, state.Written))
                state.Normal = live;
        }
        MusicVolumeRecord record = new(state.Normal, state.Normal * lowestGain);
        if (!records.TryGetValue(stream.Source, out MusicVolumeRecord? saved) || saved != record)
        {
            records[stream.Source] = record;
            SaveRecords(records);
        }
        float target = state.Normal * gain;
        if (!await audio.WriteVolumeAsync(stream, target, token).ConfigureAwait(false))
            return;
        state.Written = target;
        state.WrittenAt = Environment.TickCount64;
    }

    private static async Task RestoreAsync(
        IMusicDuckingAudio audio,
        Dictionary<string, StreamState> states,
        Dictionary<string, MusicVolumeRecord> records,
        CancellationToken token
    )
    {
        if (records.Count == 0)
            return;
        HashSet<string> restored = new(StringComparer.Ordinal);
        HashSet<string> failed = new(StringComparer.Ordinal);
        foreach (MusicStream stream in audio.Music)
        {
            StreamState? state = await TrackAsync(audio, stream, states, records, token).ConfigureAwait(false);
            float? live = state == null ? null : await audio.ReadVolumeAsync(stream, token).ConfigureAwait(false);
            bool done =
                live is float volume
                && (
                    Differs(volume, state!.Written)
                    || Math.Abs(volume - state.Normal) < 0.002f
                    || await audio.WriteVolumeAsync(stream, state.Normal, token).ConfigureAwait(false)
                );
            (done ? restored : failed).Add(stream.Source);
        }
        states.Clear();
        restored.ExceptWith(failed);
        if (restored.Count == 0)
            return;
        foreach (string source in restored)
            records.Remove(source);
        SaveRecords(records);
        App.Logger?.WriteLine(LOG_IDENT, "Music is back at its normal volume");
    }

    private static Dictionary<string, MusicVolumeRecord> LoadRecords()
    {
        Dictionary<string, MusicVolumeRecord> records = [];
        try
        {
            if (File.Exists(RecordFile))
                records = JsonFile.Deserialize<Dictionary<string, MusicVolumeRecord>>(RecordFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The saved music volume could not be read: " + ex.Message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The saved music volume was damaged and is ignored: " + ex.Message);
            SaveRecords(records);
        }
        return records;
    }

    private static void SaveRecords(Dictionary<string, MusicVolumeRecord> records)
    {
        try
        {
            foreach (string source in NormalVolumes.Keys.Except(records.Keys))
                NormalVolumes.TryRemove(source, out _);
            foreach ((string source, MusicVolumeRecord record) in records)
                NormalVolumes[source] = record.Normal;
            if (records.Count == 0)
                File.Delete(RecordFile);
            else
                JsonFile.SerializeAtomic(RecordFile, records, createBackup: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The music volume could not be saved: " + ex.Message);
        }
    }
}
