namespace Voidstrap.Integrations.Clipper;

internal enum ClipperAudioSource
{
    Off,
    Desktop,
    Game,
}

internal sealed record ClipperPreferences
{
    public string Mode { get; init; } = "record";

    public int BufferSeconds { get; init; } = 30;

    public bool RecordOnGameStart { get; init; }

    public int Height { get; init; } = 1080;

    public int Fps { get; init; } = 60;

    public int Quality { get; init; } = 2;

    public string Codec { get; init; } = "h264";

    public string Format { get; init; } = "mp4";

    public string EncoderPreference { get; init; } = "auto";

    public ClipperAudioSource AudioSource { get; init; } = ClipperAudioSource.Desktop;

    public bool Microphone { get; init; }

    public int AudioSampleRate { get; init; } = 48_000;

    public int AudioChannels { get; init; } = 2;

    public int AudioBitrate { get; init; } = 160_000;

    public string OutputDevice { get; init; } = string.Empty;

    public string MicrophoneDevice { get; init; } = string.Empty;

    public int OutputVolume { get; init; } = 100;

    public int MicrophoneVolume { get; init; } = 100;

    public bool OutputMuted { get; init; }

    public bool MicrophoneMuted { get; init; }

    public bool RedBorder { get; init; } = true;

    public bool ShowIndicator { get; init; } = true;

    public string OutputFolder { get; init; } = string.Empty;

    public bool AskForRecordings { get; init; } = true;

    public OverlayShortcut SaveShortcut { get; init; } = new();

    public OverlayShortcut RecordShortcut { get; init; } = new();

    public bool ShortcutDefaultsUpdated { get; init; }

    public static ClipperPreferences FromSettings(AppSettings settings)
    {
        ClipperAudioSource audio = ParseAudio(settings.ClipperAudioSource, settings.ClipperGameAudio);
        if (audio == ClipperAudioSource.Game && !Voidstrap.Utility.Platform.IsWindows)
            audio = ClipperAudioSource.Off;
        (OverlayShortcut save, OverlayShortcut record) = FromSettingsShortcuts(settings);
        return new ClipperPreferences
        {
            Mode = settings.ClipperMode == "clip" ? "clip" : "record",
            BufferSeconds = Math.Clamp(settings.ClipperBufferSeconds, 5, 300),
            RecordOnGameStart = settings.ClipperRecordOnGameStart,
            Height = Math.Clamp(settings.ClipperResolutionHeight, 0, 4320),
            Fps = Math.Clamp(settings.ClipperFps, 15, 240),
            Quality = Math.Clamp(settings.ClipperQuality, 0, 3),
            Codec = settings.ClipperCodec == "hevc" ? "hevc" : "h264",
            Format = NormalizeFormat(settings.ClipperFormat),
            EncoderPreference = NormalizeEncoderPreference(settings.ClipperEncoderPreference),
            AudioSource = audio,
            Microphone = settings.ClipperMicrophone,
            AudioSampleRate = NormalizeSampleRate(settings.ClipperAudioSampleRate),
            AudioChannels = settings.ClipperAudioChannels == 1 ? 1 : 2,
            AudioBitrate = NormalizeAudioBitrate(settings.ClipperAudioBitrate),
            OutputDevice = settings.ClipperOutputDevice ?? string.Empty,
            MicrophoneDevice = settings.ClipperMicrophoneDevice ?? string.Empty,
            OutputVolume = Math.Clamp(settings.ClipperOutputVolume, 5, 200),
            MicrophoneVolume = Math.Clamp(settings.ClipperMicrophoneVolume, 5, 200),
            OutputMuted = settings.ClipperOutputMuted,
            MicrophoneMuted = settings.ClipperMicrophoneMuted,
            RedBorder = settings.ClipperRedBorder,
            ShowIndicator = settings.ClipperShowIndicator,
            OutputFolder = settings.ClipperOutputFolder ?? string.Empty,
            AskForRecordings = settings.VoidEditAskForRecordings,
            SaveShortcut = Copy(save),
            RecordShortcut = Copy(record),
            ShortcutDefaultsUpdated = settings.ClipperShortcutDefaultsUpdated,
        };
    }

