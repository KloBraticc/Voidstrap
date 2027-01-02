using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using NAudio.CoreAudioApi;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class ClipperSettingsViewModel : NotifyPropertyChangedViewModel
{
    public static ClipperSettingsViewModel Instance { get; } = new();

    private ClipperSettingsViewModel()
    {
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
    }

    private static ClipperPreferences Current => ClipperPreferences.FromSettings(App.Settings.Prop);

    public async Task ReloadAsync()
    {
        OnPropertyChanged(string.Empty);
        if (!SupportsAudioDeviceSelection)
            return;
        ClipperPreferences current = Current;
        (List<ChoiceOption<string>> outputs, List<ChoiceOption<string>> microphones) = await Task.Run(() =>
            (DeviceOptions(DataFlow.Render, current.OutputDevice), DeviceOptions(DataFlow.Capture, current.MicrophoneDevice)));
        ShowDevices(OutputDevices, outputs);
        ShowDevices(MicrophoneDevices, microphones);
        OnPropertyChanged(nameof(OutputDevice));
        OnPropertyChanged(nameof(MicrophoneDevice));
    }

    public IReadOnlyList<ChoiceOption<string>> Modes { get; } =
        [new("record", static () => Strings.Ui_Clipper_ModeRecord), new("clip", static () => Strings.Ui_Clipper_ModeClip)];

    public IReadOnlyList<ChoiceOption<int>> Buffers { get; } =
        Options(Current.BufferSeconds, static seconds => string.Format(Strings.Ui_Clipper_Seconds, seconds), 15, 30, 60, 120, 300);

    public IReadOnlyList<ChoiceOption<int>> Qualities { get; } =
    [
        new(0, static () => Strings.Ui_Clipper_QualityLowShort),
        new(1, static () => Strings.Ui_Clipper_QualityMediumShort),
        new(2, static () => Strings.Ui_Clipper_QualityHighShort),
        new(3, static () => Strings.Ui_Clipper_QualityUltraShort),
    ];

    public IReadOnlyList<ChoiceOption<int>> Resolutions { get; } =
        Options(Current.Height, static height => height == 0 ? Strings.Ui_Clipper_ResNative : height + "p", 0, 720, 1080, 1440, 2160);

    public IReadOnlyList<ChoiceOption<int>> FrameRates { get; } =
        Options(Current.Fps, static rate => rate + " FPS", 30, 60, 120, 144);

    public IReadOnlyList<ChoiceOption<string>> Codecs { get; } =
        [new("h264", static () => "H.264"), new("hevc", static () => "HEVC")];

    public IReadOnlyList<ChoiceOption<string>> Formats { get; } =
        [new("mp4", static () => "MP4"), new("mov", static () => "MOV"), new("m4v", static () => "M4V")];

    public IReadOnlyList<ChoiceOption<string>> EncoderPreferences { get; } =
    [
        new("auto", static () => Strings.Common_Automatic),
        new("hardware", static () => Strings.Ui_Clipper_EncoderHardware),
        new("software", static () => Strings.Ui_Clipper_EncoderSoftware),
    ];

    public IReadOnlyList<ChoiceOption<ClipperAudioSource>> AudioSources { get; } =
    [
        new(ClipperAudioSource.Off, static () => Strings.Menu_Mocktail_Choice_Off),
        new(ClipperAudioSource.Desktop, static () => Strings.Ui_Clipper_AudioDesktop),
        .. Voidstrap.Utility.Platform.IsWindows
            ? new ChoiceOption<ClipperAudioSource>[] { new(ClipperAudioSource.Game, static () => Strings.Ui_Clipper_AudioGame) }
            : [],
    ];

    public IReadOnlyList<ChoiceOption<int>> QualityPresets { get; } =
    [
        new(0, static () => Strings.Common_Default),
        new(1, static () => Strings.Ui_Clipper_QualityHighShort),
        new(2, static () => Strings.Menu_Mocktail_Sharpness_Maximum),
        new(-1, static () => Strings.Common_Custom),
    ];

    public IReadOnlyList<ChoiceOption<int>> SampleRates { get; } =
        [new(48_000, static () => "48 kHz"), new(44_100, static () => "44.1 kHz")];

    public IReadOnlyList<ChoiceOption<int>> AudioChannelOptions { get; } =
        [new(2, static () => Strings.Ui_Clipper_AudioStereo), new(1, static () => Strings.Ui_Clipper_AudioMono)];

    public IReadOnlyList<ChoiceOption<int>> AudioBitrateOptions { get; } =
        [.. ClipperPreferences.AudioBitrates.Select(static bitrate => new ChoiceOption<int>(bitrate, () => bitrate / 1000 + " kbps"))];

    public string Mode
    {
        get => Current.Mode;
        set
        {
            Update(draft => draft with { Mode = value == "clip" ? "clip" : "record" });
            OnPropertyChanged(nameof(IsReplay));
        }
    }

    public bool IsReplay => Mode == "clip";

    public int BufferSeconds
    {
        get => Current.BufferSeconds;
        set => Update(draft => draft with { BufferSeconds = Math.Clamp(value, 5, 300) });
    }

    public bool RecordOnGameStart
    {
        get => Current.RecordOnGameStart;
        set => Update(draft => draft with { RecordOnGameStart = value });
    }

    public int ResolutionHeight
    {
        get => Current.Height;
        set
        {
            Update(draft => draft with { Height = Math.Clamp(value, 0, 4320) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public int FrameRate
    {
        get => Current.Fps;
        set
        {
            Update(draft => draft with { Fps = Math.Clamp(value, 15, 240) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public int Quality
    {
        get => Current.Quality;
        set
        {
            Update(draft => draft with { Quality = Math.Clamp(value, 0, 3) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public string Codec
    {
        get => Current.Codec;
        set
        {
            Update(draft => draft with { Codec = value == "hevc" ? "hevc" : "h264" });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public string Format
    {
        get => Current.Format;
        set => Update(draft => draft with { Format = ClipperPreferences.NormalizeFormat(value) });
    }

    public string EncoderPreference
    {
        get => Current.EncoderPreference;
        set => Update(draft => draft with { EncoderPreference = ClipperPreferences.NormalizeEncoderPreference(value) });
    }

    public ClipperAudioSource AudioSource
    {
        get => Current.AudioSource;
        set
        {
            Update(draft => draft with { AudioSource = Enum.IsDefined(value) ? value : ClipperAudioSource.Off });
            OnPropertyChanged(nameof(UsesDesktopAudio));
            OnPropertyChanged(nameof(UsesSystemAudio));
        }
    }

    public bool Microphone
    {
        get => Current.Microphone;
        set => Update(draft => draft with { Microphone = value });
    }

    public ObservableCollection<ChoiceOption<string>> OutputDevices { get; } = [];

    public ObservableCollection<ChoiceOption<string>> MicrophoneDevices { get; } = [];

    public string OutputDevice
    {
        get => Current.OutputDevice;
        set
        {
            if (value != null)
                Update(draft => draft with { OutputDevice = value });
        }
    }

    public string MicrophoneDevice
    {
        get => Current.MicrophoneDevice;
        set
        {
            if (value != null)
                Update(draft => draft with { MicrophoneDevice = value });
        }
    }

    public int OutputVolume
    {
        get => Current.OutputVolume;
        set => Update(draft => draft with { OutputVolume = Math.Clamp(value, 5, 200) });
    }

    public int MicrophoneVolume
    {
        get => Current.MicrophoneVolume;
        set => Update(draft => draft with { MicrophoneVolume = Math.Clamp(value, 5, 200) });
    }

    public bool OutputMuted
    {
        get => Current.OutputMuted;
        set => Update(draft => draft with { OutputMuted = value });
    }

    public bool MicrophoneMuted
    {
        get => Current.MicrophoneMuted;
        set => Update(draft => draft with { MicrophoneMuted = value });
    }

    public bool UsesDesktopAudio => AudioSource == ClipperAudioSource.Desktop;

    public bool UsesSystemAudio => AudioSource != ClipperAudioSource.Off;

    public bool SupportsAudioDeviceSelection => Voidstrap.Utility.Platform.IsWindows;

    public int AudioSampleRate
    {
        get => Current.AudioSampleRate;
        set => Update(draft => draft with { AudioSampleRate = value == 44_100 ? 44_100 : 48_000 });
    }

    public int AudioChannels
    {
        get => Current.AudioChannels;
        set
        {
            Update(draft => draft with
            {
                AudioChannels = value == 1 ? 1 : 2,
                AudioBitrate = ClipperPreferences.NormalizeAudioBitrate(draft.AudioBitrate, value),
            });
            OnPropertyChanged(nameof(AudioBitrate));
        }
    }

    public int AudioBitrate
    {
        get => Current.AudioBitrate;
        set
        {
            Update(draft => draft with { AudioBitrate = ClipperPreferences.NormalizeAudioBitrate(value, draft.AudioChannels) });
            OnPropertyChanged();
        }
    }

    public bool RedBorder
    {
        get => Current.RedBorder;
        set => Update(draft => draft with { RedBorder = value });
    }

    public bool ShowIndicator
    {
        get => Current.ShowIndicator;
        set => Update(draft => draft with { ShowIndicator = value });
    }

    public string OutputFolder
    {
        get => Current.OutputFolder is { Length: > 0 } folder ? folder : ClipLibrary.Folder;
        set
        {
            string folder = value?.Trim() ?? string.Empty;
            if (folder != OutputFolder)
                Update(draft => draft with { OutputFolder = folder });
            OnPropertyChanged();
        }
    }

    public bool AskForRecordings
    {
        get => Current.AskForRecordings;
        set => Update(draft => draft with { AskForRecordings = value });
    }

    public int QualityPreset
    {
        get => Current switch
        {
            { Height: 1080, Fps: 60, Quality: 2, Codec: "h264" } => 0,
            { Height: 1440, Fps: 60, Quality: 3, Codec: "h264" } => 1,
            { Height: 0, Fps: 60, Quality: 3, Codec: "hevc" } => 2,
            _ => -1,
        };
        set
        {
            Update(draft => value switch
            {
                0 => draft with { Height = 1080, Fps = 60, Quality = 2, Codec = "h264" },
                1 => draft with { Height = 1440, Fps = 60, Quality = 3, Codec = "h264" },
                2 => draft with { Height = 0, Fps = 60, Quality = 3, Codec = "hevc" },
                _ => draft,
            });
            OnPropertyChanged(nameof(ResolutionHeight));
            OnPropertyChanged(nameof(FrameRate));
            OnPropertyChanged(nameof(Quality));
            OnPropertyChanged(nameof(Codec));
        }
    }

    public static string Describe(ClipperPreferences preferences)
    {
        List<string> parts =
        [
            preferences.Mode == "clip"
                ? Strings.Ui_Clipper_ModeClip + ", " + string.Format(Strings.Ui_Clipper_Seconds, preferences.BufferSeconds)
                : Strings.Ui_Clipper_ModeRecord,
        ];
        parts.Add(preferences.Height == 0 ? Strings.Ui_Clipper_ResNative : preferences.Height + "p");
        parts.Add(preferences.Fps + " FPS");
        if (preferences.Format != "mp4")
            parts.Add(preferences.Format.ToUpperInvariant());
        parts.Add(preferences.AudioSource == ClipperAudioSource.Off
            ? preferences.Microphone ? Strings.Ui_Clipper_Microphone : Strings.Menu_Mocktail_Choice_Off
            : preferences.AudioSource == ClipperAudioSource.Desktop ? Strings.Ui_Clipper_AudioDesktop : Strings.Ui_Clipper_AudioGame);
        if (preferences.AudioSource != ClipperAudioSource.Off && preferences.Microphone)
            parts.Add(Strings.Ui_Clipper_Microphone);
        return string.Join("  ·  ", parts);
    }

    private void Update(Func<ClipperPreferences, ClipperPreferences> change, [CallerMemberName] string? property = null)
    {
        ClipperPreferences current = Current;
        ClipperPreferences next = change(current);
        if (next == current)
            return;
        next.CopyTo(App.Settings.Prop);
        App.Settings.SaveDeferred();
        OnPropertyChanged(property);
        ClipperService.ApplySettings();
        MenuContainer.SyncClipperHotkey();
    }

    private static List<ChoiceOption<int>> Options(int current, Func<int, string> label, params int[] presets) =>
        [.. presets.Append(current).Distinct().Order().Select(value => new ChoiceOption<int>(value, () => label(value)))];

    private static List<ChoiceOption<string>> DeviceOptions(DataFlow flow, string selected)
    {
        const string LOG_IDENT = "ClipperSettingsViewModel::DeviceOptions";
        List<ChoiceOption<string>> options = [new(string.Empty, static () => Strings.Ui_Sound_SystemDefault)];
        try
        {
            using MMDeviceEnumerator enumerator = new();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (device)
                {
                    string name = device.FriendlyName;
                    options.Add(new(device.ID, () => name));
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Audio devices could not be listed: " + ex.Message);
        }
        if (!string.IsNullOrEmpty(selected) && options.All(option => !string.Equals(option.Value, selected, StringComparison.Ordinal)))
            options.Add(new(selected, static () => Strings.OverlayDiagnostics_Unavailable));
        return options;
    }

    private static void ShowDevices(ObservableCollection<ChoiceOption<string>> shown, List<ChoiceOption<string>> found)
    {
        for (int index = shown.Count - 1; index >= 0; index--)
        {
            if (!found.Exists(option => IsSame(option, shown[index])))
                shown.RemoveAt(index);
        }
        for (int index = 0; index < found.Count; index++)
        {
            if (index >= shown.Count || !IsSame(shown[index], found[index]))
                shown.Insert(index, found[index]);
        }
        while (shown.Count > found.Count)
            shown.RemoveAt(shown.Count - 1);
    }

    private static bool IsSame(ChoiceOption<string> first, ChoiceOption<string> second) =>
        string.Equals(first.Value, second.Value, StringComparison.Ordinal) && string.Equals(first.Label, second.Label, StringComparison.Ordinal);

    private static void Relabel<T>(IReadOnlyList<ChoiceOption<T>> options)
    {
        foreach (ChoiceOption<T> option in options)
            option.Refresh();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Relabel(Modes);
        Relabel(Buffers);
        Relabel(Qualities);
        Relabel(Resolutions);
        Relabel(EncoderPreferences);
        Relabel(AudioSources);
        Relabel(QualityPresets);
        Relabel(AudioChannelOptions);
        Relabel(OutputDevices);
        Relabel(MicrophoneDevices);
        OnPropertyChanged(string.Empty);
    }
}
