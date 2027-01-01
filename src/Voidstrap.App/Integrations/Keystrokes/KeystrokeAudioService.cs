using System.Buffers.Binary;
using System.Security.Cryptography;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Voidstrap.Integrations.Keystrokes;

internal static class KeystrokeAudioService
{
    private const string DockOpenCue = "DockOpen";
    private const string DockCloseCue = "DockClose";
    private const string CustomPrefix = "custom:";
    private const int MaxExternalSounds = 4;
    private const int MaxCustomSeconds = 5;

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, float[]?> Sounds = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(string Key, int Volume), string> ExternalFiles = [];
    private static readonly Lazy<string?> ExternalPlayer = new(FindExternalPlayer);
    private static int _externalSounds;
    private static int _dockCueRequest;

    public static void PrepareKeySounds()
    {
        AppSettings settings = App.Settings.Prop;
        List<string> wanted = [];
        if (settings.KeystrokesKeyboardSound)
            wanted.Add(SoundKey(settings.KeystrokesKeyboardSoundPack, settings.KeystrokesKeyboardCustomWav));
        if (settings.KeystrokesMouseSound)
            wanted.Add(SoundKey(settings.KeystrokesMouseSoundPack, settings.KeystrokesMouseCustomWav));
        if (wanted.Count > 0)
            _ = Task.Run(() => Prepare(wanted));
    }

    public static void PlayPress(string name)
    {
        AppSettings settings = App.Settings.Prop;
        bool mouse = KeystrokeKeyNames.IsMouseButton(name);
        if (mouse ? settings.KeystrokesMouseSound : settings.KeystrokesKeyboardSound)
            PlaySample(mouse);
    }

    public static void PlaySample(bool mouse)
    {
        AppSettings settings = App.Settings.Prop;
        if (mouse)
            Play(settings.KeystrokesMouseSoundPack, settings.KeystrokesMouseCustomWav, KeystrokeSoundPacks.DefaultMouse, settings.KeystrokesMouseVolume);
        else
            Play(settings.KeystrokesKeyboardSoundPack, settings.KeystrokesKeyboardCustomWav, KeystrokeSoundPacks.DefaultKeyboard, settings.KeystrokesKeyboardVolume);
    }

    internal static void PrepareDockSounds()
    {
        if (App.Settings.Prop.SessionDockSounds)
            _ = Task.Run(() => Prepare([DockOpenCue, DockCloseCue]));
    }