    public void CopyTo(AppSettings settings)
    {
        settings.ClipperMode = Mode;
        settings.ClipperBufferSeconds = Math.Clamp(BufferSeconds, 5, 300);
        settings.ClipperRecordOnGameStart = RecordOnGameStart;
        settings.ClipperResolutionHeight = Math.Clamp(Height, 0, 4320);
        settings.ClipperFps = Math.Clamp(Fps, 15, 240);
        settings.ClipperQuality = Math.Clamp(Quality, 0, 3);
        settings.ClipperCodec = Codec == "hevc" ? "hevc" : "h264";
        settings.ClipperFormat = NormalizeFormat(Format);
        settings.ClipperEncoderPreference = NormalizeEncoderPreference(EncoderPreference);
        settings.ClipperAudioSource = AudioSource.ToString();
        settings.ClipperGameAudio = AudioSource != ClipperAudioSource.Off;
        settings.ClipperMicrophone = Microphone;
        settings.ClipperAudioSampleRate = NormalizeSampleRate(AudioSampleRate);
        settings.ClipperAudioChannels = AudioChannels == 1 ? 1 : 2;
        settings.ClipperAudioBitrate = NormalizeAudioBitrate(AudioBitrate);
        settings.ClipperOutputDevice = OutputDevice ?? string.Empty;
        settings.ClipperMicrophoneDevice = MicrophoneDevice ?? string.Empty;
        settings.ClipperOutputVolume = Math.Clamp(OutputVolume, 5, 200);
        settings.ClipperMicrophoneVolume = Math.Clamp(MicrophoneVolume, 5, 200);
        settings.ClipperOutputMuted = OutputMuted;
        settings.ClipperMicrophoneMuted = MicrophoneMuted;
        settings.ClipperRedBorder = RedBorder;
        settings.ClipperShowIndicator = ShowIndicator;
        settings.ClipperOutputFolder = string.IsNullOrWhiteSpace(OutputFolder) ? string.Empty : OutputFolder.Trim();
        settings.VoidEditAskForRecordings = AskForRecordings;
        settings.ClipperSaveShortcut = Copy(SaveShortcut);
        settings.ClipperRecordShortcut = Copy(RecordShortcut);
        settings.ClipperShortcutsSplit = true;
        settings.ClipperShortcutDefaultsUpdated = true;
        settings.ClipperShortcut = Mode == "clip" ? Copy(SaveShortcut) : Copy(RecordShortcut);
    }

    private static (OverlayShortcut Save, OverlayShortcut Record) FromSettingsShortcuts(AppSettings settings)
    {
        (OverlayShortcut save, OverlayShortcut record) = settings.ClipperShortcutsSplit
            ? (Copy(settings.ClipperSaveShortcut), Copy(settings.ClipperRecordShortcut))
            : (Copy(settings.ClipperShortcut ?? ClipperService.DefaultShortcut), Copy(settings.ClipperShortcut ?? ClipperService.DefaultShortcut));
        if (!settings.ClipperShortcutDefaultsUpdated)
        {
            OverlayShortcut oldDefault = new() { Modifiers = OverlayShortcut.Alt, Key = 0x79 };
            if (save.SameAs(oldDefault))
                save = Copy(ClipperService.DefaultShortcut);
            if (record.SameAs(oldDefault))
                record = Copy(ClipperService.DefaultShortcut);
        }
        return (save, record);
    }

    private static ClipperAudioSource ParseAudio(string? value, bool legacyGameAudio)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && Enum.TryParse(value, ignoreCase: true, out ClipperAudioSource parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }
        if (string.Equals(value, "Voidstrap", StringComparison.OrdinalIgnoreCase))
            return ClipperAudioSource.Game;
        return legacyGameAudio ? ClipperAudioSource.Desktop : ClipperAudioSource.Off;
    }

    private static OverlayShortcut Copy(OverlayShortcut? shortcut) =>
        shortcut == null ? new OverlayShortcut() : new OverlayShortcut { Key = shortcut.Key, Modifiers = shortcut.Modifiers };

    private static int NormalizeSampleRate(int rate) => rate == 44_100 ? 44_100 : 48_000;

    private static int NormalizeAudioBitrate(int bitrate)
    {
        int[] supported = [128_000, 160_000, 192_000, 256_000];
        return supported.Contains(bitrate) ? bitrate : 160_000;
    }

    public static string NormalizeFormat(string? format) => format?.ToLowerInvariant() switch
    {
        "mov" => "mov",
        "m4v" => "m4v",
        _ => "mp4",
    };

    public static string Extension(string format) => "." + NormalizeFormat(format);

    public static string NormalizeEncoderPreference(string? preference) => preference?.ToLowerInvariant() switch
    {
        "hardware" => "hardware",
        "software" => "software",
        _ => "auto",
    };

    public static bool NeedsNewCapture(ClipperPreferences current, ClipperPreferences next) =>
        current.Mode != next.Mode
        || current.BufferSeconds != next.BufferSeconds
        || current.Height != next.Height
        || current.Fps != next.Fps
        || current.Quality != next.Quality
        || current.Codec != next.Codec
        || current.Format != next.Format
        || current.EncoderPreference != next.EncoderPreference
        || current.AudioSource != next.AudioSource
        || current.Microphone != next.Microphone
        || current.AudioSampleRate != next.AudioSampleRate
        || current.AudioChannels != next.AudioChannels
        || current.AudioBitrate != next.AudioBitrate
        || current.OutputDevice != next.OutputDevice
        || current.MicrophoneDevice != next.MicrophoneDevice
        || current.OutputVolume != next.OutputVolume
        || current.MicrophoneVolume != next.MicrophoneVolume
        || current.OutputMuted != next.OutputMuted
        || current.MicrophoneMuted != next.MicrophoneMuted;
}
