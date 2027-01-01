using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Voidstrap.Integrations;

public sealed partial class SpotifyEngine
{
    private const string LOG_IDENT = "SpotifyEngine";

#if !CROSSPLAT
    private const long WebCacheBudgetBytes = 96L * 1024 * 1024;

    private static readonly TimeSpan CacheTrimDelay = TimeSpan.FromMinutes(1);

    private DateTime? _trimAt;
#endif

    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan LongIdleLimit = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan LowMemoryDelay = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan ResumeWindow = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PausedDelay = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan RecentAudio = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan ControlLimit = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan PlayLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ListLimit = TimeSpan.FromSeconds(60);

    private const int RestartsPerMinute = 3;

    private static readonly TimeSpan CreateLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ReadyLimit = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan LibraryLimit = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan LibraryPageCheck = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LibrarySidebarDelay = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan LibraryRetryDelay = TimeSpan.FromMilliseconds(150);

    private const int MissingCovers = 100;

    private const string PlayerUrl = "https://open.spotify.com/";

    internal const string QueuePath = "/queue";

    private const string LinuxNoEmeGuard = "(function(){if(typeof navigator.requestMediaKeySystemAccess==='undefined'){try{Object.defineProperty(navigator,'webdriver',{get:function(){return true;},configurable:true});}catch(e){}}})();";

    internal const string Arguments =
        "--autoplay-policy=no-user-gesture-required --lang=en-US --accept-lang=en-US --process-per-site --disk-cache-size=52428800 --media-cache-size=10485760 "
        + "--disable-background-networking --disable-extensions --disable-sync --disable-translate --disable-features=msWebOOUI,msPdfOOUI,TranslateUI,AutofillServerCommunication,OptimizationHints,MediaRouter,CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows";

    private const int PlayAttempts = 50;

    private const int SettledAttempt = 10;

    private static readonly TimeSpan PlayAttemptDelay = TimeSpan.FromMilliseconds(300);

    private static readonly HttpClient HttpClient = VpnHttpClient.Create(TimeSpan.FromSeconds(15));

    private readonly RestartLimit _restarts = new(RestartsPerMinute);

    private int _playRequest;

    private (string Href, string? Uid, string? List)? _asked;

    private int _session;

    private CoreWebView2Controller? _controller;

    private Voidstrap.Utility.InterProcessLock? _hostLock;

    private long _runGeneration;

    private CoreWebView2Environment? _environment;

    private Task<bool>? _starting;

    private CancellationTokenSource? _startCancellation;

    private TaskCompletionSource? _ready;

    private HwndSource? _host;

    private DispatcherTimer? _idleTimer;

    private DateTime _silentSince;

    private int _views;

    private bool _everViewed;

    private bool _lowMemory;

    private DateTime _lastAudioAt;

    private DateTime? _reloadAt;

    private int _failedLoads;

    private bool _muted;

    private bool _pausing;

    private bool _resuming;

    private bool _signingOut;

    private bool _checkingHung;

    private static bool _resumeMarked;

    private volatile bool _stoppedByUser;

    private volatile bool _musicPlayerVisible;

    private volatile bool _lastStartFailed;

    public static SpotifyEngine Shared { get; } = new();

    public event EventHandler? AudioStarted;

    public event EventHandler? EngineStateChanged;

    public void AddView()
    {
        _views++;
        _everViewed = true;
        SetLowMemory(false);
    }

    public void RemoveView()
    {
        _views = Math.Max(0, _views - 1);
        if (_views > 0)
            return;
        _silentSince = DateTime.UtcNow;
    }

    public bool HasViews => _views > 0;

    public int SignOutCount { get; private set; }

    public async Task PauseIfPlayingAsync()
    {
        if (_pausing || !IsPlayingAudio)
            return;
        _pausing = true;
        try
        {
            await HoldAsync(true);
            for (int wait = 0; wait < 8 && IsPlayingAudio; wait++)
                await Task.Delay(500);
        }
        finally
        {
            _pausing = false;
        }
    }

