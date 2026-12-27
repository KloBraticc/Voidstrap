using Voidstrap.Integrations.Overlays;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Integrations.Clipper;

internal static class ClipperService
{
    private const int RetryDelayMs = 10000;

    private const int RefreshDelayMs = 1000;

    private sealed record ActiveRecording(string Path, string? Title, DateTime Started, ActivityData? Game);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static CancellationTokenSource? _session;

    private static CancellationTokenSource? _watch;

    private static IDisposable? _tracker;

    private static ActivityData? _game;

    private static ActiveRecording? _recording;

    private static ClipperConfig? _applied;

    private static ClipperPreferences? _activePreferences;

    private static ClipperConfig? _rejected;

    private static long _retryAt;

    private static bool _announced;

    private static bool _deferBufferRestart;

    private static volatile bool _wantsRecording;

    private static volatile bool _preparing;

    private static volatile ClipperError _lastError;

    public static event Action<SavedClipInfo>? ClipSaved;

    public static event Action? StateChanged;

    public static event Action<string>? Failed;

    public static bool Supported => !Utility.Platform.IsMacOS;

    public static bool Enabled => Supported && App.Settings.Prop.ClipperEnabled;

    public static bool SessionActive => _session != null;

    public static ClipperPreferences Preferences => ClipperPreferences.FromSettings(App.Settings.Prop);

    public static ClipperPreferences ActivePreferences => _activePreferences ?? Preferences;

    public static bool ClipMode => Preferences.Mode == "clip";

    public static int BufferSeconds => Preferences.BufferSeconds;

    public static int Quality => Preferences.Quality;

    public static int Height => Preferences.Height;

    public static int FrameRate => Preferences.Fps;

    public static bool Hevc => Preferences.Codec == "hevc";

    public static string Format => Preferences.Format;

    public static string ActiveFormat => _activePreferences?.Format ?? Format;

    public static ClipperAudioSource AudioSource => Preferences.AudioSource;

    public static int AudioSampleRate => Preferences.AudioSampleRate;

    public static int AudioChannels => Preferences.AudioChannels;

    public static int AudioBitrate => Preferences.AudioBitrate;

    public static string EncoderPreference => Preferences.EncoderPreference;

    public static OverlayShortcut DefaultShortcut => new() { Modifiers = OverlayShortcut.Alt, Key = 0x78 };

    public static OverlayShortcut SaveShortcut => Preferences.SaveShortcut;

    public static OverlayShortcut RecordShortcut => Preferences.RecordShortcut;

    public static bool Recording => _wantsRecording;

    public static bool Preparing => _preparing;

    public static bool HasPendingSettings =>
        _session != null && Enabled && _activePreferences != null && ClipperPreferences.NeedsNewCapture(_activePreferences, Preferences);

    public static string? LastError => _lastError == ClipperError.None ? null : Describe(_lastError);

    public static ClipperStatus Status => NativeClipper.Status;

    public static string? ActiveFile => _recording?.Path;

    private static bool NeedsPortal =>
        Utility.Platform.UsesLinuxHost
        && RobloxWindowTracker.Current is { Valid: true, Hwnd: 0 }
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    private static bool NeedsAttention
    {
        get
        {
            ClipperStatus status = Status;
            bool waiting = _retryAt == 0 && (ClipMode || _wantsRecording) && RobloxWindowTracker.Current.Valid;
            return status.Phase == ClipperPhase.Failed
                || status.Phase == ClipperPhase.Running && !_announced
                || status.Recording == 0 && _recording != null
                || _retryAt != 0 && Environment.TickCount64 >= _retryAt
                || waiting && _applied == null && _rejected != WantedConfig()
                || waiting && _applied is { Portal: 0 } && NeedsPortal;
        }
    }

    public static void BeginSession(bool tracksGames)
    {
        if (!Supported || _session != null)
            return;
        _session = new CancellationTokenSource();
        _ = Task.Run(ClipLibrary.DiscardRewind);
        if (tracksGames)
            ApplySettings();
        else
            EnterGame(null);
    }

