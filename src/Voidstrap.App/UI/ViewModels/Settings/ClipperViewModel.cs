using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class ClipperViewModel : NotifyPropertyChangedViewModel
{
    public ClipperViewModel()
    {
        ResetClipperShortcutCommand = new RelayCommand(() => ClipperShortcut = ClipperService.DefaultShortcut);
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
    }

    private static AppSettings Settings => App.Settings.Prop;

    public IReadOnlyList<ClipperOption<string>> ClipperModes { get; } =
        [new("record", static () => Strings.Ui_Clipper_ModeRecord), new("clip", static () => Strings.Ui_Clipper_ModeClip)];

    public IReadOnlyList<ClipperOption<int>> ClipperBuffers { get; } =
        Options(ClipperService.BufferSeconds, static seconds => string.Format(Strings.Ui_Clipper_Seconds, seconds), 15, 30, 60, 120);

    public IReadOnlyList<ClipperOption<int>> ClipperQualities { get; } =
    [
        new(0, static () => Strings.Ui_Clipper_QualityLowShort),
        new(1, static () => Strings.Ui_Clipper_QualityMediumShort),
        new(2, static () => Strings.Ui_Clipper_QualityHighShort),
        new(3, static () => Strings.Ui_Clipper_QualityUltraShort),
    ];

    public IReadOnlyList<ClipperOption<int>> ClipperResolutions { get; } =
        Options(ClipperService.Height, static height => height == 0 ? Strings.Ui_Clipper_ResNative : height + "p", 0, 720, 1080, 1440);

    public IReadOnlyList<ClipperOption<int>> ClipperFrameRates { get; } =
        Options(ClipperService.FrameRate, static rate => rate + " FPS", 30, 60, 120);

    public IReadOnlyList<ClipperOption<string>> ClipperCodecs { get; } = [new("h264", static () => "H.264"), new("hevc", static () => "HEVC")];

    public ICommand OpenClipsFolderCommand { get; } = new RelayCommand(static () => Utilities.ShellExecute(ClipLibrary.Folder));

    public ICommand ResetClipperShortcutCommand { get; }

    public string ClipperDescription =>
        ClipperService.Shortcut is { IsSet: true } shortcut
            ? string.Format(Strings.Ui_Clipper_ShortcutDescription, shortcut.Describe())
            : Strings.Ui_Clipper_NoShortcutDescription;

    public bool CanResetClipperShortcut => !ClipperShortcut.SameAs(ClipperService.DefaultShortcut);

    public bool ClipperIsClipMode => ClipperService.ClipMode;

    public OverlayShortcut ClipperShortcut
    {
        get => ClipperService.Shortcut;
        set => Set(ClipperShortcut, value, static shortcut => Settings.ClipperShortcut = shortcut);
    }

    public bool ClipperEnabled
    {
        get => Settings.ClipperEnabled;
        set => Set(ClipperEnabled, value, static enabled => Settings.ClipperEnabled = enabled);
    }

    public string ClipperMode
    {
        get => ClipperService.ClipMode ? "clip" : "record";
        set => Set(ClipperMode, value, static mode => Settings.ClipperMode = mode);
    }

    public int ClipperBufferSeconds
    {
        get => ClipperService.BufferSeconds;
        set => Set(ClipperBufferSeconds, value, static seconds => Settings.ClipperBufferSeconds = seconds);
    }

    public int ClipperQuality
    {
        get => ClipperService.Quality;
        set => Set(ClipperQuality, value, static quality => Settings.ClipperQuality = quality);
    }

    public int ClipperResolutionHeight
    {
        get => ClipperService.Height;
        set => Set(ClipperResolutionHeight, value, static height => Settings.ClipperResolutionHeight = height);
    }

    public int ClipperFps
    {
        get => ClipperService.FrameRate;
        set => Set(ClipperFps, value, static rate => Settings.ClipperFps = rate);
    }

    public string ClipperCodec
    {
        get => ClipperService.Hevc ? "hevc" : "h264";
        set => Set(ClipperCodec, value, static codec => Settings.ClipperCodec = codec);
    }

    public bool ClipperRecordOnGameStart
    {
        get => Settings.ClipperRecordOnGameStart;
        set => Set(ClipperRecordOnGameStart, value, static enabled => Settings.ClipperRecordOnGameStart = enabled);
    }

    public bool ClipperRedBorder
    {
        get => Settings.ClipperRedBorder;
        set => Set(ClipperRedBorder, value, static enabled => Settings.ClipperRedBorder = enabled);
    }

    public bool ClipperShowIndicator
    {
        get => Settings.ClipperShowIndicator;
        set => Set(ClipperShowIndicator, value, static enabled => Settings.ClipperShowIndicator = enabled);
    }

    public bool ClipperGameAudio
    {
        get => Settings.ClipperGameAudio;
        set => Set(ClipperGameAudio, value, static enabled => Settings.ClipperGameAudio = enabled);
    }

    public bool ClipperMicrophone
    {
        get => Settings.ClipperMicrophone;
        set => Set(ClipperMicrophone, value, static enabled => Settings.ClipperMicrophone = enabled);
    }

    public bool VoidEditAskForRecordings
    {
        get => Settings.VoidEditAskForRecordings;
        set => Set(VoidEditAskForRecordings, value, static enabled => Settings.VoidEditAskForRecordings = enabled);
    }

    public void Refresh() => OnPropertyChanged(string.Empty);

    private static List<ClipperOption<int>> Options(int current, Func<int, string> label, params int[] presets) =>
        [.. presets.Append(current).Distinct().Order().Select(value => new ClipperOption<int>(value, () => label(value)))];

    private void Set<T>(T current, T value, Action<T> store)
    {
        if (value is null || EqualityComparer<T>.Default.Equals(current, value))
            return;
        store(value);
        App.Settings.SaveDeferred();
        ClipperService.ApplySettings();
        MenuContainer.SyncClipperHotkey();
        Refresh();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (ClipperOption<string> option in ClipperModes)
            option.Refresh();
        foreach (ClipperOption<int> option in ClipperBuffers.Concat(ClipperQualities).Concat(ClipperResolutions))
            option.Refresh();
        Refresh();
    }
}