    private void IdleTimer_Tick(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow >= _reloadAt)
        {
            _reloadAt = null;
            Reload();
        }
#if !CROSSPLAT
        if (DateTime.UtcNow >= _trimAt && _controller != null)
        {
            _trimAt = null;
            _ = TrimWebCacheAsync(_controller.CoreWebView2);
        }
#endif
        if (IsPlayingAudio)
        {
            _lastAudioAt = DateTime.UtcNow;
            KeepPlayerResponsive();
            KeepResumeMarker();
        }
        else if (DateTime.UtcNow - _lastAudioAt >= PausedDelay)
        {
            DropResumeMarker();
        }
        if (_views > 0 || IsPlayingAudio || _resuming)
        {
            _silentSince = DateTime.UtcNow;
            return;
        }
        TimeSpan silent = DateTime.UtcNow - _silentSince;
        if (silent >= (_everViewed && _lastAudioAt == default ? IdleLimit : LongIdleLimit))
            Shutdown();
        else if (silent >= LowMemoryDelay)
            SetLowMemory(true);
    }

    private void Core_AudioChanged(object? sender, object e)
    {
        _lastAudioAt = DateTime.UtcNow;
        if (!IsPlayingAudio)
            return;
        SetLowMemory(false);
        KeepPlayerResponsive();
        KeepResumeMarker();
        AudioStarted?.Invoke(this, EventArgs.Empty);
    }

    private static string ResumePath => Path.Combine(Paths.Cache, "SpotifyResume");

    private static (int ProcessId, long StartTicks)? ReadResumeOwner()
    {
        if (!File.Exists(ResumePath))
            return null;
        string[] lines = File.ReadAllLines(ResumePath);
        if (
            lines.Length < 2
            || !int.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out int processId)
            || !long.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out long startTicks)
        )
            return null;
        return (processId, startTicks);
    }

    private static void KeepResumeMarker()
    {
        try
        {
            if (_resumeMarked)
            {
                File.SetLastWriteTimeUtc(ResumePath, DateTime.UtcNow);
                return;
            }
            using Process current = Process.GetCurrentProcess();
            File.WriteAllLines(
                ResumePath,
                [
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                ]
            );
            _resumeMarked = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _resumeMarked = false;
        }
    }

    private static void DropResumeMarker()
    {
        if (!_resumeMarked)
            return;
        _resumeMarked = false;
        try
        {
            if (ReadResumeOwner()?.ProcessId == Environment.ProcessId)
                File.Delete(ResumePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static (int ProcessId, long StartTicks)? FindResumeOwner()
    {
        try
        {
            (int ProcessId, long StartTicks)? owner = ReadResumeOwner();
            if (owner == null || owner.Value.ProcessId == Environment.ProcessId)
                return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(ResumePath) > ResumeWindow)
            {
                File.Delete(ResumePath);
                return null;
            }
            return owner;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsAlive((int ProcessId, long StartTicks) owner)
    {
        try
        {
            using Process process = Process.GetProcessById(owner.ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == owner.StartTicks;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private async Task ResumeAfterRestartAsync((int ProcessId, long StartTicks) owner)
    {
        _resuming = true;
        try
        {
            for (int wait = 0; wait < 20 && IsAlive(owner); wait++)
                await Task.Delay(500);
            if (IsAlive(owner) || ReadResumeOwner() != owner)
                return;
            File.Delete(ResumePath);
            App.Logger.WriteLine(LOG_IDENT, "Resuming the music that was playing before Voidstrap restarted");
            await ResumePlaybackAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The music could not be resumed: " + ex.GetType().Name);
        }
        finally
        {
            _resuming = false;
        }
    }

    private async Task ResumePlaybackAsync()
    {
        int request = _playRequest;
        for (int attempt = 0; attempt < 10 && _controller != null; attempt++)
        {
            if (request != _playRequest)
                return;
            if (IsPlayingAudio)
            {
                App.Logger.WriteLine(LOG_IDENT, "The music is playing again");
                return;
            }
            SpotifyState? state = await GetStateAsync();
            if (request != _playRequest)
                return;
            if (state is { SignedIn: true, Playing: false } && state.Title.Length > 0)
            {
                await HoldAsync(false);
                await Task.Delay(3000);
            }
            else
            {
                await Task.Delay(1500);
            }
        }
        if (_controller != null && !IsPlayingAudio)
            App.Logger.WriteWarning(LOG_IDENT, "The music did not start again");
    }

    private void Core_ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        const string LOG_IDENT = "SpotifyEngine::Core_ProcessFailed";
        bool wasPlaying = DateTime.UtcNow - _lastAudioAt < RecentAudio;
        App.Logger.WriteWarning(LOG_IDENT, $"A player process failed: {e.ProcessFailedKind}, {e.Reason}, exit code {e.ExitCode}");
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                Restart(wasPlaying);
                return;
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                _ = RestartIfHungAsync(wasPlaying);
                return;
            case CoreWebView2ProcessFailedKind.RenderProcessExited when !_restarts.TryUse():
                App.Logger.WriteWarning(LOG_IDENT, "The player page keeps failing, it stays closed until it is opened again");
                Shutdown();
                return;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                Reload();
                break;
        }
        if (wasPlaying)
            _ = RecoverPlaybackAsync();
    }

    private void Restart(bool resume)
    {
        bool wanted = !_stoppedByUser && (resume || HasViews);
        Shutdown();
        if (wanted && _restarts.TryUse())
            _ = StartAgainAsync(resume);
    }

    private async Task RestartIfHungAsync(bool resume)
    {
        const string LOG_IDENT = "SpotifyEngine::RestartIfHungAsync";
        CoreWebView2Controller? controller = _controller;
        if (controller == null || _checkingHung)
            return;
        _checkingHung = true;
        try
        {
            if (!await WebViewStart.IsHungAsync(controller.CoreWebView2) || !ReferenceEquals(_controller, controller))
                return;
        }
        catch (Exception ex) when (IsClosed(ex))
        {
            return;
        }
        finally
        {
            _checkingHung = false;
        }
        App.Logger.WriteWarning(LOG_IDENT, "The player page stopped answering, the player is started again");
        Restart(resume);
    }

    private async Task StartAgainAsync(bool resume)
    {
        await Task.Delay(250);
        if (!_stoppedByUser && await EnsureStartedAsync() && resume)
            await RecoverPlaybackAsync();
    }

    private async Task RecoverPlaybackAsync()
    {
        if (_resuming)
            return;
        _resuming = true;
        try
        {
            await Task.Delay(2000);
            await ResumePlaybackAsync();
        }
        finally
        {
            _resuming = false;
        }
    }

#if !CROSSPLAT
    private void Environment_ProcessInfosChanged(object? sender, object e)
    {
        KeepPlayerResponsive();
    }
#endif

    private void KeepPlayerResponsive()
    {
#if !CROSSPLAT
        CoreWebView2Environment? environment = _environment;
        if (environment == null || !Voidstrap.Utility.Platform.IsWindows)
            return;
        try
        {
            (int Id, bool Renderer)[] processes = environment.GetProcessInfos().Select(static info => (info.ProcessId, info.Kind == CoreWebView2ProcessKind.Renderer)).ToArray();
            _ = Task.Run(() =>
            {
                foreach ((int id, bool renderer) in processes)
                    MemoryManager.RestoreNormalPriority(id, renderer);
            });
        }
        catch (Exception ex) when (IsClosed(ex)) { }
#endif
    }

    private static string LibraryCachePath => Path.Combine(Paths.Cache, "SpotifyLibrary.json");

    public static List<SpotifyItem> ReadCachedLibrary()
    {
        try
        {
            return File.Exists(LibraryCachePath) ? JsonSerializer.Deserialize<List<SpotifyItem>>(File.ReadAllText(LibraryCachePath)) ?? new List<SpotifyItem>() : new List<SpotifyItem>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Ignored the saved library: " + ex.GetType().Name);
            return new List<SpotifyItem>();
        }
    }

    public static void SaveCachedLibrary(List<SpotifyItem>? items)
    {
        try
        {
            if (items == null)
                File.Delete(LibraryCachePath);
            else
                File.WriteAllText(LibraryCachePath, JsonSerializer.Serialize(items));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The library could not be saved: " + ex.GetType().Name);
        }
    }

    public static string UserDataFolder => Path.Combine(Paths.UserData, "SpotifyWebView");

    public static bool IsSupported => Voidstrap.Utility.Platform.IsWindows || (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.UI.LinuxWebPanel.IsSupported);

    public bool IsRunning => _controller != null;

    public bool IsStarting => _starting != null;

    public bool IsHostForeground
    {
        get
        {
            if (!Voidstrap.Utility.Platform.IsWindows || _host is not { } host || host.Handle == IntPtr.Zero)
                return false;
            nint foreground = GetForegroundWindow();
            return foreground != IntPtr.Zero && (foreground == host.Handle || GetAncestor(foreground, 2) == host.Handle);
        }
    }

    public long RunGeneration => Interlocked.Read(ref _runGeneration);

    internal string CurrentSource
    {
        get
        {
            try
            {
                return _controller?.CoreWebView2.Source ?? string.Empty;
            }
            catch (Exception ex) when (IsClosed(ex))
            {
                return string.Empty;
            }
        }
    }

    public bool IsPlayingAudio
    {
        get
        {
            try
            {
                return _controller?.CoreWebView2.IsDocumentPlayingAudio == true;
            }
            catch (Exception ex) when (IsClosed(ex))
            {
                return false;
            }
        }
    }

    private static bool IsClosed(Exception ex) => ex is InvalidOperationException or System.Runtime.InteropServices.COMException;

    public SpotifyEngineState State => _controller != null ? SpotifyEngineState.Running : _starting != null ? SpotifyEngineState.Starting : SpotifyEngineState.Stopped;

    public bool LastStartFailed => _lastStartFailed;

    public bool CanStartAutomatically(SpotifyEngineStartTrigger trigger)
    {
        if (_stoppedByUser || !App.Settings.Prop.SpotifySignedIn || State != SpotifyEngineState.Stopped)
            return false;
        bool wanted = App.Settings.Prop.SpotifyEngineStartTrigger switch
        {
            SpotifyEngineStartTrigger.WhenVoidstrapStarts => trigger != SpotifyEngineStartTrigger.Manual,
            SpotifyEngineStartTrigger.WhenMusicPlayerOpens => trigger is SpotifyEngineStartTrigger.WhenMusicPlayerOpens or SpotifyEngineStartTrigger.WhenSpotifyTabOpens,
            SpotifyEngineStartTrigger.WhenSpotifyTabOpens => trigger == SpotifyEngineStartTrigger.WhenSpotifyTabOpens,
            _ => false,
        };
        return wanted && IsSupported;
    }

    public bool RequestAutomaticStart(SpotifyEngineStartTrigger trigger)
    {
        const string LOG_IDENT = "SpotifyEngine::RequestAutomaticStart";
        if (!CanStartAutomatically(trigger) || !TryClaimHost(TimeSpan.Zero))
            return false;
        App.Logger.WriteLine(LOG_IDENT, $"Starting the Spotify engine because of {trigger}");
        _ = Voidstrap.UI.PortableOverlay.RunAsync(Application.Current, EnsureStartedAsync);
        return true;
    }

    public void SetMusicPlayerVisible(bool visible)
    {
        _musicPlayerVisible = visible;
        if (visible)
            _ = RequestAutomaticStart(SpotifyEngineStartTrigger.WhenMusicPlayerOpens);
    }

    public void OnStartupTriggerChanged()
    {
        if (_stoppedByUser || !App.Settings.Prop.SpotifySignedIn || State != SpotifyEngineState.Stopped)
            return;
        switch (App.Settings.Prop.SpotifyEngineStartTrigger)
        {
            case SpotifyEngineStartTrigger.WhenVoidstrapStarts:
                _ = RequestAutomaticStart(SpotifyEngineStartTrigger.WhenVoidstrapStarts);
                break;
            case SpotifyEngineStartTrigger.WhenMusicPlayerOpens when _musicPlayerVisible:
                _ = RequestAutomaticStart(SpotifyEngineStartTrigger.WhenMusicPlayerOpens);
                break;
            case SpotifyEngineStartTrigger.WhenSpotifyTabOpens when HasViews:
                _ = RequestAutomaticStart(SpotifyEngineStartTrigger.WhenSpotifyTabOpens);
                break;
        }
    }

    public async Task<bool> StartExplicitAsync()
    {
        _stoppedByUser = false;
        _lastStartFailed = false;
        if (!IsSupported)
            return false;
        return await EnsureStartedAsync();
    }

    public void Stop()
    {
        _stoppedByUser = true;
        _lastStartFailed = false;
        DropResumeMarker();
        Shutdown();
    }

    private void NotifyEngineStateChanged()
    {
        EventHandler? handler = EngineStateChanged;
        if (handler == null)
            return;
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            _ = dispatcher.BeginInvoke(new Action(() => handler(this, EventArgs.Empty)));
        else
            handler(this, EventArgs.Empty);
    }

    public Task<bool> EnsureStartedAsync()
    {
        if (_stoppedByUser || !IsSupported)
            return Task.FromResult(false);
        if (_starting != null)
            return _starting;
        if (_controller != null)
            return Task.FromResult(true);
        if (!TryClaimHost(TimeSpan.Zero))
        {
            App.Logger.WriteLine(LOG_IDENT, "Another Voidstrap process already runs the Spotify engine");
            return Task.FromResult(false);
        }
        Task<bool> starting = StartAsync();
        if (!starting.IsCompleted)
            _starting = starting;
        NotifyEngineStateChanged();
        return starting;
    }

    private bool TryClaimHost(TimeSpan wait)
    {
        if (_hostLock is { IsAcquired: true })
            return true;
        Voidstrap.Utility.InterProcessLock claim = new("SpotifyEngineHost", wait);
        if (!claim.IsAcquired)
        {
            claim.Dispose();
            return false;
        }
        _hostLock = claim;
        return true;
    }

    private async Task<bool> StartAsync()
    {
        const string LOG_IDENT = "SpotifyEngine::StartAsync";
        long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        int session = _session;
        IntPtr gameWindow = Voidstrap.Integrations.Overlays.RobloxWindowTracker.Current.Hwnd;
        bool restoreGameFocus = gameWindow != IntPtr.Zero && Voidstrap.Integrations.Overlays.RobloxWindowTracker.IsRobloxForeground();
        _lastStartFailed = false;
        using CancellationTokenSource cancellation = new();
        _startCancellation = cancellation;
        try
        {
            if (Voidstrap.Utility.Platform.IsWindows)
            {
                _host = new HwndSource(new HwndSourceParameters("VoidstrapSpotifyHost")
                {
                    WindowStyle = unchecked((int)0x90000000),
                    ExtendedWindowStyle = 0x08000080,
                    PositionX = -32000,
                    PositionY = -32000,
                    Width = 1,
                    Height = 1
                });
            }
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, UserDataFolder, new CoreWebView2EnvironmentOptions(Arguments)).WaitAsync(CreateLimit, cancellation.Token);
            if (session != _session)
                return false;
            _environment = environment;
#if !CROSSPLAT
            environment.ProcessInfosChanged += Environment_ProcessInfosChanged;
#endif
            KeepPlayerResponsive();
            CoreWebView2Controller controller = await CreateControllerAsync(environment, _host?.Handle ?? IntPtr.Zero, cancellation.Token);
            if (session != _session)
            {
                controller.Close();
                return false;
            }
            Interlocked.Increment(ref _runGeneration);
            _controller = controller;
            controller.Bounds = new Rectangle(-6000, -6000, 1280, 900);
            controller.IsVisible = true;
            CoreWebView2 core = controller.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.IsMuted = _muted;
            _ready = new TaskCompletionSource();
            core.NavigationCompleted += Core_NavigationCompleted;
            core.WebMessageReceived += Core_WebMessageReceived;
            core.IsDocumentPlayingAudioChanged += Core_AudioChanged;
            core.ProcessFailed += Core_ProcessFailed;
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                await core.AddScriptToExecuteOnDocumentCreatedAsync(LinuxNoEmeGuard).WaitAsync(CreateLimit, cancellation.Token);
            if (Voidstrap.Utility.Platform.IsWindows)
            {
                _equalizer = EqualizerSettings.Load().ActiveBands;
                await core.AddScriptToExecuteOnDocumentCreatedAsync(EqualizerScript).WaitAsync(CreateLimit, cancellation.Token);
            }
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge).WaitAsync(CreateLimit, cancellation.Token);
            if (session != _session)
                return false;
            core.Navigate(PlayerUrl);
#if !CROSSPLAT
            _trimAt = DateTime.UtcNow + CacheTrimDelay;
#endif
            _silentSince = DateTime.UtcNow;
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _idleTimer.Tick += IdleTimer_Tick;
            _idleTimer.Start();
            NotifyEngineStateChanged();
            bool ready = await Task.WhenAny(_ready.Task, Task.Delay(ReadyLimit)) == _ready.Task;
            if (session != _session)
                return false;
            TimeSpan startupDuration = System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp);
            App.Logger.WriteLine(
                LOG_IDENT,
                ready
                    ? $"The Spotify player became ready in {startupDuration.TotalMilliseconds:0} ms"
                    : $"The Spotify player has not reported ready after {startupDuration.TotalMilliseconds:0} ms"
            );
            if (FindResumeOwner() is { } owner)
                _ = ResumeAfterRestartAsync(owner);
            return true;
        }
        catch (Exception ex)
        {
            bool cancelled = session != _session || ex is System.Runtime.InteropServices.COMException { HResult: unchecked((int)0x80004004) };
            if (session == _session)
                _lastStartFailed = !cancelled;
            App.Logger.WriteWarning(LOG_IDENT, cancelled ? "The hidden player start was cancelled" : $"The hidden player could not start: {ex.GetType().Name}, 0x{ex.HResult:X8}");
            if (session == _session)
                Shutdown();
            return false;
        }
        finally
        {
            if (ReferenceEquals(_startCancellation, cancellation))
                _startCancellation = null;
            if (session == _session)
            {
                _starting = null;
                NotifyEngineStateChanged();
            }
            if (restoreGameFocus && IsHostForeground && SetForegroundWindow(gameWindow))
                App.Logger.WriteLine(LOG_IDENT, "Returned focus to Roblox after player startup");
        }
    }

    private static async Task<CoreWebView2Controller> CreateControllerAsync(CoreWebView2Environment environment, IntPtr host, CancellationToken token)
    {
        Task<CoreWebView2Controller> creating = WebViewStart.WhenFreeAsync(() => environment.CreateCoreWebView2ControllerAsync(host));
        try
        {
            return await creating.WaitAsync(CreateLimit, token);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _ = CloseLateAsync(creating);
            throw;
        }
    }

    private static async Task CloseLateAsync(Task<CoreWebView2Controller> creating)
    {
        try
        {
            (await creating).Close();
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80004004)) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A player that started too late could not be closed: " + ex.GetType().Name);
        }
    }