    public static void EndSession()
    {
        const string LOG_IDENT = "ClipperService::EndSession";
        CancellationTokenSource? session = _session;
        if (session == null)
            return;
        session.Cancel();
        try
        {
            if (!Task.Run(CloseAsync).Wait(TimeSpan.FromSeconds(8)))
                App.Logger.WriteLine(LOG_IDENT, "The recorder is still finishing its last file");
        }
        catch (AggregateException ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        _session = null;
        session.Dispose();
    }

    public static void EnterGame(ActivityData? game) =>
        _ = RunAsync(
            token =>
            {
                _game = game;
                ForgetErrors();
                if (Enabled && App.Settings.Prop.ClipperRecordOnGameStart)
                    _wantsRecording = true;
                return ApplySettingsAsync(token);
            },
            true
        );

    public static Task LeaveGameAsync() =>
        RunAsync(
            async token =>
            {
                ClipperResult result = await StopRecordingAsync(token).ConfigureAwait(false);
                _game = null;
                return result;
            },
            true
        );

    public static void ApplySettings()
    {
        _deferBufferRestart = false;
        _ = RunAsync(token => ApplySettingsAsync(token), true);
    }

    public static void ApplySavedSettings()
    {
        if (_applied != null)
            _deferBufferRestart = true;
        _ = RunAsync(token => ApplySettingsAsync(token, allowBufferRestart: false), true);
    }

    public static Task<ClipperResult> ToggleRecordingAsync()
    {
        if (_wantsRecording && _session != null)
        {
            _wantsRecording = false;
            StateChanged?.Invoke();
            return RunAsync(StopRecordingAsync);
        }
        return RunAsync(StartRecordingAsync);
    }

    public static Task<ClipperResult> SaveClipAsync() => RunAsync(SaveClipAsync);

    public static Task TriggerAsync() =>
        RunAsync(
            static token =>
                _wantsRecording ? StopRecordingAsync(token)
                : ClipMode ? SaveClipAsync(token)
                : StartRecordingAsync(token),
            true
        );

    public static Task<ClipperResult> CaptureRewindAsync() =>
        RunAsync(static async token =>
        {
            string path = ClipLibrary.NewRewindPath();
            ClipperError error = await SaveBufferAsync(path, token).ConfigureAwait(false);
            return error == ClipperError.None
                ? new ClipperResult(ClipLibrary.Describe(path), null)
                : new ClipperResult(null, error.Describe(Strings.Ui_Clipper_RewindFailed));
        });

    public static Task<ClipperResult> SaveRewindAsync(string rewind, long startMs, long endMs) =>
        RunAsync(_ =>
        {
            string path = NewClipPath();
            ClipperError error = NativeClipper.Trim(rewind, path, startMs, endMs);
            return Task.FromResult(
                error == ClipperError.None ? Publish(path, error) : new ClipperResult(null, error.Describe(Strings.Ui_Clipper_TrimFailed))
            );
        });

    private static async Task<ClipperResult> RunAsync(Func<CancellationToken, Task<ClipperResult>> work, bool announceErrors = false)
    {
        const string LOG_IDENT = "ClipperService::RunAsync";
        if (_session is not { } session)
            return default;
        CancellationToken token = session.SafeToken();
        ClipperResult result = default;
        try
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                result = await Task.Run(() => work(token), token).ConfigureAwait(false);
            }
            finally
            {
                Gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return default;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            result = new ClipperResult(null, Strings.Ui_Clipper_SaveFailed);
        }
        StateChanged?.Invoke();
        if (announceErrors && result.Error != null)
            Failed?.Invoke(result.Error);
        return result;
    }

    private static async Task<ClipperResult> ApplySettingsAsync(CancellationToken token, bool allowBufferRestart = true)
    {
        if (Enabled)
        {
            Watch(true);
            ClipperConfig wanted = WantedConfig();
            bool changed = _applied != wanted || (_activePreferences != null && ClipperPreferences.NeedsNewCapture(_activePreferences, Preferences));
            if (!allowBufferRestart && _applied != null && (_applied != wanted || changed))
                return default;
            return _rejected == wanted ? default : Report(await ApplyAsync(true, token).ConfigureAwait(false));
        }
        ClipperResult result = FinishRecording();
        Reset();
        return result;
    }

    private static async Task<ClipperResult> StartRecordingAsync(CancellationToken token)
    {
        ForgetErrors();
        _wantsRecording = true;
        StateChanged?.Invoke();
        ClipperError error = await ApplyAsync(false, token).ConfigureAwait(false);
        if (error == ClipperError.None && (!_wantsRecording || _recording == null))
        {
            StateChanged?.Invoke();
            return default;
        }
        if (error == ClipperError.None)
            error = await WaitForCaptureAsync(token).ConfigureAwait(false);
        if (error == ClipperError.None)
            return default;
        _wantsRecording = false;
        FinishRecording();
        StopCapture();
        Report(error);
        return new ClipperResult(null, Describe(error));
    }

