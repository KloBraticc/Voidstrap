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

    private ClipperPreferences _draft;

    private IReadOnlyList<ChoiceOption<string>> _outputDevices = [];

    private IReadOnlyList<ChoiceOption<string>> _microphoneDevices = [];

    private ClipperSettingsViewModel()
    {
        _draft = ClipperPreferences.FromSettings(App.Settings.Prop);
        if (string.IsNullOrWhiteSpace(_draft.OutputFolder))
            _draft = _draft with { OutputFolder = ClipLibrary.Folder };
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            _outputDevices = DeviceOptions(DataFlow.Render, _draft.OutputDevice);
            _microphoneDevices = DeviceOptions(DataFlow.Capture, _draft.MicrophoneDevice);
        }
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        ClipperService.StateChanged += OnCaptureStateChanged;
    }

    public IReadOnlyList<ChoiceOption<string>> Modes { get; } =
        [new("record", static () => Strings.Ui_Clipper_ModeRecord), new("clip", static () => Strings.Ui_Clipper_ModeClip)];

    public IReadOnlyList<ChoiceOption<int>> Buffers { get; } =
        Options(30, static seconds => string.Format(Strings.Ui_Clipper_Seconds, seconds), 15, 30, 60, 120, 300);

    public IReadOnlyList<ChoiceOption<int>> Qualities { get; } =
    [
        new(0, static () => Strings.Ui_Clipper_QualityLowShort),
        new(1, static () => Strings.Ui_Clipper_QualityMediumShort),
        new(2, static () => Strings.Ui_Clipper_QualityHighShort),
        new(3, static () => Strings.Ui_Clipper_QualityUltraShort),
    ];

    public IReadOnlyList<ChoiceOption<int>> Resolutions { get; } =
        Options(1080, static height => height == 0 ? Strings.Ui_Clipper_ResNative : height + "p", 0, 720, 1080, 1440, 2160);

    public IReadOnlyList<ChoiceOption<int>> FrameRates { get; } =
        Options(60, static rate => rate + " FPS", 30, 60, 120, 144);

    public IReadOnlyList<ChoiceOption<string>> Codecs { get; } =
        [.. new[] { ("h264", ClipperCapabilities.H264), ("hevc", ClipperCapabilities.Hevc) }
            .Where(codec => NativeClipper.Capabilities.HasFlag(codec.Item2))
            .Select(static codec => new ChoiceOption<string>(codec.Item1, () => codec.Item1 == "hevc" ? "HEVC" : "H.264"))];

    public IReadOnlyList<ChoiceOption<string>> Formats { get; } =
        [.. new[] { ("mp4", ClipperCapabilities.Mp4), ("mov", ClipperCapabilities.Mov), ("m4v", ClipperCapabilities.M4v) }
            .Where(format => NativeClipper.Capabilities.HasFlag(format.Item2))
            .Select(static format => new ChoiceOption<string>(format.Item1, () => format.Item1.ToUpperInvariant()))];

    public IReadOnlyList<ChoiceOption<string>> EncoderPreferences { get; } =
        [.. new (string Value, ClipperCapabilities Capability, Func<string> Label)[]
        {
            ("auto", ClipperCapabilities.EncoderAuto, static () => Strings.Ui_Clipper_EncoderAuto),
            ("hardware", ClipperCapabilities.EncoderHardware, static () => Strings.Ui_Clipper_EncoderHardware),
            ("software", ClipperCapabilities.EncoderSoftware, static () => Strings.Ui_Clipper_EncoderSoftware),
        }.Where(encoder => NativeClipper.Capabilities.HasFlag(encoder.Item2)).Select(static encoder => new ChoiceOption<string>(encoder.Item1, encoder.Item3))];

    public IReadOnlyList<ChoiceOption<ClipperAudioSource>> AudioSources { get; } =
        [.. new (ClipperAudioSource Value, ClipperCapabilities Capability, Func<string> Label)[]
        {
            (ClipperAudioSource.Off, ClipperCapabilities.AudioOff, static () => Strings.Ui_Clipper_AudioOff),
            (ClipperAudioSource.Desktop, ClipperCapabilities.AudioDesktop, static () => Strings.Ui_Clipper_AudioDesktop),
            (ClipperAudioSource.Game, ClipperCapabilities.AudioGame, static () => Strings.Ui_Clipper_AudioVoidstrap),
        }.Where(source => NativeClipper.Capabilities.HasFlag(source.Item2)).Select(static source => new ChoiceOption<ClipperAudioSource>(source.Item1, source.Item3))];

    public bool SupportsGameAudio { get; } = NativeClipper.Capabilities.HasFlag(ClipperCapabilities.AudioGame);

    public IReadOnlyList<ChoiceOption<int>> QualityPresets { get; } =
    [
        new(0, static () => Strings.Ui_Clipper_PresetStandard),
        new(1, static () => Strings.Ui_Clipper_PresetHigh),
        new(2, static () => Strings.Ui_Clipper_PresetMaximum),
        new(-1, static () => Strings.Ui_Clipper_PresetCustom),
    ];

    public IReadOnlyList<ChoiceOption<int>> SampleRates { get; } =
        [new(48_000, static () => "48 kHz"), new(44_100, static () => "44.1 kHz")];

    public IReadOnlyList<ChoiceOption<int>> AudioChannelOptions { get; } =
        [new(2, static () => Strings.Ui_Clipper_AudioStereo), new(1, static () => Strings.Ui_Clipper_AudioMono)];

    public IReadOnlyList<ChoiceOption<int>> AudioBitrateOptions { get; } =
        [.. new[] { 128_000, 160_000, 192_000, 256_000 }
            .Select(static bitrate => new ChoiceOption<int>(bitrate, () => bitrate / 1000 + " kbps"))];

    public string Mode
    {
        get => _draft.Mode;
        set
        {
            Update(_draft with { Mode = value == "clip" ? "clip" : "record" });
            OnPropertyChanged(nameof(IsReplay));
        }
    }

    public bool IsReplay => Mode == "clip";

    public int BufferSeconds
    {
        get => _draft.BufferSeconds;
        set => Update(_draft with { BufferSeconds = Math.Clamp(value, 5, 300) });
    }

    public bool RecordOnGameStart
    {
        get => _draft.RecordOnGameStart;
        set => Update(_draft with { RecordOnGameStart = value });
    }

    public int ResolutionHeight
    {
        get => _draft.Height;
        set
        {
            Update(_draft with { Height = Math.Clamp(value, 0, 4320) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public int FrameRate
    {
        get => _draft.Fps;
        set
        {
            Update(_draft with { Fps = Math.Clamp(value, 15, 240) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public int Quality
    {
        get => _draft.Quality;
        set
        {
            Update(_draft with { Quality = Math.Clamp(value, 0, 3) });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public string Codec
    {
        get => _draft.Codec;
        set
        {
            Update(_draft with { Codec = value == "hevc" ? "hevc" : "h264" });
            OnPropertyChanged(nameof(QualityPreset));
        }
    }

    public string Format
    {
        get => _draft.Format;
        set => Update(_draft with { Format = ClipperPreferences.NormalizeFormat(value) });
    }

    public string EncoderPreference
    {
        get => _draft.EncoderPreference;
        set => Update(_draft with { EncoderPreference = ClipperPreferences.NormalizeEncoderPreference(value) });
    }

    public ClipperAudioSource AudioSource
    {
        get => _draft.AudioSource;
        set
        {
            Update(_draft with { AudioSource = Enum.IsDefined(value) ? value : ClipperAudioSource.Off });
            OnPropertyChanged(nameof(UsesDesktopAudio));
            OnPropertyChanged(nameof(UsesSystemAudio));
        }
    }

    public bool Microphone
    {
        get => _draft.Microphone;
        set => Update(_draft with { Microphone = value });
    }

    public IReadOnlyList<ChoiceOption<string>> OutputDevices => _outputDevices;

    public IReadOnlyList<ChoiceOption<string>> MicrophoneDevices => _microphoneDevices;

    public string OutputDevice
    {
        get => _draft.OutputDevice;
        set => Update(_draft with { OutputDevice = value ?? string.Empty });
    }

    public string MicrophoneDevice
    {
        get => _draft.MicrophoneDevice;
        set => Update(_draft with { MicrophoneDevice = value ?? string.Empty });
    }

    public int OutputVolume
    {
        get => _draft.OutputVolume;
        set => Update(_draft with { OutputVolume = Math.Clamp(value, 5, 200) });
    }

    public int MicrophoneVolume
    {
        get => _draft.MicrophoneVolume;
        set => Update(_draft with { MicrophoneVolume = Math.Clamp(value, 5, 200) });
    }

    public bool OutputMuted
    {
        get => _draft.OutputMuted;
        set => Update(_draft with { OutputMuted = value });
    }

    public bool MicrophoneMuted
    {
        get => _draft.MicrophoneMuted;
        set => Update(_draft with { MicrophoneMuted = value });
    }

    public bool UsesDesktopAudio => AudioSource == ClipperAudioSource.Desktop;

    public bool UsesSystemAudio => AudioSource != ClipperAudioSource.Off;

    public bool SupportsAudioDeviceSelection => Voidstrap.Utility.Platform.IsWindows;

    public int AudioSampleRate
    {
        get => _draft.AudioSampleRate;
        set => Update(_draft with { AudioSampleRate = value == 44_100 ? 44_100 : 48_000 });
    }

    public int AudioChannels
    {
        get => _draft.AudioChannels;
        set
        {
            int channels = value == 1 ? 1 : 2;
            int bitrate = channels == 1 && !Voidstrap.Utility.Platform.UsesLinuxHost && _draft.AudioBitrate > 192_000
                ? 192_000
                : _draft.AudioBitrate;
            Update(_draft with { AudioChannels = channels, AudioBitrate = bitrate });
        }
    }

    public int AudioBitrate
    {
        get => _draft.AudioBitrate;
        set => Update(_draft with
        {
            AudioBitrate = new[] { 128_000, 160_000, 192_000, 256_000 }.Contains(value)
                && (value < 256_000 || AudioChannels == 2 || Voidstrap.Utility.Platform.UsesLinuxHost)
                ? value
                : 160_000,
        });
    }

    public bool RedBorder
    {
        get => _draft.RedBorder;
        set => Update(_draft with { RedBorder = value });
    }

    public bool ShowIndicator
    {
        get => _draft.ShowIndicator;
        set => Update(_draft with { ShowIndicator = value });
    }

    public string OutputFolder
    {
        get => _draft.OutputFolder;
        set => Update(_draft with { OutputFolder = value ?? string.Empty });
    }

    public int QualityPreset
    {
        get => _draft switch
        {
            { Height: 1080, Fps: 60, Quality: 2, Codec: "h264" } => 0,
            { Height: 1440, Fps: 60, Quality: 3, Codec: "h264" } => 1,
            { Height: 0, Fps: 60, Quality: 3 } when _draft.Codec == MaximumCodec => 2,
            _ => -1,
        };
        set
        {
            ClipperPreferences preset = value switch
            {
                0 => _draft with { Height = 1080, Fps = 60, Quality = 2, Codec = "h264" },
                1 => _draft with { Height = 1440, Fps = 60, Quality = 3, Codec = "h264" },
                2 => _draft with { Height = 0, Fps = 60, Quality = 3, Codec = MaximumCodec },
                _ => _draft,
            };
            if (preset != _draft)
            {
                _draft = preset;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ResolutionHeight));
                OnPropertyChanged(nameof(FrameRate));
                OnPropertyChanged(nameof(Quality));
                OnPropertyChanged(nameof(Codec));
                OnPropertyChanged(nameof(QualityPreset));
                NotifySummaryChanged();
                Persist();
            }
        }
    }

    private string MaximumCodec => NativeClipper.Capabilities.HasFlag(ClipperCapabilities.Hevc) ? "hevc" : "h264";

    public string Summary => Describe(_draft, includeAdvanced: true);

    public bool HasPendingSettings => ClipperService.HasPendingSettings;

    public bool CanRestartCapture => HasPendingSettings && !ClipperService.Recording && ClipperService.Status.Recording == 0;

    public string PendingMessage => ClipperService.Recording || ClipperService.Status.Recording != 0
        ? Strings.Ui_Clipper_PendingRecordingMessage
        : Strings.Ui_Clipper_PendingBannerMessage;

    public void RestartCapture()
    {
        if (!HasPendingSettings || ClipperService.Recording || ClipperService.Status.Recording != 0)
            return;
        System.Windows.Window? owner = System.Windows.Application.Current?.MainWindow;
        System.Windows.MessageBoxResult result = owner == null
            ? System.Windows.MessageBox.Show(Strings.Ui_Clipper_RestartReplayPrompt, Strings.Ui_Clipper_Title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question)
            : System.Windows.MessageBox.Show(owner, Strings.Ui_Clipper_RestartReplayPrompt, Strings.Ui_Clipper_Title, System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
        if (result == System.Windows.MessageBoxResult.Yes)
            ClipperService.ApplySettings();
    }

    public static string Describe(ClipperPreferences preferences, bool includeAdvanced = false)
    {
        List<string> parts =
        [
            preferences.Mode == "clip"
                ? string.Format(Strings.Ui_Clipper_SummaryReplay, preferences.BufferSeconds)
                : Strings.Ui_Clipper_SummaryRecord,
        ];
        parts.Add(preferences.Height == 0 ? Strings.Ui_Clipper_ResNative : preferences.Height + "p");
        parts.Add(preferences.Fps + " FPS");
        if (includeAdvanced || preferences.Format != "mp4")
            parts.Add(preferences.Format.ToUpperInvariant());
        if (includeAdvanced)
            parts.Add(preferences.Codec == "hevc" ? "HEVC" : "H.264");
        parts.Add(preferences.AudioSource == ClipperAudioSource.Off
            ? preferences.Microphone ? Strings.Ui_Clipper_Microphone : Strings.Ui_Clipper_AudioOff
            : preferences.AudioSource == ClipperAudioSource.Desktop ? Strings.Ui_Clipper_AudioDesktop : Strings.Ui_Clipper_AudioVoidstrap);
        if (preferences.AudioSource != ClipperAudioSource.Off && preferences.Microphone)
            parts.Add(Strings.Ui_Clipper_Microphone);
        return string.Join("  ·  ", parts);
    }

    private void Update(ClipperPreferences next, [CallerMemberName] string? property = null)
    {
        if (next == _draft)
            return;
        _draft = next;
        OnPropertyChanged(property);
        NotifySummaryChanged();
        Persist();
    }

    private void Persist()
    {
        _draft.CopyTo(App.Settings.Prop);
        App.Settings.SaveDeferred();
        ClipperService.ApplySavedSettings();
        MenuContainer.SyncClipperHotkey();
    }

    private void NotifySummaryChanged()
    {
        OnPropertyChanged(nameof(Summary));
    }

    private static List<ChoiceOption<int>> Options(int current, Func<int, string> label, params int[] presets) =>
        [.. presets.Append(current).Distinct().Order().Select(value => new ChoiceOption<int>(value, () => label(value)))];

    private static IReadOnlyList<ChoiceOption<string>> DeviceOptions(DataFlow flow, string selected)
    {
        List<ChoiceOption<string>> options = [new(string.Empty, static () => Strings.Ui_Clipper_DefaultAudioDevice)];
        try
        {
            using MMDeviceEnumerator enumerator = new();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                string id = device.ID;
                string name = device.FriendlyName;
                options.Add(new(id, () => name));
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            App.Logger?.WriteLine("ClipperSettingsViewModel::DeviceOptions", "Audio devices could not be listed: " + ex.Message);
        }
        if (!string.IsNullOrEmpty(selected) && options.All(option => !string.Equals(option.Value, selected, StringComparison.Ordinal)))
            options.Add(new(selected, static () => Strings.Ui_Clipper_UnavailableAudioDevice));
        return options;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(string.Empty);

    private void OnCaptureStateChanged()
    {
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action(NotifyCaptureState));
            return;
        }
        NotifyCaptureState();
    }

    private void NotifyCaptureState()
    {
        OnPropertyChanged(nameof(HasPendingSettings));
        OnPropertyChanged(nameof(CanRestartCapture));
        OnPropertyChanged(nameof(PendingMessage));
    }
}