#if !CROSSPLAT
    private static async Task TrimWebCacheAsync(CoreWebView2 core)
    {
        try
        {
            string profile = Path.Combine(UserDataFolder, "EBWebView", "Default");
            long bytes = await Task.Run(() =>
                DirectorySize(Path.Combine(profile, "Cache"))
                + DirectorySize(Path.Combine(profile, "Service Worker", "CacheStorage"))
            );
            if (bytes <= WebCacheBudgetBytes)
                return;
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.CacheStorage | CoreWebView2BrowsingDataKinds.DiskCache);
            App.Logger.WriteLine(LOG_IDENT, $"Cleared {bytes / 1048576} MB of cached player files, the sign in is kept");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The player cache could not be trimmed: " + ex.GetType().Name);
        }
    }

    private static long DirectorySize(string directory)
    {
        long total = 0;
        try
        {
            if (!Directory.Exists(directory))
                return 0;
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch { }
            }
        }
        catch { }
        return total;
    }
#endif

    private void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        const string LOG_IDENT = "SpotifyEngine::Core_NavigationCompleted";
        if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
            return;
        if (!e.IsSuccess || !CurrentSource.StartsWith(PlayerUrl, StringComparison.Ordinal))
            _ready?.TrySetResult();
        if (e.IsSuccess)
        {
            _failedLoads = 0;
            _reloadAt = null;
            _ = SendEqualizerAsync();
            return;
        }
        int wait = Math.Min(60, 5 << Math.Min(_failedLoads++, 4));
        _reloadAt = DateTime.UtcNow.AddSeconds(wait);
        App.Logger.WriteWarning(LOG_IDENT, $"The player page did not load: {e.WebErrorStatus}, trying again in {wait} seconds");
    }

    public void Reload()
    {
        const string LOG_IDENT = "SpotifyEngine::Reload";
        DropCalls();
        try
        {
            _controller?.CoreWebView2.Navigate(PlayerUrl);
        }
        catch (Exception ex) when (IsClosed(ex))
        {
            App.Logger.WriteWarning(LOG_IDENT, "The player page could not be loaded again: " + ex.GetType().Name);
            Shutdown();
        }
    }

    public async Task ReloadAsync()
    {
        _lastStartFailed = false;
        if (_controller == null)
        {
            await EnsureStartedAsync();
            return;
        }
        _ready = new TaskCompletionSource();
        Task loaded = _ready.Task;
        Reload();
        await Task.WhenAny(loaded, Task.Delay(ReadyLimit));
    }

    public async Task<bool> SignOutAsync()
    {
        if (_signingOut || !await EnsureStartedAsync() || _controller == null)
            return false;
        _signingOut = true;
        _playRequest++;
        DropCalls();
        try
        {
            CoreWebView2 core = _controller.CoreWebView2;
            _ready = new TaskCompletionSource();
            core.Navigate("about:blank");
            await Task.WhenAny(_ready.Task, Task.Delay(3000));
            await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite).WaitAsync(ListLimit);
            SignOutCount++;
            DropResumeMarker();
            SaveCachedLibrary(null);
            App.Settings.Prop.SpotifySignedIn = false;
            App.Settings.Save();
            App.Logger.WriteLine(LOG_IDENT, "Signed out of Spotify");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The sign out failed: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            if (!_stoppedByUser)
                await ReloadAsync();
            _signingOut = false;
        }
    }

    private void SetLowMemory(bool low)
    {
        if (_controller == null || low == _lowMemory)
            return;
        try
        {
            _controller.CoreWebView2.MemoryUsageTargetLevel = low ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
            _lowMemory = low;
        }
        catch (Exception ex) when (IsClosed(ex)) { }
    }

    public async Task<SpotifyState?> GetStateAsync()
    {
        if (_signingOut)
            return null;
        using JsonDocument? document = await RunAsync("state()");
        if (document == null || _signingOut)
            return null;
        JsonElement root = document.RootElement;
        bool exact = Flag(root, "exact");
        bool signedIn = root.TryGetProperty("signedIn", out JsonElement known) && known.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? known.GetBoolean()
            : App.Settings.Prop.SpotifySignedIn;
        return new SpotifyState(
            signedIn,
            Text(root, "title") ?? "",
            Text(root, "artist") ?? "",
            Text(root, "image"),
            Flag(root, "playing") || (!exact && IsPlayingAudio),
            Text(root, "position") ?? "",
            Text(root, "duration") ?? "",
            Number(root, "progress"),
            Number(root, "volume"),
            Flag(root, "shuffle"),
            Text(root, "repeat") ?? "false",
            Flag(root, "liked"),
            Text(root, "href") ?? "",
            exact
        );
    }

    internal async Task<bool> MissingEncryptedMediaAsync()
    {
        using JsonDocument? result = await RunAsync("missingEncryptedMedia()");
        return result?.RootElement.ValueKind == JsonValueKind.True;
    }

    internal async Task<string> DiagnosePageAsync()
    {
        if (_controller == null)
            return "controller null";
        try
        {
            string json = await ExecuteAsync(
                "(function(){var nav=!!document.querySelector('[data-testid=\"global-nav-bar\"]');var login=!!document.querySelector('[data-testid=\"login-button\"]');var txt=document.body?document.body.innerText:'';var drm=/protected content is not enabled/i.test(txt);return JSON.stringify({nav:nav,login:login,drm:drm});})()"
            );
            if (string.IsNullOrEmpty(json) || json == "null")
                return "script empty";
            string? inner = JsonSerializer.Deserialize<string>(json);
            if (string.IsNullOrEmpty(inner))
                return "script invalid";
            using JsonDocument doc = JsonDocument.Parse(inner);
            JsonElement root = doc.RootElement;
            bool nav = root.TryGetProperty("nav", out JsonElement navEl) && navEl.ValueKind == JsonValueKind.True;
            bool login = root.TryGetProperty("login", out JsonElement loginEl) && loginEl.ValueKind == JsonValueKind.True;
            bool drm = root.TryGetProperty("drm", out JsonElement drmEl) && drmEl.ValueKind == JsonValueKind.True;
            return $"nav {nav}, login {login}, drm {drm}";
        }
        catch (Exception ex) when (ex is JsonException or TimeoutException || IsClosed(ex))
        {
            return "diag " + ex.GetType().Name;
        }
    }

    public async Task<List<SpotifyItem>?> GetLibraryAsync()
    {
        const string LOG_IDENT = "SpotifyEngine::GetLibraryAsync";
        bool reloaded = false;
        if (_starting is { } starting)
            await starting;
        long startTimestamp = Stopwatch.GetTimestamp();
        for (TimeSpan waited = TimeSpan.Zero; waited < LibraryLimit && _controller != null; waited = Stopwatch.GetElapsedTime(startTimestamp))
        {
            if (await CallAsync("library", ListLimit, waited >= LibrarySidebarDelay) is { } library)
                return ReadItems(library);
            if (!reloaded && waited >= LibraryPageCheck && (await DiagnosePageAsync()).Contains("drm True", StringComparison.Ordinal))
            {
                reloaded = true;
                App.Logger.WriteLine(LOG_IDENT, "Reloading the Spotify player after a protected content screen");
                Reload();
            }
            await Task.Delay(LibraryRetryDelay);
        }
        return null;
    }

    public async Task<List<SpotifyItem>> SearchAsync(string query) => ReadItems(await CallAsync("search", ListLimit, query));

    public async Task<List<SpotifyItem>> GetQueueAsync() => ReadItems(await CallAsync("queue", ControlLimit));

    public async Task<(List<SpotifyItem> Items, int? Next)> OpenAsync(string href, int offset = 0)
    {
        if (await CallAsync("open", ListLimit, href, offset) is not { ValueKind: JsonValueKind.Object } page)
            return ([], null);
        List<SpotifyItem> items = ReadItems(page.TryGetProperty("items", out JsonElement list) ? list : null);
        int next = (int)Number(page, "next");
        return (items, next > offset ? next : null);
    }

    public async Task PlayAsync(SpotifyItem item, string? list = null)
    {
        const string LOG_IDENT = "SpotifyEngine::PlayAsync";
        (string, string?, string?) asked = (item.Href, item.Uid, list);
        if (!item.Href.StartsWith('/') || _asked == asked)
            return;
        _asked = asked;
        int request = ++_playRequest;
        try
        {
            string outcome = await (list == QueuePath ? AskAsync("jump", PlayLimit, item.Href, item.Uid) : AskAsync("start", PlayLimit, item.Href, item.Uid, list)) ?? "failed";
            if (request != _playRequest)
                return;
            App.Logger.WriteLine(LOG_IDENT, $"Asked the player for {item.Href}: {outcome}");
            if (outcome is not ("playing" or "paused" or "replaced"))
                await PlayFromPageAsync(item, request);
        }
        finally
        {
            if (request == _playRequest)
                _asked = null;
        }
    }

    private async Task PlayFromPageAsync(SpotifyItem item, int request)
    {
        const string LOG_IDENT = "SpotifyEngine::PlayFromPageAsync";
        string href = JsonSerializer.Serialize(item.Href);
        string name = JsonSerializer.Serialize(item.Name.Trim());
        (await RunAsync("go(" + href + ")"))?.Dispose();
        for (int attempt = 0; attempt < PlayAttempts; attempt++)
        {
            await Task.Delay(PlayAttemptDelay);
            if (request != _playRequest)
                return;
            string settled = attempt >= SettledAttempt ? "true" : "false";
            using JsonDocument? clicked = await RunAsync("playPage(" + href + "," + name + "," + settled + ")");
            if (clicked?.RootElement.ValueKind == JsonValueKind.True)
                return;
        }
        App.Logger.WriteWarning(LOG_IDENT, $"The page for {item.Href} did not offer a play button in time");
    }

    private async Task DoAsync(string name, string button, params object?[] arguments)
    {
        if (await AskAsync(name, ControlLimit, arguments) != "done")
            await ClickAsync(button);
    }

    private Task HoldAsync(bool quiet) => DoAsync("hold", "controlSpot(\"control-button-playpause\")", quiet);

    public Task PressAsync(string control) => DoAsync("command", $"controlSpot({JsonSerializer.Serialize(control)})", control);

    public Task ToggleShuffleAsync() => DoAsync("shuffle", "shuffleSpot()");

    public Task ToggleLikeAsync() => DoAsync("like", "likeSpot()");

    public static async Task<List<SpotifyItem>> FillImagesAsync(List<SpotifyItem> items)
    {
        using SemaphoreSlim gate = new(6);
        int missing = 0;
        SpotifyItem[] filled = await Task.WhenAll(items.Select(item => string.IsNullOrEmpty(item.Image) && ++missing <= MissingCovers ? FillImageAsync(item, gate) : Task.FromResult(item)));
        return filled.ToList();
    }

    private static async Task<SpotifyItem> FillImageAsync(SpotifyItem item, SemaphoreSlim gate)
    {
        if (item.Href.StartsWith("/collection", StringComparison.Ordinal))
            return item;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            string url = "https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(PlayerUrl.TrimEnd('/') + item.Href);
            using JsonDocument document = JsonDocument.Parse(await Http.GetStringBoundedAsync(HttpClient, url).ConfigureAwait(false));
            return item with { Image = Text(document.RootElement, "thumbnail_url") };
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return item;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task SeekAsync(double value)
    {
        (await RunAsync("seek(" + value.ToString(CultureInfo.InvariantCulture) + ")"))?.Dispose();
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        try
        {
            if (_controller != null)
                _controller.CoreWebView2.IsMuted = muted;
        }
        catch (Exception ex) when (IsClosed(ex)) { }
    }

    public async Task SetVolumeAsync(double value)
    {
        (await RunAsync("volume(" + value.ToString(CultureInfo.InvariantCulture) + ")"))?.Dispose();
    }

    private async Task ClickAsync(string target)
    {
        using JsonDocument? spot = await RunAsync(target);
        if (_controller is not { } controller || spot == null || spot.RootElement.ValueKind != JsonValueKind.Object)
        {
            App.Logger.WriteWarning(LOG_IDENT, "A player button was not found: " + target);
            return;
        }
        if (!spot.RootElement.TryGetProperty("x", out JsonElement xValue) || !spot.RootElement.TryGetProperty("y", out JsonElement yValue))
            return;
        double x = xValue.GetDouble();
        double y = yValue.GetDouble();
        foreach (string type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            string parameters = JsonSerializer.Serialize(new { type, x, y, button = type == "mouseMoved" ? "none" : "left", clickCount = type == "mouseMoved" ? 0 : 1 });
            try
            {
                await controller.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", parameters).WaitAsync(ControlLimit);
            }
            catch (Exception ex) when (ex is ArgumentException or TimeoutException || IsClosed(ex))
            {
                App.Logger.WriteWarning(LOG_IDENT, "A player click failed: " + ex.GetType().Name);
                return;
            }
        }
    }

    public void Shutdown()
    {
        bool wasActive = _controller != null || _starting != null;
        _session++;
        _playRequest++;
        _starting = null;
        CancellationTokenSource? cancellation = _startCancellation;
        _startCancellation = null;
        cancellation?.Cancel();
        _asked = null;
        _reloadAt = null;
        _failedLoads = 0;
        _lastAudioAt = default;
        _lowMemory = false;
        DropCalls();
        _ready?.TrySetResult();
        if (_idleTimer != null)
        {
            _idleTimer.Stop();
            _idleTimer.Tick -= IdleTimer_Tick;
            _idleTimer = null;
        }
        CoreWebView2Controller? controller = _controller;
        _controller = null;
        Interlocked.Increment(ref _runGeneration);
        if (controller != null)
        {
            LetGo(() =>
            {
                CoreWebView2 core = controller.CoreWebView2;
                core.NavigationCompleted -= Core_NavigationCompleted;
                core.WebMessageReceived -= Core_WebMessageReceived;
                core.IsDocumentPlayingAudioChanged -= Core_AudioChanged;
                core.ProcessFailed -= Core_ProcessFailed;
            });
            LetGo(controller.Close);
        }
#if !CROSSPLAT
        _trimAt = null;
        if (_environment is { } environment)
            LetGo(() => environment.ProcessInfosChanged -= Environment_ProcessInfosChanged);
#endif
        _environment = null;
        _host?.Dispose();
        _host = null;
        _hostLock?.Dispose();
        _hostLock = null;
        if (wasActive)
            NotifyEngineStateChanged();
    }

    private static void LetGo(Action release)
    {
        try
        {
            release();
        }
        catch (Exception ex) when (IsClosed(ex))
        {
            App.Logger.WriteLine(LOG_IDENT, "The hidden player was already closed: " + ex.GetType().Name);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint hwnd, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "SetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);
}