    private static async Task<ClipperResult> StopRecordingAsync(CancellationToken token)
    {
        _wantsRecording = false;
        ClipperResult result = FinishRecording();
        ClipperResult rest = Enabled ? Report(await ApplyAsync(true, token).ConfigureAwait(false)) : default;
        return result == default ? rest : result;
    }

    private static async Task<ClipperResult> SaveClipAsync(CancellationToken token)
    {
        string path = NewClipPath();
        ClipperError error = await SaveBufferAsync(path, token).ConfigureAwait(false);
        return error == ClipperError.None
            ? Publish(path, error)
            : new ClipperResult(null, error.Describe(Strings.Ui_Clipper_SaveFailed));
    }

    private static async Task<ClipperError> SaveBufferAsync(string path, CancellationToken token)
    {
        const string LOG_IDENT = "ClipperService::SaveBufferAsync";
        ForgetErrors();
        ClipperError error = await ApplyAsync(false, token).ConfigureAwait(false);
        Report(error);
        if (error == ClipperError.None)
            error = NativeClipper.Save(path, BufferSeconds);
        if (error != ClipperError.None)
            App.Logger.WriteLine(LOG_IDENT, $"The last seconds could not be saved, {error}: {NativeClipper.Detail}");
        return error;
    }

    private static async Task<ClipperError> ApplyAsync(bool waitForGame, CancellationToken token)
    {
        _retryAt = 0;
        if (!ClipMode && !_wantsRecording)
        {
            CloseCapture();
            return ClipperError.None;
        }
        ClipperConfig wanted = WantedConfig();
        ClipperStatus status = Status;
        bool activeChanged = _activePreferences != null && ClipperPreferences.NeedsNewCapture(_activePreferences, Preferences);
        bool writing = _recording != null;
        bool deferRestart = _deferBufferRestart && _applied != null && status.Phase != ClipperPhase.Failed;
        if (!writing && !deferRestart && (_applied != wanted || activeChanged || status.Phase == ClipperPhase.Failed))
        {
            bool restarting = _applied != null;
            FinishRecording();
            StopCapture();
            if (restarting && Utility.Platform.IsWindows)
                await Task.Delay(500, token).ConfigureAwait(false);
            if (waitForGame && !RobloxWindowTracker.Current.Valid)
                return ClipperError.None;
            ClipperError error = await StartCaptureAsync(wanted, token).ConfigureAwait(false);
            if (error != ClipperError.None)
                return error;
        }
        return _wantsRecording && _recording == null ? StartFile() : ClipperError.None;
    }

    private static async Task<ClipperError> StartCaptureAsync(ClipperConfig wanted, CancellationToken token)
    {
        const string LOG_IDENT = "ClipperService::StartCaptureAsync";
        if (Utility.Platform.IsWindows)
        {
            ClipperPreferences preferences = Preferences;
            NativeClipper.SetAudioEndpoints(preferences.OutputDevice, preferences.MicrophoneDevice);
        }
        ClipperConfig config = wanted with { Target = TargetOf(RobloxWindowTracker.Current), Portal = -1 };
        if (Utility.Platform.UsesLinuxHost)
        {
            _preparing = true;
            StateChanged?.Invoke();
            try
            {
                if (!await NativeClipper.PrepareAsync(token).ConfigureAwait(false))
                    return ClipperError.MissingMedia;
            }
            finally
            {
                _preparing = false;
            }
            if (wanted.Portal != 0)
            {
                if (await LinuxScreenCast.OpenAsync(token).ConfigureAwait(false) is not { } stream)
                    return ClipperError.NoCapture;
                config = config with
                {
                    Target = new ClipperTarget(0, 0, 0, stream.Width, stream.Height),
                    Portal = stream.Descriptor,
                    Node = stream.Node,
                };
            }
        }
        ClipperError error = NativeClipper.Start(config);
        if (error != ClipperError.None)
        {
            App.Logger.WriteLine(LOG_IDENT, $"The capture could not start, {error}: {NativeClipper.Detail}");
            return error;
        }
        _applied = wanted;
        _activePreferences = Preferences;
        KeepGameComplete(config.Target);
        App.Logger.WriteLine(
            LOG_IDENT,
            $"Capture started, height {config.Height}, {config.Fps} fps, quality {config.Quality}, buffer {config.Seconds} seconds"
        );
        return ClipperError.None;
    }