    internal static async Task PlayDockTransitionAsync(bool opening)
    {
        const string LOG_IDENT = "KeystrokeAudioService::PlayDockTransitionAsync";

        int request = Interlocked.Increment(ref _dockCueRequest);
        if (!App.Settings.Prop.SessionDockSounds)
            return;
        try
        {
            string cue = opening ? DockOpenCue : DockCloseCue;
            await Task.Run(() =>
            {
                if (GetSound(cue) is { } samples && CanPlayDockCue(request))
                    PlaySound(cue, samples, 1, Strings.Ui_Mods_SessionDock, () => CanPlayDockCue(request));
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Dock audio could not be played: " + ex.Message);
        }
    }

    private static bool CanPlayDockCue(int request) =>
        App.Settings.Prop.SessionDockSounds && request == Volatile.Read(ref _dockCueRequest);

    private static void Prepare(IEnumerable<string> keys)
    {
        foreach (string key in keys)
            GetSound(key);
        if (Voidstrap.Utility.Platform.IsWindows)
            KeystrokeSoundPlayer.Open();
        else
            _ = ExternalPlayer.Value;
    }

    private static void Play(string pack, string? customPath, string fallback, double volume)
    {
        volume = Math.Clamp(volume, 0, 1);
        if (volume < 0.01)
            return;
        string key = SoundKey(pack, customPath);
        float[]? samples = GetSound(key);
        if (samples == null)
        {
            key = fallback;
            samples = GetSound(key);
        }
        if (samples != null)
            PlaySound(key, samples, volume, Strings.Ui_Keystrokes_Title, null);
    }

    private static void PlaySound(string key, float[] samples, double volume, string streamName, Func<bool>? stillWanted)
    {
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            KeystrokeSoundPlayer.Play(samples, volume);
            return;
        }
        if (Interlocked.Increment(ref _externalSounds) > MaxExternalSounds)
        {
            Interlocked.Decrement(ref _externalSounds);
            return;
        }
        _ = Task.Run(() => PlayExternal(key, samples, volume, streamName, stillWanted));
    }

    private static void PlayExternal(string key, float[] samples, double volume, string streamName, Func<bool>? stillWanted)
    {
        const string LOG_IDENT = "KeystrokeAudioService::PlayExternal";

        try
        {
            if (stillWanted?.Invoke() == false)
                return;
            if (Voidstrap.Utility.Platform.UsesLinuxHost
                && Voidstrap.Platform.Linux.LinuxPcmPlayback.TryPlay(streamName, ToPcm(samples, volume), KeystrokeSoundPacks.SampleRate, 2))
                return;
            if (ExternalPlayer.Value is not { } player || stillWanted?.Invoke() == false)
                return;

            ProcessStartInfo start = new() { FileName = player, UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(GetExternalFile(key, samples, volume));
            using Process? process = Process.Start(start);
            // Without a sound output the players on Linux wait for one forever and no other sound gets its turn.
            if (Voidstrap.Utility.Platform.UsesLinuxHost && process?.WaitForExit(TimeSpan.FromSeconds(MaxCustomSeconds * 2)) == false)
                process.Kill();
            else
                process?.WaitForExit();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The sound could not be played: " + ex.Message);
        }
        finally
        {
            Interlocked.Decrement(ref _externalSounds);
        }
    }

    private static string? FindExternalPlayer()
    {
        const string macPlayer = "/usr/bin/afplay";
        if (Voidstrap.Utility.Platform.IsMacOS)
            return File.Exists(macPlayer) ? macPlayer : null;

        Core.SystemProcessService processes = new();
        return new[] { "pw-play", "paplay", "aplay" }.Select(processes.FindExecutable).FirstOrDefault(static path => path != null);
    }

    private static string SoundKey(string? pack, string? customPath)
    {
        if (!string.Equals(pack, KeystrokeSoundPacks.Custom, StringComparison.OrdinalIgnoreCase))
            return pack ?? string.Empty;
        if (string.IsNullOrWhiteSpace(customPath))
            return string.Empty;
        return CustomPrefix + File.GetLastWriteTimeUtc(customPath).Ticks.ToString(CultureInfo.InvariantCulture) + ":" + customPath;
    }

    private static float[]? GetSound(string key)
    {
        lock (Gate)
        {
            if (Sounds.TryGetValue(key, out float[]? samples))
                return samples;
            samples = LoadSound(key);
            Sounds[key] = samples;
            return samples;
        }
    }

    private static float[]? LoadSound(string key)
    {
        const string LOG_IDENT = "KeystrokeAudioService::LoadSound";

        if (KeystrokeSoundPacks.Create(key) is { } pack)
            return pack;
        try
        {
            if (key is DockOpenCue or DockCloseCue)
            {
                using Stream resource = typeof(KeystrokeAudioService).Assembly.GetManifestResourceStream($"Voidstrap.Resources.SessionDock.{key}.wav")
                    ?? throw new FileNotFoundException($"Missing embedded dock cue {key}");
                using WaveFileReader cue = new(resource);
                return ReadSamples(cue.ToSampleProvider());
            }
            if (!key.StartsWith(CustomPrefix, StringComparison.Ordinal))
                return null;

            string path = key[(key.IndexOf(':', CustomPrefix.Length) + 1)..];
            if (!File.Exists(path))
                return null;
            using WaveStream wave = Voidstrap.Utility.Platform.IsWindows ? new AudioFileReader(path) : new WaveFileReader(path);
            float[] samples = ReadSamples(wave.ToSampleProvider());
            KeystrokeSoundPacks.Normalize(samples);
            return samples.Length == 0 ? null : samples;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The sound could not be loaded: " + ex.Message);
            return null;
        }
    }

    private static float[] ReadSamples(ISampleProvider source)
    {
        source = source.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(source),
            2 => source,
            _ => new MultiplexingSampleProvider([source], 2),
        };
        if (source.WaveFormat.SampleRate != KeystrokeSoundPacks.SampleRate)
            source = new WdlResamplingSampleProvider(source, KeystrokeSoundPacks.SampleRate);

        const int limit = KeystrokeSoundPacks.SampleRate * 2 * MaxCustomSeconds;
        List<float> samples = [];
        float[] buffer = new float[KeystrokeSoundPacks.SampleRate / 5 * 2];
        while (samples.Count < limit && source.Read(buffer.AsSpan()) is > 0 and var read)
            samples.AddRange(buffer.AsSpan(0, Math.Min(read, limit - samples.Count)));
        return [.. samples];
    }

    private static byte[] ToPcm(float[] samples, double volume)
    {
        byte[] pcm = new byte[samples.Length * sizeof(short)];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * sizeof(short)), (short)Math.Clamp(samples[i] * volume * short.MaxValue, short.MinValue, short.MaxValue));
        return pcm;
    }

    private static string GetExternalFile(string key, float[] samples, double volume)
    {
        (string, int) id = (key, (int)Math.Round(volume * 100));
        lock (Gate)
        {
            if (ExternalFiles.TryGetValue(id, out string? known) && File.Exists(known))
                return known;

            byte[] pcm = ToPcm(samples, volume);
            string folder = Path.Combine(Paths.Temp, "KeystrokeAudio");
            string file = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(pcm)) + ".wav");
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(folder);
                string partial = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                using (WaveFileWriter writer = new(partial, new WaveFormat(KeystrokeSoundPacks.SampleRate, 16, 2)))
                    writer.Write(pcm, 0, pcm.Length);
                File.Move(partial, file, overwrite: true);
            }
            ExternalFiles[id] = file;
            return file;
        }
    }
}