    private static async Task<ClipperError> WaitForCaptureAsync(CancellationToken token)
    {
        bool idle = Utility.Platform.UsesLinuxHost && !RobloxWindowTracker.Current.Valid;
        for (int step = 0; !idle && step < 200; step++)
        {
            if (!_wantsRecording)
                return ClipperError.None;
            ClipperStatus status = Status;
            if (status.Phase == ClipperPhase.Running)
                return ClipperError.None;
            if (status.Phase == ClipperPhase.Failed)
                return status.Error;
            await Task.Delay(50, token).ConfigureAwait(false);
        }
        return idle ? ClipperError.None : ClipperError.NoCapture;
    }

    private static ClipperError StartFile()
    {
        DateTime now = DateTime.Now;
        string? title = TitleOf(_game);
        string path = ClipLibrary.NewPath(title, true, now);
        ClipperError error = NativeClipper.StartRecording(path);
        if (error == ClipperError.None)
            _recording = new ActiveRecording(path, title, now, _game);
        return error;
    }

    private static ClipperResult FinishRecording()
    {
        const string LOG_IDENT = "ClipperService::FinishRecording";
        if (_recording is not { } recording)
            return default;
        ClipperError error = NativeClipper.StopRecording();
        _recording = null;
        if (error is ClipperError.DiskFull or ClipperError.Write)
            _wantsRecording = false;
        if (error != ClipperError.None)
            App.Logger.WriteLine(LOG_IDENT, $"The recording did not end normally, {error}: {NativeClipper.Detail}");
        if (!File.Exists(recording.Path))
            return new ClipperResult(null, error.Describe(Strings.Ui_Clipper_SaveFailed));

        string path = recording.Path;
        string? title = TitleOf(recording.Game ?? _game);
        if (title != null && title != recording.Title)
        {
            try
            {
                string named = ClipLibrary.NewPath(title, true, recording.Started);
                File.Move(path, named);
                path = named;
            }
            catch (IOException ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "The recording keeps its first name: " + ex.Message);
            }
        }
        return Publish(path, error);
    }

    private static ClipperResult Publish(string path, ClipperError error)
    {
        const string LOG_IDENT = "ClipperService::Publish";
        SavedClipInfo clip = ClipLibrary.Describe(path);
        App.Logger.WriteLine(LOG_IDENT, $"Saved {clip.FileName}, {clip.FormattedDuration}, {clip.FormattedSize}");
        VoidEditClipHandoff.Add(clip.FullPath);
        ClipSaved?.Invoke(clip);
        return new ClipperResult(clip, error == ClipperError.None ? null : error.Describe(Strings.Ui_Clipper_SaveFailed));
    }

    private static ClipperResult Report(ClipperError error)
    {
        if (error == ClipperError.None)
            return default;
        bool known = error == _lastError;
        _lastError = error;
        if (error == ClipperError.NoCapture && !NeedsPortal)
        {
            _retryAt = Environment.TickCount64 + RetryDelayMs;
        }
        else
        {
            _wantsRecording = false;
            _rejected = WantedConfig();
            if (!ClipMode)
                CloseCapture();
        }
        return known ? default : new ClipperResult(null, Describe(error));
    }

    private static string Describe(ClipperError error) =>
        error.Describe(error == ClipperError.Write ? Strings.Ui_Clipper_SaveFailed : Strings.Ui_Clipper_ErrorCapture);

    private static void StopCapture()
    {
        if (_applied == null)
            return;
        NativeClipper.Stop();
        _applied = null;
        _activePreferences = null;
        _deferBufferRestart = false;
        _announced = false;
        KeepGameComplete(default);
    }

    private static void CloseCapture()
    {
        StopCapture();
        LinuxScreenCast.Close();
    }

    private static void ForgetErrors()
    {
        _lastError = ClipperError.None;
        _rejected = null;
        _retryAt = 0;
    }

    private static void Reset()
    {
        CloseCapture();
        Watch(false);
        ForgetErrors();
        _wantsRecording = false;
    }

    private static async Task CloseAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            FinishRecording();
            Reset();
            _game = null;
        }
        finally
        {
            Gate.Release();
        }
        ClipLibrary.DiscardRewind();
    }

    private static void Watch(bool active)
    {
        if (active == (_watch != null))
            return;
        if (active)
        {
            _watch = new CancellationTokenSource();
            _tracker = RobloxWindowTracker.Acquire();
            RobloxWindowTracker.Changed += OnWindowChanged;
            _ = WatchAsync(_watch.Token);
            return;
        }
        RobloxWindowTracker.Changed -= OnWindowChanged;
        _tracker?.Dispose();
        _tracker = null;
        _watch!.Cancel();
        _watch.Dispose();
        _watch = null;
    }

    private static async Task WatchAsync(CancellationToken token)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(RefreshDelayMs));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                if (NeedsAttention)
                    await RunAsync(CheckAsync, true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<ClipperResult> CheckAsync(CancellationToken token)
    {
        const string LOG_IDENT = "ClipperService::CheckAsync";
        ClipperStatus status = Status;
        if (status.Phase == ClipperPhase.Running && !_announced)
        {
            _announced = true;
            _lastError = ClipperError.None;
            App.Logger.WriteLine(LOG_IDENT, "Capturing with " + NativeClipper.About);
        }
        ClipperResult ended = status.Recording == 0 ? FinishRecording() : default;
        ClipperResult result = default;
        if (status.Phase != ClipperPhase.Failed)
        {
            result = Report(await ApplyAsync(true, token).ConfigureAwait(false));
        }
        else
        {
            App.Logger.WriteLine(LOG_IDENT, $"The capture stopped, {status.Error}: {NativeClipper.Detail}");
            StopCapture();
            if (status is { Error: ClipperError.NoCapture, Width: not 0 })
                _retryAt = Environment.TickCount64 + RefreshDelayMs;
            else
                result = Report(status.Error);
        }
        return ended.Error == null ? result : ended;
    }

    private static void OnWindowChanged(object? sender, RobloxWindowRect window)
    {
        ClipperTarget target = TargetOf(window);
        bool followsWindow = Utility.Platform.UsesLinuxHost && _applied is { Portal: 0 };
        if (followsWindow)
            KeepGameComplete(target);
        if (followsWindow || target != default)
            NativeClipper.Aim(target);
    }

    private static void KeepGameComplete(in ClipperTarget target)
    {
        if (Utility.Platform.UsesLinuxHost)
            LinuxWindowInterop.KeepWindowContents((nint)target.Window);
    }

    private static ClipperTarget TargetOf(in RobloxWindowRect window) =>
        window is { Valid: true, Hwnd: not 0 }
            ? new ClipperTarget(window.Hwnd, window.Left, window.Top, window.Left + window.Width, window.Top + window.Height)
            : default;

    private static ClipperConfig WantedConfig()
    {
        ClipperPreferences preferences = Preferences;
        return new ClipperConfig
        {
            Seconds = ClipMode ? (uint)BufferSeconds : 0,
            Height = (uint)Height,
            Fps = (uint)FrameRate,
            Quality = (uint)Quality,
            Hevc = Hevc ? 1u : 0u,
            Sound = preferences.AudioSource == ClipperAudioSource.Off ? 0u : 1u,
            Microphone = preferences.Microphone ? 1u : 0u,
            Portal = NeedsPortal ? 1 : 0,
            SampleRate = (uint)AudioSampleRate,
            Channels = (uint)AudioChannels,
            AudioBitrate = (uint)AudioBitrate,
            EncoderPreference = EncoderPreference switch { "hardware" => 1u, "software" => 2u, _ => 0u },
            AudioSource = AudioSource == ClipperAudioSource.Game ? 1u : 0u,
            OutputVolume = (uint)preferences.OutputVolume,
            MicrophoneVolume = (uint)preferences.MicrophoneVolume,
            OutputMuted = preferences.OutputMuted ? 1u : 0u,
            MicrophoneMuted = preferences.MicrophoneMuted ? 1u : 0u,
        };
    }

    private static string? TitleOf(ActivityData? game)
    {
        string? name = game?.UniverseDetails?.Data?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static string NewClipPath() => ClipLibrary.NewPath(TitleOf(_game), false, DateTime.Now);
}
