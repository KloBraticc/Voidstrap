using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using DiscordRPC;
using Voidstrap.Integrations.AssetProxy;
using Voidstrap.UI.ViewModels.ContextMenu;

namespace Voidstrap;

public partial class App : Application
{
    public const string ProjectName = "Voidstrap";


    public const string SteamVrLaunchClientCode = "steamvr";

    internal const string ManagerPlayerPosterUri = "pack://application:,,,/Resources/ManagerPlayerPoster.jpg";

    internal const string ManagerStudioPosterUri = "pack://application:,,,/Resources/ManagerStudioPoster.jpg";

    internal const string ManagerSmoothiePosterUri = "pack://application:,,,/Resources/SmoothiePoster.jpg";

    public static readonly bool RiShadeAvailable = false;

    public static readonly bool LinuxReShadeAvailable = false;

    public const int MacVirtualDisplayDefaultRefreshRate = 240;

    internal const int PresenceIdleMs = 20 * 60 * 1000;

    public const int MacVirtualDisplayMinRefreshRate = 30;

    public const int MacVirtualDisplayMaxRefreshRate = 480;

    public const string ProjectOwner = "Voidstrap";

    public const string ProjectRepository = "/KloBraticc/Voidstrap/";

    public const string ProjectDownloadLink = "https://github.com/KloBraticc/Voidstrap/releases";
    public const string ProjectFallbackRepository = "https://github.com/KloBraticc/Voidstrap";
    public const string ProjectFallbackDownloadLink = ProjectFallbackRepository + "/releases";

    internal static string UpdateRepository { get; } = ResolveUpdateRepository();

    private static string ReleaseFeed(string path) => "https://api.github.com/repos/" + UpdateRepository + "/" + path;

    private static string ResolveUpdateRepository()
    {
        string? repository = Environment.GetEnvironmentVariable("VOIDSTRAP_UPDATE_REPOSITORY");
        if (
            string.IsNullOrWhiteSpace(repository)
            || !System.Text.RegularExpressions.Regex.IsMatch(repository, "^KloBraticc/[A-Za-z0-9._-]+$")
        )
            repository = DefaultUpdateRepository;
        return repository;
    }

    public static readonly string ProjectReleaseApi = ReleaseFeed("releases/latest");
    public static readonly string ProjectFallbackReleaseApi = ReleaseFeed("releases/latest");

    public static readonly string ProjectReleaseListApi = ReleaseFeed("releases?per_page=20");

    public static readonly string ProjectFallbackReleaseListApi = ReleaseFeed("releases?per_page=20");

    public const string ProjectHelpLink = "https://github.com/KloBraticc/Voidstrap";

    public const string ProjectWebsite = "https://voidstrapp.pages.dev";

    public static string GameInviteLink(object placeId) => $"{ProjectWebsite}/join?placeId={placeId}";

    public const string ProjectDonateLink = "https://github.com/sponsors/KloBraticc";

    public const string ProjectLogoUrl = "https://raw.githubusercontent.com/KloBraticc/Voidstrap/main/src/Voidstrap.App/Voidstrap.png";

    public const string RpcLoadingImageUrl = "https://raw.githubusercontent.com/KloBraticc/Voidstrap/main/assets/Images/rpc-loading.gif";
    public const string RpcVoidstrapImageUrl =
        "https://raw.githubusercontent.com/KloBraticc/Voidstrap/main/src/Voidstrap.App/Voidstrap.png";

    public const string ProjectSupportLink = "https://github.com/KloBraticc/Voidstrap/issues/new";
    public const string ProjectFallbackSupportLink = ProjectFallbackRepository + "/issues/new";
    public const string ProjectIssuesLink = "https://github.com/KloBraticc/Voidstrap/issues";
    public const string ProjectFallbackIssuesLink = ProjectFallbackRepository + "/issues";

    public const string RobloxPlayerAppName = "RobloxPlayerBeta";
#if SELF_CONTAINED
    public const string WindowsReleaseAssetName = "Voidstrap-SelfContained.exe";
    private const string DefaultUpdateRepository = "KloBraticc/Voidstrap-Winget";
#else
    public const string WindowsReleaseAssetName = "Voidstrap.exe";
    private const string DefaultUpdateRepository = "KloBraticc/Voidstrap";
#endif

    internal const string ClassicVisualCppDownloadUrl =
        "https://download.microsoft.com/download/8/b/4/8b42259f-5d70-43f4-ac2e-4b208fd8d66a/vcredist_x86.EXE";

    internal const string FfmpegDownloadUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";

    internal const string FfmpegMacDownloadUrl = "https://ffmpeg.martin-riedl.de/redirect/latest/macos/";

    internal const long FfmpegMaxDownloadBytes = 419430400L;

    public const string DiscordApplicationId = "1375529225230094507";

    public const string RobloxStudioAppName = "RobloxStudioBeta";

    internal const string SpotifyAppName = "Spotify";

    public const string RobloxCrashHandlerAppName = "RobloxCrashHandler";

    public const string RobloxPlayerExeName = "RobloxPlayerBeta.exe";

    internal const string RobloxRenamedExecutable = "eurotrucks2.exe";

    internal const int MaxPackageDownloadAttempts = 5;

    internal static readonly string[] SkyboxFileNames =
    [
        "sky512_bk.tex",
        "sky512_dn.tex",
        "sky512_ft.tex",
        "sky512_lf.tex",
        "sky512_rt.tex",
        "sky512_up.tex",
    ];

    public const string UninstallKey = "Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Voidstrap";

    public const string ApisKey = "Software\\Voidstrap";

    public static readonly string RobloxCookiesFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Roblox\\LocalStorage\\RobloxCookies.dat"
    );

    public static readonly BuildMetadataAttribute BuildMetadata = ResolveBuildMetadata();

    public static string Version { get; set; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";

    private static readonly bool IsDebugBuild =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration == "Debug";

    public const int TaskbarProgressMaximum = 100;

    public static readonly Logger Logger = new();

    public static readonly Dictionary<string, BaseTask> PendingSettingTasks = [];

    public static readonly JsonManager<AppSettings> Settings = new();

    public static readonly JsonManager<DownloadStats> DownloadStats = new();

    public static readonly JsonManager<State> State = new();

    public static readonly JsonManager<RobloxState> RobloxState = new();

    public static readonly FastFlagManager FastFlags = new();

    public static readonly GBSEditor GlobalSettings = new();

    private static readonly HttpClient _httpClient = CreateHttpClient();

    private static int _showingExceptionDialog;

    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly TaskCompletionSource<bool> _macOSStartupReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _linuxDeferredStarted;
    private int _linuxDeferredFallbackQueued;

    public static DiscordRpcClient? DiscordClient { get; set; }

    public static LaunchSettings LaunchSettings { get; private set; } = null!;

    public static Bootstrapper? Bootstrapper { get; set; } = null;

    public static bool IsActionBuild => !string.IsNullOrEmpty(BuildMetadata.CommitRef);

    public static bool IsProductionBuild
    {
        get
        {
            if (IsActionBuild)
            {
                return BuildMetadata.CommitRef.StartsWith("tag", StringComparison.Ordinal);
            }
            return false;
        }
    }

    public static bool IsStudioVisible => !string.IsNullOrEmpty(State.Prop.Studio.VersionGuid);

    public static HttpClient HttpClient => _httpClient;

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = VpnHttpClient.Create(TimeSpan.FromSeconds(30), log: true);
        client.MaxResponseContentBufferSize = 16 * 1024 * 1024;
        return client;
    }

    public static byte[] ComputeSha256(byte[] data)
    {
        return SHA256.HashData(data);
    }

    public static byte[] ComputeSha256(Stream stream)
    {
        using SHA256 sHA = SHA256.Create();
        return sHA.ComputeHash(stream);
    }

    public static void Terminate(ErrorCode exitCode = ErrorCode.ERROR_SUCCESS)
    {
        Logger.WriteLine("App::Terminate", $"Terminating with exit code {(int)exitCode} ({exitCode})");
        ShutdownApplication((int)exitCode);
    }

    private static int _softTerminating;

    public static void SoftTerminate(ErrorCode exitCode = ErrorCode.ERROR_SUCCESS)
    {
        if (LaunchSettings?.WindowAuditFlag.Active == true)
        {
            Logger.WriteLine("App::SoftTerminate", "Soft termination blocked, window audit is running.");
            return;
        }
        if (Interlocked.Exchange(ref _softTerminating, 1) != 0)
            return;
        int exitCodeNum = (int)exitCode;
        Logger.WriteLine("App::SoftTerminate", $"Terminating with exit code {exitCodeNum} ({exitCode})");
        CloseRuntimeOnExit();
        ShutdownApplication(exitCodeNum);
    }

    private static bool _closeRuntimeForRestart;

    private static void CloseRuntimeOnExit()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            return;
        }
        if (
            !_closeRuntimeForRestart
            && !Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartedInThisProcess
            && !Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartedInThisProcess
        )
        {
            return;
        }

        try
        {
            Voidstrap.Utility.MocktailPerformanceEngine.EndPowerBoostSession();
            Voidstrap.Platform.Linux.LinuxX11CompositorController.EndSession(
                message => Logger.WriteLine("LinuxX11Compositor", message)
            );
            bool closed = false;
            if (Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow())
            {
                closed = Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.TryCloseMocktail();
            }
            if (Voidstrap.Platform.Linux.LinuxSoberProcessProbe.IsRunningNow())
            {
                closed |= Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.TryCloseSober();
            }
            if (closed)
            {
                Logger.WriteLine("App::CloseRuntimeOnExit", "Closed the Roblox runtime alongside Voidstrap");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::CloseRuntimeOnExit", "The Roblox runtime could not be closed: " + ex.Message);
        }
    }

    public static bool RestartApplication(IReadOnlyList<string> arguments, bool closeRuntime = true)
    {
        if (!StartApplication(arguments))
            return false;
        ExitForRestart(closeRuntime);
        return true;
    }

    public static bool StartApplication(IReadOnlyList<string> arguments)
    {
        try
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed)
            {
                List<string> flatpakArguments = ["run", Voidstrap.Platform.Linux.LinuxFlatpakHost.CurrentApplicationId];
                flatpakArguments.AddRange(arguments);
                using Process? flatpakProcess = Voidstrap.Platform.Linux.LinuxFlatpakHost.Start(flatpakArguments);
                return flatpakProcess != null;
            }

            string? executable = Voidstrap.Utility.Platform.UsesLinuxHost
                ? Voidstrap.Platform.Linux.LinuxAppImageHost.ResolveApplicationPath(Environment.ProcessPath ?? string.Empty)
                : Paths.Process;
            if (string.IsNullOrWhiteSpace(executable))
            {
                return false;
            }
            bool isWindows = Voidstrap.Utility.Platform.IsWindows;
            string? setsid = Voidstrap.Utility.Platform.UsesLinuxHost
                ? new Voidstrap.Core.SystemProcessService().FindExecutable("setsid")
                : null;
            ProcessStartInfo startInfo = new()
            {
                FileName = !string.IsNullOrWhiteSpace(setsid) ? setsid : executable,
                UseShellExecute = isWindows,
                CreateNoWindow = !isWindows,
            };
            if (!string.IsNullOrWhiteSpace(setsid))
            {
                startInfo.ArgumentList.Add(executable);
            }
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }
            using Process? process = Process.Start(startInfo);
            return process != null;
        }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::StartApplication", "Voidstrap could not start: " + ex.Message);
            return false;
        }
    }

    private static void ExitForRestart(bool closeRuntime)
    {
        if (closeRuntime)
        {
            _closeRuntimeForRestart = true;
            SoftTerminate();
            return;
        }
        Logger.WriteLine("App::ExitForRestart", "Closing the current instance for the restart");
        ShutdownApplication((int)ErrorCode.ERROR_SUCCESS);
    }

    private static void OnLinuxExitMarkRenderer(object sender, ExitEventArgs e)
    {
        StopLinuxRendererTimer();
        Voidstrap.Utility.LinuxStartup.MarkRendererHealthy(requireRenderer: false);
    }

    private static int _linuxRendererConfirmed;

    private static DispatcherTimer? _linuxRendererTimer;

    private static int _linuxRendererChecks;

    private static int _linuxRendererActiveTicks;

    private const int LinuxRendererSettleTicks = 8;

    private const int LinuxRendererBlankTicks = 12;

    private static bool _linuxRendererBlank;

    private static void OnLinuxRendererTimerTick(object? sender, EventArgs e)
    {
        const string LOG_IDENT = "App::OnLinuxRendererTimerTick";
        _linuxRendererActiveTicks = Voidstrap.Utility.LinuxStartup.IsRendererActive() ? _linuxRendererActiveTicks + 1 : 0;
        if (
            _linuxRendererActiveTicks >= LinuxRendererSettleTicks
            && Voidstrap.Utility.LinuxStartup.MarkRendererHealthy(requireRenderer: true)
        )
        {
            Volatile.Write(ref _linuxRendererConfirmed, 1);
            StopLinuxRendererTimer();
        }
        else if (++_linuxRendererChecks >= 120)
        {
            StopLinuxRendererTimer();
        }
        else if (
            !_linuxRendererBlank
            && Voidstrap.Utility.LinuxStartup.StaysBlank()
            && (_linuxRendererChecks >= LinuxRendererBlankTicks || Voidstrap.Utility.LinuxStartup.KeepsLosingDevices())
        )
        {
            _linuxRendererBlank = true;
            Logger.WriteWarning(LOG_IDENT, "No window could show a picture with the " + Voidstrap.Utility.LinuxStartup.ActiveStage + " renderer");
            Logger.Flush();
            _ = Voidstrap.Utility.LinuxStartup.TryReplaceRenderer();
        }
    }

    private static void StopLinuxRendererTimer()
    {
        DispatcherTimer? timer = _linuxRendererTimer;
        _linuxRendererTimer = null;
        if (timer != null)
        {
            timer.Stop();
            timer.Tick -= OnLinuxRendererTimerTick;
        }
    }

    private static void OnLinuxWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window || Volatile.Read(ref _linuxRendererConfirmed) != 0)
        {
            return;
        }
        window.ContentRendered -= OnLinuxWindowContentRendered;
        window.ContentRendered += OnLinuxWindowContentRendered;
    }

    private static void OnLinuxWindowContentRendered(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.ContentRendered -= OnLinuxWindowContentRendered;
        }
        if (
            Current is App application
            && Volatile.Read(ref application._linuxDeferredStarted) == 0
            && Interlocked.Exchange(ref application._linuxDeferredFallbackQueued, 1) == 0
        )
            _ = application.StartLinuxDeferredFallbackAsync(application._lifetimeCancellation.SafeToken());
        if (Volatile.Read(ref _linuxRendererConfirmed) != 0 || _linuxRendererTimer != null)
        {
            return;
        }
        _linuxRendererTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _linuxRendererTimer.Tick += OnLinuxRendererTimerTick;
        _linuxRendererTimer.Start();
        OnLinuxRendererTimerTick(null, EventArgs.Empty);
    }

    private static void ShutdownApplication(int exitCodeNum)
    {
        Application? application = Current;
        Voidstrap.UI.LinuxWindowUpdatePump.StopAllForShutdown();
        Voidstrap.UI.LinuxSharedGpuDevice.StopForShutdown();
        Voidstrap.Utility.RequestErrorLog.Uninstall();
        Voidstrap.Utility.HiddenErrorLog.Uninstall();
        Voidstrap.Utility.LogDiagnostics.MarkSessionEnded();
        if (application == null)
        {
            Logger.Flush();
            Environment.Exit(exitCodeNum);
            return;
        }
        void shutdown()
        {
            Voidstrap.UI.LinuxWindowUpdatePump.StopAllForShutdown();
            Voidstrap.UI.LinuxSharedGpuDevice.StopForShutdown();
            if (!application.Dispatcher.HasShutdownStarted)
            {
                Logger.Flush();
                application.Shutdown(exitCodeNum);
            }
        }
        try
        {
            if (application.Dispatcher.CheckAccess())
            {
                shutdown();
            }
            else
            {
                application.Dispatcher.Invoke(shutdown);
            }
        }
        catch
        {
            Logger.Flush();
            Environment.Exit(exitCodeNum);
        }
    }

    private void GlobalExceptionHandler(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Exception ex = UnwrapException(e.Exception);
        if (Dispatcher.HasShutdownStarted && ex is System.ComponentModel.Win32Exception { NativeErrorCode: 1400 })
        {
            return;
        }
        if (Voidstrap.Utility.RenderAcceleration.TryRecoverFromRenderFailure(ex))
        {
            Logger.WriteException("App::GlobalExceptionHandler", ex);
            return;
        }
        if (TryReplaceLinuxRenderer(ex))
            return;
        if (Voidstrap.Integrations.Plugins.ModCrashGuard.TryContain(ex))
            return;
                if (IsFatalException(ex))
        {
            FinalizeExceptionHandling(e.Exception);
        }
        else
        {
            Logger.WriteException("App::GlobalExceptionHandler", ex);
            Logger.Flush();
        }
    }

    private static bool TryReplaceLinuxRenderer(Exception ex)
    {
        const string LOG_IDENT = "App::TryReplaceLinuxRenderer";
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || !Voidstrap.Utility.LinuxStartup.IsRendererFailure(ex))
            return false;
        Logger.WriteWarning(LOG_IDENT, "The " + Voidstrap.Utility.LinuxStartup.ActiveStage + " renderer failed: " + ex.Message.ReplaceLineEndings(" "));
        Logger.Flush();
        return Voidstrap.Utility.LinuxStartup.TryReplaceRenderer();
    }

    private static Exception UnwrapException(Exception ex)
    {
        while (true)
        {
            if (ex is AggregateException aggregate && aggregate.InnerException != null)
            {
                ex = aggregate.InnerException;
                continue;
            }
            if (ex is System.Reflection.TargetInvocationException invocation && invocation.InnerException != null)
            {
                ex = invocation.InnerException;
                continue;
            }
            return ex;
        }
    }

    private static bool HasFreeMemory()
    {
        try
        {
            using System.Runtime.MemoryFailPoint reserve = new(64);
            return true;
        }
        catch (InsufficientMemoryException)
        {
            return false;
        }
    }

    private static bool IsFatalException(Exception ex)
    {
        return (ex is OutOfMemoryException && !HasFreeMemory())
            || ex is AccessViolationException
            || ex is System.Runtime.InteropServices.SEHException
            || ex is BadImageFormatException
            || ex is System.Threading.ThreadAbortException;
    }

    private static bool IsExpectedLinuxCancellation(Exception ex)
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            return false;
        }
        if (ex is AggregateException aggregate)
        {
            AggregateException flattened = aggregate.Flatten();
            return flattened.InnerExceptions.Count > 0 && flattened.InnerExceptions.All(IsExpectedLinuxCancellation);
        }
        if (ex is OperationCanceledException)
        {
            return true;
        }
        if (ex.GetType().FullName == "Tmds.DBus.ConnectException")
        {
            return true;
        }
        if (ex is IOException { InnerException: not null } io)
        {
            return IsExpectedLinuxCancellation(io.InnerException!);
        }
        if (ex is System.Net.Sockets.SocketException socket)
        {
            return socket.SocketErrorCode is System.Net.Sockets.SocketError.OperationAborted or System.Net.Sockets.SocketError.Interrupted
                || socket.NativeErrorCode == 125;
        }
        return false;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        if (IsExpectedLinuxCancellation(e.Exception))
        {
            e.SetObserved();
            return;
        }
        try
        {
            AggregateException flat = e.Exception.Flatten();
            foreach (Exception inner in flat.InnerExceptions)
            {
                Exception? cur = inner;
                while (cur != null)
                {
                    if (cur is ArgumentException arg && arg.Message.Contains("Hwnd of zero", StringComparison.OrdinalIgnoreCase))
                    {
                        e.SetObserved();
                        return;
                    }
                    if (cur.Message.Contains("Hwnd of zero", StringComparison.OrdinalIgnoreCase))
                    {
                        e.SetObserved();
                        return;
                    }
                    if (
                        cur.StackTrace != null
                        && cur.StackTrace.Contains("WpfTap", StringComparison.OrdinalIgnoreCase)
                        && cur.StackTrace.Contains("HitTestHelper", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        e.SetObserved();
                        return;
                    }
                    cur = cur.InnerException;
                }
            }
        }
        catch { }
        try
        {
            Logger.WriteException("App::UnobservedTaskException", e.Exception);
            Logger.Flush();
        }
        catch { }
        e.SetObserved();
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            if (e.ExceptionObject is Exception ex)
            {
                Logger.WriteException("App::DomainUnhandledException", ex);
                Voidstrap.Utility.RenderAcceleration.TryRecoverFromRenderFailure(ex);
                if (e.IsTerminating)
                {
                    Voidstrap.Utility.AppNotifications.RecordCrash("App::DomainUnhandledException", ex);
                }
            }
            else
            {
                Logger.WriteWarning(
                    "App::DomainUnhandledException",
                    "The runtime reported a non exception failure, terminating: " + (e.IsTerminating ? "yes" : "no")
                );
            }
        }
        catch { }
        try
        {
            Logger.Flush();
        }
        catch { }
    }

    public static void FinalizeExceptionHandling(AggregateException ex)
    {
        foreach (Exception innerException in ex.InnerExceptions)
        {
            Logger.WriteException("App::FinalizeExceptionHandling", innerException);
        }
        FinalizeExceptionHandling(ex.GetBaseException(), log: false);
    }

    public static void FinalizeExceptionHandling(Exception ex, bool log = true)
    {
        if (log)
        {
            Logger.WriteException("App::FinalizeExceptionHandling", ex);
        }
        if (TryReplaceLinuxRenderer(ex))
            return;
        Voidstrap.Utility.AppNotifications.RecordCrash("App::FinalizeExceptionHandling", ex);
        Voidstrap.Utility.LinuxSessionGuard.ReportFailure();
        Logger.Flush();
        if (Interlocked.Exchange(ref _showingExceptionDialog, 1) != 0)
        {
            return;
        }
        Application? application = Current;
        void showFailure()
        {
            SendLog();
            if (Bootstrapper?.Dialog != null)
            {
                if (Bootstrapper.Dialog.TaskbarProgressValue == 0.0)
                {
                    Bootstrapper.Dialog.TaskbarProgressValue = 1.0;
                }
                Bootstrapper.Dialog.TaskbarProgressState = TaskbarItemProgressState.Error;
            }
            Frontend.ShowExceptionDialog(ex);
        }
        try
        {
            if (application != null && !application.Dispatcher.CheckAccess())
            {
                application.Dispatcher.Invoke(showFailure);
            }
            else
            {
                showFailure();
            }
        }
        catch (Exception dialogException)
        {
            try
            {
                Logger.WriteException("App::FinalizeExceptionHandling::Dialog", dialogException);
            }
            catch { }
        }
        ShutdownApplication((int)ErrorCode.ERROR_INSTALL_FAILURE);
    }

    public static bool AllowPreReleaseUpdates => Settings?.Prop?.AllowPreReleaseUpdates == true;

    public static TimeSpan ReleaseCacheAge(bool forceRefresh) => forceRefresh ? TimeSpan.Zero : TimeSpan.FromMinutes(15L);

    public static async Task<GithubRelease?> GetLatestRelease(bool forceRefresh = false)
    {
        try
        {
            if (AllowPreReleaseUpdates)
            {
                GithubRelease? newest = await GetNewestReleaseFromListAsync(forceRefresh);
                if (newest != null)
                {
                    return newest;
                }
                Logger.WriteLine("App::GetLatestRelease", "Prerelease lookup found nothing, falling back to the stable release");
            }
            GithubRelease? githubRelease = await GitHubCache.GetJsonWithFallbackAsync<GithubRelease>(
                ProjectReleaseApi,
                ProjectFallbackReleaseApi,
                ReleaseCacheAge(forceRefresh)
            );
            if (githubRelease == null || githubRelease.Assets == null)
            {
                Logger.WriteWarning("App::GetLatestRelease", "Encountered invalid data");
                return null;
            }
            return githubRelease;
        }
        catch (Exception ex)
        {
            Logger.WriteException("App::GetLatestRelease", ex);
        }
        return null;
    }

    public static async Task<GithubRelease?> GetNewestReleaseFromListAsync(bool forceRefresh = false)
    {
        try
        {
            List<GithubRelease>? releases = await GitHubCache.GetJsonWithFallbackAsync<List<GithubRelease>>(
                ProjectReleaseListApi,
                ProjectFallbackReleaseListApi,
                ReleaseCacheAge(forceRefresh)
            );
            if (releases == null)
            {
                return null;
            }
            bool allowPre = AllowPreReleaseUpdates;
            GithubRelease? best = null;
            System.Version? bestVersion = null;
            foreach (GithubRelease release in releases)
            {
                if (release == null || release.Draft || release.Assets == null)
                {
                    continue;
                }
                if (release.Prerelease && !allowPre)
                {
                    continue;
                }
                if (!System.Version.TryParse((release.TagName ?? "").TrimStart('v', 'V'), out System.Version? parsed))
                {
                    best ??= release;
                    continue;
                }
                if (bestVersion == null || parsed > bestVersion)
                {
                    best = release;
                    bestVersion = parsed;
                }
            }
            return best;
        }
        catch (Exception ex)
        {
            Logger.WriteException("App::GetNewestReleaseFromListAsync", ex);
            return null;
        }
    }

    public static async Task<GithubRelease?> FindReleaseByTagAsync(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }
        try
        {
            List<GithubRelease>? releases = await GitHubCache.GetJsonWithFallbackAsync<List<GithubRelease>>(
                ProjectReleaseListApi,
                ProjectFallbackReleaseListApi,
                TimeSpan.FromMinutes(15L)
            );
            if (releases == null)
            {
                return null;
            }
            foreach (GithubRelease release in releases)
            {
                if (release != null && !release.Draft && string.Equals(release.TagName, tag, StringComparison.OrdinalIgnoreCase))
                {
                    return release;
                }
            }
            return null;
        }
        catch (Exception ex)
        {
            Logger.WriteException("App::FindReleaseByTagAsync", ex);
            return null;
        }
    }

    public static void SendLog() { }

    public static void AssertWindowsOSVersion()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            return;
        }
        if (Environment.OSVersion.Version.Major < 7)
        {
            Logger.WriteWarning("App::AssertWindowsOSVersion", $"Detected unsupported Windows version ({Environment.OSVersion.Version}).");
            if (!LaunchSettings.QuietFlag.Active)
            {
                Frontend.ShowMessageBox("Your Windows Version is not supported with Voidstrap!", MessageBoxImage.Hand);
            }
            Terminate(ErrorCode.ERROR_INVALID_FUNCTION);
        }
    }

    private static readonly System.Buffers.SearchValues<char> _spaceTabQuote = System.Buffers.SearchValues.Create([' ', '\t', '"']);

    private const int NativeRuntimeMissingExitCode = 78;

    [System.Runtime.InteropServices.LibraryImport(
        "shell32.dll",
        StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16
    )]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial void DisableProcessWindowsGhosting();

    private static DateTime _mainEnteredUtc;

    private static DateTime _appBuiltUtc;

    private static TimeSpan _upgradeCheckTime;

    internal static void NoteMainEntered(string[] args)
    {
        _mainEnteredUtc = DateTime.UtcNow;
        if (JitProfileName(args) == "Player")
            Voidstrap.Utility.LaunchHeadStart.BeginBeforeSettings();
    }

    internal static void NoteAppBuilt() => _appBuiltUtc = DateTime.UtcNow;

    private static void LogStartupTimeline()
    {
        const string LOG_IDENT = "App::StartupTimeline";

        using Process process = Process.GetCurrentProcess();
        DateTime started = process.StartTime.ToUniversalTime();
        Logger.WriteLine(
            LOG_IDENT,
            "Runtime "
                + (int)(_mainEnteredUtc - started).TotalMilliseconds
                + " ms, app styles "
                + (int)(_appBuiltUtc - _mainEnteredUtc).TotalMilliseconds
                + " ms, installed copy check and its prompts "
                + (int)_upgradeCheckTime.TotalMilliseconds
                + " ms, first window idle "
                + (int)(DateTime.UtcNow - started).TotalMilliseconds
                + " ms after process start"
        );
    }

    internal static void StartJitProfile(string[] args)
    {
        string? profile = JitProfileName(args);
        if (profile == null)
            return;
        try
        {
            string root = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Voidstrap",
                "JitProfile"
            );
            System.IO.Directory.CreateDirectory(root);
            DeleteLegacyJitProfile(root);
            System.Runtime.ProfileOptimization.SetProfileRoot(root);
            System.Runtime.ProfileOptimization.StartProfile(profile + ".jitprofile");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    private static void DeleteLegacyJitProfile(string root)
    {
        try
        {
            System.IO.File.Delete(System.IO.Path.Combine(root, "Startup.jitprofile"));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
    }

    private static string? JitProfileName(string[] args)
    {
        string[] flags = args
            .Where(static arg => arg.Length > 1 && arg[0] == '-')
            .Select(static arg => arg[1..].ToLowerInvariant())
            .ToArray();
        if (flags.Contains("watcher"))
            return "Watcher";
        if (flags.Contains("studio") || args.Any(static arg => arg.StartsWith("roblox-studio", StringComparison.OrdinalIgnoreCase)))
            return "Studio";
        if (flags.Contains("player") || args.Any(static arg => arg.StartsWith("roblox", StringComparison.OrdinalIgnoreCase)))
            return "Player";
        if (flags.Length == 0 || flags.Any(static flag => flag is "menu" or "settings" or "preferences"))
            return "Menu";
        return null;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        LinuxUiPerformance.Mark("Startup entered");
        if (Paths.StartedByLauncher)
            SetCurrentProcessExplicitAppUserModelID(Voidstrap.Utility.Shortcut.AppUserModelId);
        if (Voidstrap.Utility.Platform.IsWindows)
            DisableProcessWindowsGhosting();
        RegisterExceptionHandlers();
        if (!Voidstrap.Utility.Platform.IsWindows)
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(Dispatcher));
        if (!Cli.IsCliInvocation(e.Args) && !Voidstrap.Utility.LinuxRuntimePreflight.Verify())
        {
            Shutdown(NativeRuntimeMissingExitCode);
            return;
        }

        try
        {
            VpnHttpClient.Initialize();
            base.OnStartup(e);
            await StartAsync(e.Args);
        }
        catch (Exception ex)
        {
            FinalizeExceptionHandling(ex);
        }
    }

    private async Task StartAsync(string[] args)
    {
        LinuxUiPerformance.Install();
        if (Voidstrap.Utility.Platform.IsMacOS)
            TryStartup("macOS URL handling", () => Voidstrap.Platform.MacOS.MacOSUrlEvents.Install(OnMacOSUrlReceived));
        TryStartup("Interface scale", Voidstrap.UI.LinuxInterfaceScale.Install);
        TryStartup("Shared GPU device", Voidstrap.UI.LinuxSharedGpuDevice.Install);
        TryStartup("Window GL context", Voidstrap.UI.LinuxWindowGlContext.Install);
        TryStartup("Subpixel text", Voidstrap.UI.LinuxSubpixelText.Install);
        TryStartup("Image filtering", Voidstrap.UI.LinuxImageFiltering.Install);
        TryStartup("Vector quality", Voidstrap.UI.LinuxVectorQuality.Install);
        TryStartup("Icon outlines", Voidstrap.UI.LinuxShapeOutline.Install);
        TryStartup("System clipboard", Voidstrap.UI.LinuxClipboardBridge.Install);
        TryStartup("Font catalog order", Voidstrap.UI.LinuxFontCatalog.Install);
        TryStartup("Text fallback", Voidstrap.UI.LinuxTextFallback.Install);
        TryStartup("Application font", AppFont.Initialize);
#if CROSSPLAT
		TryStartup("Sober setup assist", Voidstrap.Integrations.SoberOnboarding.Install);
#endif
        TryStartup("Focus style", DisableFocusVisuals);
        TryStartup("Portable popups", PortableDropdowns.Install);
        TryStartup("Tooltip placement", InstallPortableToolTipPlacement);
        TryStartup("Card titles", Voidstrap.UI.CardTitleWeight.Install);
        TryStartup("Title bar hover tags", Voidstrap.UI.TitleBarHoverTag.Install);
        TryStartup("Window activity", Voidstrap.UI.WindowActivity.Install);
        TryStartup("Discord status", Voidstrap.Integrations.VoidstrapDiscordStatus.Install);
        TryStartup("Locale", Locale.Initialize);
        TryStartup("App control", Voidstrap.Utility.AppControl.Initialize);
        TryStartup("Icon font", Voidstrap.Utility.IconFontLoader.Install);
        TryStartup("Window reveal", WindowReveal.Install);
        TryStartup("Rounded window chrome", Voidstrap.UI.RoundedWindowChrome.Install);
        TryStartup("Corner style", Voidstrap.UI.CornerStyle.Install);
        TryStartup("Color emoji", Voidstrap.UI.WindowsColorEmoji.Install);
        TryStartup("Text layout", Voidstrap.UI.LinuxTextLayout.Install);
        TryStartup("Text guard", Voidstrap.UI.LinuxTextGuard.Install);
        TryStartup("Text selection highlight", Voidstrap.UI.LinuxTextSelectionHighlight.Install);
        TryStartup("Hyperlink routing", Voidstrap.UI.LinuxInlineText.Install);
        TryStartup("Dropdown lifecycle", Voidstrap.UI.LinuxComboBoxGuard.Install);
        TryStartup("Pointer hit testing", Voidstrap.UI.LinuxPointerHitTest.Install);
        TryStartup("Grid scrolling", Voidstrap.UI.LinuxDataGridScroll.Install);
        TryStartup("Image guard", Voidstrap.Utility.DynamicRenderSystem.InstallLinuxImageGuard);
        TryStartup("Background web images", Voidstrap.UI.LinuxWebImageSource.Install);
        TryStartup("Progress bar motion", Voidstrap.UI.SmoothProgress.Install);
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !Cli.IsCliInvocation(Environment.GetCommandLineArgs().Skip(1).ToArray()))
        {
            base.Exit += OnLinuxExitMarkRenderer;
            Voidstrap.Utility.LinuxStartup.BeginRendererProbe();
            if (Voidstrap.Utility.LinuxStartup.SafeMode)
                Logger.WriteLine(
                    "App::StartAsync",
                    "Safe mode is on after an unstable launch, subpixel text, the shared GPU device and hidden window reveal are off"
                );
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLinuxWindowLoaded));
        }

        bool cli = Cli.IsCliInvocation(args);
        if (cli)
            Cli.AttachTerminal();
        LaunchSettings = new LaunchSettings(cli ? [] : args);
        if (LaunchSettings.ModInstallId is string pendingModInstall)
            Voidstrap.Utility.ModInstallLink.SetPending(pendingModInstall);
        if (
            OperatingSystem.IsWindows()
            && LaunchSettings.MenuFlag.Active
            && Voidstrap.UI.TaskbarJumpList.TryForwardToOpenWindow(LaunchSettings.MenuFlag.Data)
        )
        {
            Shutdown(0);
            return;
        }
        if (LaunchSettings.DeferredCleanupFlag.Active)
        {
            await Installer.RunDeferredCleanupAsync(LaunchSettings.DeferredCleanupFlag.Data);
            Terminate();
            return;
        }
        if (LaunchSettings.AssetWarpGuardFlag.Active || LaunchSettings.AssetWarpCleanupFlag.Active)
        {
            AssetWarpLegacyCleanup.RemoveHostsEntries();
            Terminate();
            return;
        }
        ConfigureBuildIdentity();
        if (LaunchSettings.FactoryResetFlag.Active)
        {
            RunFactoryReset(LaunchSettings.FactoryResetFlag.Data);
            return;
        }
        bool headlessLaunch =
            cli
            || LaunchSettings.NvApplyFlag.Active
            || LaunchSettings.WindowAuditFlag.Active
            || LaunchSettings.TelemetryBlockFlag.Active
            || LaunchSettings.FleasionUninstallFlag.Active;
        bool portableLayout = !Voidstrap.Utility.Platform.IsWindows;
        string? installLocation;
        if (portableLayout)
        {
            Voidstrap.Platform.IPlatformHost? host = Voidstrap.Utility.Platform.RuntimeHost;
            if (host == null)
            {
                Frontend.ShowMessageBox("Voidstrap could not initialize its platform services.", MessageBoxImage.Hand);
                Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                return;
            }

            Voidstrap.Platform.OperationResult directoryResult = await host.Paths.EnsureDirectoriesAsync(_lifetimeCancellation.SafeToken());
            if (!directoryResult.Succeeded)
            {
                Frontend.ShowMessageBox(
                    "Voidstrap could not prepare its data folders: " + (directoryResult.Failure?.Message ?? "Unknown error"),
                    MessageBoxImage.Hand
                );
                Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                return;
            }

            string? applicationPath = Paths.Process;
            if (string.IsNullOrWhiteSpace(applicationPath))
            {
                Frontend.ShowMessageBox("Voidstrap could not determine its application path.", MessageBoxImage.Hand);
                Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                return;
            }

            Paths.InitializePortable(host.Paths.Storage, applicationPath);
            if (
                Voidstrap.Utility.Platform.IsMacOS
                && host.ProtocolRegistration is Voidstrap.Platform.MacOS.MacOSProtocolRegistration registration
            )
            {
                Voidstrap.Platform.OperationResult registered = await registration.RegisterAllAsync(_lifetimeCancellation.SafeToken());
                if (!registered.Succeeded)
                    Logger.WriteWarning("App::StartAsync", "Roblox URL registration failed: " + registered.Failure?.Message);
                else
                    Logger.WriteLine("App::StartAsync", "Registered Roblox player and Studio URL handlers");
            }
            installLocation = Paths.Base;
        }
        else
        {
            installLocation = InstallLocationResolver.Resolve();
            if (installLocation == null && headlessLaunch)
            {
                installLocation = Path.GetDirectoryName(Paths.Process);
            }
        }

        if (installLocation == null)
        {
            _macOSStartupReady.TrySetResult(true);
            LaunchInstaller();
            return;
        }
        if (portableLayout && !headlessLaunch && !LaunchSettings.WatcherFlag.Active && !File.Exists(App.Settings.FileLocation))
        {
            _macOSStartupReady.TrySetResult(true);
            LaunchInstaller();
            return;
        }

        if (!portableLayout)
        {
            Paths.Initialize(installLocation);
        }
        if (!portableLayout && !headlessLaunch && !EnsureInstalledExecutable())
        {
            return;
        }

        Logger.Initialize(LaunchSettings.UninstallFlag.Active || cli);
        LinuxUiPerformance.Mark("Logger ready");
        if (!cli && !Logger.Initialized && !Logger.NoWriteMode)
        {
            Logger.WriteLine("App::StartAsync", "Possible duplicate launch detected, terminating.");
            Terminate();
            return;
        }
        if (
            LaunchSettings.NvApplyFlag.Active
            || LaunchSettings.TelemetryBlockFlag.Active
            || LaunchSettings.FleasionUninstallFlag.Active
        )
        {
            _macOSStartupReady.TrySetResult(true);
            LaunchHandler.ProcessLaunchArgs();
            return;
        }
        bool deferSettingsCleanup = OperatingSystem.IsWindows()
            && (LaunchSettings.RobloxLaunchMode == LaunchMode.Player || LaunchSettings.MenuFlag.Active);
        if (!LaunchSettings.WatcherFlag.Active && !headlessLaunch && !deferSettingsCleanup)
        {
            LaunchHandler.CloseOtherInstances(closeSessions: true);
        }
        LogResolvedPaths();

        Paths.EnsureDirectories();

        if (!portableLayout)
        {
            TryStartup("Cloud folder handling", PrepareCloudSyncedInstall);
        }
        long persistentStateStarted = Stopwatch.GetTimestamp();
        LoadPersistentState();
        if (LaunchSettings.RobloxLaunchMode is LaunchMode.Player or LaunchMode.Studio && !cli && !LaunchSettings.IsHelperInvocation)
            Voidstrap.Utility.LaunchHeadStart.Begin(LaunchSettings.RobloxLaunchMode, LaunchSettings.RobloxLaunchArgs);
        Wpf.Ui.Controls.TitleBar.WindowMenuText = WindowMenuText;
        if (cli)
        {
            int exitCode = await Cli.RunAsync(args[1..]);
            Shutdown(exitCode);
            return;
        }
        if (Voidstrap.Utility.Platform.IsMacOS && Settings.Prop.LaunchWithoutVoidstrap)
        {
            Voidstrap.Platform.OperationResult direct = Voidstrap.Platform.MacOS.MacOSProtocolRegistration.SetPlayerHandler(true);
            if (!direct.Succeeded)
                Logger.WriteWarning("App::StartAsync", "Roblox could not be set as the game link handler: " + direct.Failure?.Message);
        }
        LinuxUiPerformance.Duration("Persistent state", persistentStateStarted);
        if (!portableLayout)
        {
            TryStartup("Install location repair", () => InstallLocationResolver.Repair(Paths.Base));
        }
        TryStartup("Render acceleration", Voidstrap.Utility.RenderAcceleration.ApplyProcess);
        if (!LaunchSettings.WatcherFlag.Active)
            TryStartup("Render warm up", Voidstrap.Utility.RenderAcceleration.BeginWarmUp);
        if (Voidstrap.Utility.Platform.UsesPortableUi)
        {
            TryStartup("Portable animation parity", LinuxAnimationParity.Apply);
            TryStartup("Portable animation frames", MacAnimationPump.Install);
            TryStartup("Portable popup animations", PortablePopupAnimations.Install);
        }
        TryStartup("Roblox app storage", () => Voidstrap.Integrations.RobloxAppStorage.Apply());
        TryStartup("Roblox global settings repair", () => GlobalSettings.RepairFile());
        if (!LaunchSettings.WatcherFlag.Active)
        {
            TryStartup("AssetWarp leftover cleanup", AssetWarpLegacyCleanup.Run);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                TryStartup(
                    "Linux X11 compositor restore",
                    () => Voidstrap.Platform.Linux.LinuxX11CompositorController.RestoreInterruptedSession(
                        message => Logger.WriteLine("LinuxX11Compositor", message)
                    )
                );
                TryStartup("Linux power profile restore", Voidstrap.Utility.MocktailPerformanceEngine.RestoreInterruptedPowerProfile);
            }
        }
        if (LaunchSettings.WatcherFlag.Active)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                TryStartup("Linux animation parity", LinuxAnimationParity.Apply);
                TryStartup("Portable animation frames", MacAnimationPump.Install);
                TryStartup("Portable popup animations", PortablePopupAnimations.Install);
                TryStartup("Linux screen metrics", LinuxScreenMetrics.Apply);
                TryStartup("Linux window state", LinuxWindowState.Install);
            }
            else if (Voidstrap.Utility.Platform.IsMacOS)
            {
                TryStartup("macOS animation parity", LinuxAnimationParity.Apply);
                TryStartup("Portable animation frames", MacAnimationPump.Install);
                TryStartup("Portable popup animations", PortablePopupAnimations.Install);
            }
            InitializeWatcherServices();
            _ = CacheCompression.RunInGameAsync(_lifetimeCancellation.SafeToken());
            InitializeLanguage();
            _macOSStartupReady.TrySetResult(true);
            TryStartup("Plugins", Voidstrap.Integrations.Plugins.PluginHost.Start);
            LaunchHandler.ProcessLaunchArgs();
            return;
        }

        bool launchingRoblox = LaunchSettings.RobloxLaunchMode != LaunchMode.None && !LaunchSettings.IsHelperInvocation;
        if (launchingRoblox || !LaunchSettings.IsHelperInvocation)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(StartDeferredServices));
        }
        else
        {
            long servicesStarted = Stopwatch.GetTimestamp();
            InitializeServices();
            LinuxUiPerformance.Duration("Services", servicesStarted);
        }
        long appearanceStarted = Stopwatch.GetTimestamp();
        InitializeAppearance();
        LinuxUiPerformance.Duration("Appearance", appearanceStarted);
        long languageStarted = Stopwatch.GetTimestamp();
        InitializeLanguage();
        LinuxUiPerformance.Duration("Language", languageStarted);
        if (!LaunchSettings.BypassUpdateCheck && !IsDebugBuild)
        {
            long upgradeStarted = Stopwatch.GetTimestamp();
            try
            {
                if (portableLayout)
                    await Installer.HandleLinuxUpgradeAsync();
                else
                    await Installer.HandleUpgradeAsync();
            }
            catch (Exception ex)
            {
                Logger.WriteException("App::StartAsync", "The installed copy could not be upgraded", ex);
            }
            _upgradeCheckTime = Stopwatch.GetElapsedTime(upgradeStarted);
            LinuxUiPerformance.Duration("Installed copy upgrade", upgradeStarted);
        }
        TryStartup("API registration", WindowsRegistry.RegisterApis);
        TryStartup("Mod install link registration", () => WindowsRegistry.RegisterProtocol(Voidstrap.Utility.ModInstallLink.Scheme, "Voidstrap", Paths.Application));
        _macOSStartupReady.TrySetResult(true);
        LinuxUiPerformance.Mark("Launch dispatch");
        if (!LaunchSettings.UninstallFlag.Active)
            Voidstrap.Integrations.RobloxFavorites.StartBackgroundCheck(_lifetimeCancellation.SafeToken());
        if (!LaunchSettings.UninstallFlag.Active && !LaunchSettings.IsHelperInvocation)
        {
            TryStartup("Plugins", Voidstrap.Integrations.Plugins.PluginHost.Start);
            if (LaunchSettings.RobloxLaunchMode == LaunchMode.None)
            {
                TryStartup("Homepage warm up", () => Voidstrap.Utility.HomePageWarmup.Start(_lifetimeCancellation.SafeToken()));
                TryStartup("Game video warm up", Voidstrap.UI.Elements.Controls.GameVideoView.Prewarm);
            }
        }
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(LogStartupTimeline));
        LaunchHandler.ProcessLaunchArgs();
    }

    private async void OnMacOSUrlReceived(string value)
    {
        bool isModInstall = Voidstrap.Utility.ModInstallLink.TryParse(value, out string modId);
        Uri? deeplink = null;
        if (!isModInstall && (!Voidstrap.Core.RobloxDeeplink.TryExtract(value, out deeplink) || deeplink is null))
            return;

        try
        {
            if (isModInstall)
                Voidstrap.Utility.ModInstallLink.SetPending(modId);
            await _macOSStartupReady.Task.WaitAsync(_lifetimeCancellation.SafeToken());
            if (Dispatcher.HasShutdownStarted)
                return;
            await Dispatcher.InvokeAsync(
                new Action(() =>
                {
                    if (Dispatcher.HasShutdownStarted)
                        return;
                    if (isModInstall)
                    {
                        Logger.WriteLine("App::OnMacOSUrlReceived", "Received Voidstrap mod install link for " + modId);
                        if (Windows.OfType<UI.Elements.Settings.MainWindow>().FirstOrDefault() is { } settings)
                        {
                            settings.Show();
                            settings.OpenView(Voidstrap.UI.TaskbarJumpList.ModInstallView);
                        }
                        else if (!RestartApplication([value], closeRuntime: false))
                        {
                            Logger.WriteWarning("App::OnMacOSUrlReceived", "The mod install link could not be passed to a new launch");
                        }
                        return;
                    }
                    Logger.WriteLine(
                        "App::OnMacOSUrlReceived",
                        deeplink!.Scheme.StartsWith("roblox-studio", StringComparison.OrdinalIgnoreCase)
                            ? "Received Roblox Studio link"
                            : "Received Roblox player link"
                    );
                    if (!RestartApplication([deeplink.AbsoluteUri], closeRuntime: false))
                        Logger.WriteWarning("App::OnMacOSUrlReceived", "The Roblox link could not be passed to a new launch");
                }),
                DispatcherPriority.Background
            );
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!Dispatcher.HasShutdownStarted)
                Logger.WriteException("App::OnMacOSUrlReceived", ex);
        }
    }

    private void RegisterExceptionHandlers()
    {
        DispatcherUnhandledException += GlobalExceptionHandler;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
#if !CROSSPLAT
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            try
            {
                System.Windows.Forms.Application.ThreadException += OnWindowsFormsThreadException;
            }
            catch (Exception ex)
            {
                Logger.WriteWarning("App::RegisterExceptionHandlers", "Could not hook the forms thread exception: " + ex.Message);
            }
        }
#endif
    }

    private void UnregisterExceptionHandlers()
    {
        DispatcherUnhandledException -= GlobalExceptionHandler;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
#if !CROSSPLAT
        if (Voidstrap.Utility.Platform.IsWindows)
        {
            try
            {
                System.Windows.Forms.Application.ThreadException -= OnWindowsFormsThreadException;
            }
            catch { }
        }
#endif
    }

#if !CROSSPLAT
    private void OnWindowsFormsThreadException(object? sender, System.Threading.ThreadExceptionEventArgs e)
    {
        try
        {
            Logger.WriteException("App::WindowsFormsThreadException", UnwrapException(e.Exception));
        }
        catch { }
    }
#endif

    private static bool _focusVisualsHandled;

    private static void DisableFocusVisuals()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            Current.Resources.Remove("DefaultControlFocusVisualStyle");
            Current.Resources.Remove(SystemParameters.FocusVisualStyleKey);
            return;
        }
        if (_focusVisualsHandled || !Voidstrap.Utility.Platform.IsWindows)
        {
            return;
        }
        _focusVisualsHandled = true;
        if (FrameworkElement.FocusVisualStyleProperty.GetMetadata(typeof(System.Windows.Controls.Control)).DefaultValue == null)
        {
            return;
        }
        try
        {
            FrameworkElement.FocusVisualStyleProperty.OverrideMetadata(
                typeof(System.Windows.Controls.Control),
                new FrameworkPropertyMetadata(null)
            );
        }
        catch (ArgumentException)
        {
            Logger.WriteLine("App::DisableFocusVisuals", "Focus visual metadata was already overridden, leaving it alone.");
        }
    }

    private static BuildMetadataAttribute ResolveBuildMetadata()
    {
        BuildMetadataAttribute metadata =
            Assembly.GetExecutingAssembly().GetCustomAttribute<BuildMetadataAttribute>()
            ?? new BuildMetadataAttribute(DateTime.UnixEpoch.ToString("o"), Environment.MachineName, "", "");
        if (metadata.Timestamp.ToUniversalTime() > DateTime.UnixEpoch)
        {
            return metadata;
        }
        try
        {
            string? executable = Paths.Process;
            if (!string.IsNullOrEmpty(executable) && File.Exists(executable))
            {
                metadata.Timestamp = File.GetLastWriteTime(executable);
            }
        }
        catch (Exception ex)
        {
            Logger?.WriteWarning("App::ResolveBuildMetadata", "Could not resolve the build timestamp: " + ex.Message);
        }
        return metadata;
    }

    private static void ConfigureBuildIdentity()
    {
        Logger.WriteLine("App::ConfigureBuildIdentity", "Starting Voidstrap v" + Version);
        string userAgent = "Voidstrap/" + Version;
        if (IsActionBuild)
        {
            Logger.WriteLine(
                "App::ConfigureBuildIdentity",
                $"Compiled {BuildMetadata.Timestamp.ToFriendlyString()} from commit {BuildMetadata.CommitHash} ({BuildMetadata.CommitRef})"
            );
            userAgent += IsProductionBuild ? " (Production)" : $" (Artifact {BuildMetadata.CommitHash}, {BuildMetadata.CommitRef})";
        }
        else
        {
            string machine = BuildMetadata.Machine ?? "";
            Logger.WriteLine(
                "App::ConfigureBuildIdentity",
                string.IsNullOrWhiteSpace(machine)
                    ? "Compiled " + BuildMetadata.Timestamp.ToFriendlyString()
                    : "Compiled " + BuildMetadata.Timestamp.ToFriendlyString() + " from " + machine
            );
            userAgent += string.IsNullOrWhiteSpace(machine)
                ? " (Build)"
                : " (Build " + Convert.ToBase64String(Encoding.UTF8.GetBytes(machine)) + ")";
        }
        HttpClient.DefaultRequestHeaders.Remove("User-Agent");
        HttpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", userAgent);
    }

    private static void LaunchInstaller()
    {
        Logger.Initialize(useTempDir: true);
        LaunchHandler.LaunchInstaller();
    }

    private static void RunFactoryReset(string? previousProcessId)
    {
        try
        {
            if (int.TryParse(previousProcessId, out int processId) && processId > 0 && processId != Environment.ProcessId)
            {
                using Process previousProcess = Process.GetProcessById(processId);
                if (!previousProcess.WaitForExit(15000))
                {
                    throw new InvalidOperationException("The previous Voidstrap process did not close in time");
                }
            }
        }
        catch (ArgumentException) { }
        catch (Exception ex)
        {
            Logger.Initialize(useTempDir: true);
            Logger.WriteException("App::RunFactoryReset", ex);
            Frontend.ShowMessageBox("Factory reset could not start: " + ex.Message, MessageBoxImage.Hand);
            Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
            return;
        }

        try
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
            {
                Voidstrap.Platform.IPlatformHost? host = Voidstrap.Utility.Platform.RuntimeHost;
                string? applicationPath = Paths.Process;
                if (host == null || string.IsNullOrWhiteSpace(applicationPath))
                {
                    throw new InvalidOperationException("Platform storage is unavailable");
                }
                Paths.InitializePortable(host.Paths.Storage, applicationPath);
            }
            else
            {
                string? installLocation = InstallLocationResolver.Resolve() ?? Path.GetDirectoryName(Paths.Process);
                if (string.IsNullOrWhiteSpace(installLocation))
                {
                    LaunchInstaller();
                    return;
                }
                Paths.Initialize(installLocation);
            }

            if (!Installer.CloseManagedRobloxProcesses())
            {
                Terminate(ErrorCode.ERROR_CANCELLED);
                return;
            }
            AssetWarpLegacyCleanup.Run();
            if (!Voidstrap.Integrations.TelemetryBlockCleanup.Remove())
            {
                Logger.WriteWarning(
                    "App::RunFactoryReset",
                    "The legacy telemetry block in the hosts file could not be removed, continuing the reset. Voidstrap tries again on a later start"
                );
            }
            Voidstrap.Integrations.RobloxAppStorage.Reset();
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                Voidstrap.Utility.LinuxDesktopEntry.Remove();
            }
            else if (Voidstrap.Utility.Platform.IsWindows)
            {
                ResetGeneratedShortcuts();
            }
            Paths.ResetUserData();
        }
        catch (Exception ex)
        {
            Logger.Initialize(useTempDir: true);
            Logger.WriteException("App::RunFactoryReset", ex);
            Frontend.ShowMessageBox("Factory reset could not finish: " + ex.Message, MessageBoxImage.Hand);
            Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
            return;
        }

        LaunchInstaller();
    }

    private static void ResetGeneratedShortcuts()
    {
        string[] shortcuts =
        [
            Path.Combine(Paths.Desktop, "Voidstrap.lnk"),
            Path.Combine(Paths.Desktop, Strings.LaunchMenu_LaunchRoblox + ".lnk"),
            Path.Combine(Paths.Desktop, Strings.LaunchMenu_LaunchRobloxStudio + ".lnk"),
            Path.Combine(Paths.Desktop, Strings.Menu_Title + ".lnk"),
            Path.Combine(Paths.WindowsStartMenu, "Voidstrap.lnk"),
        ];

        foreach (string shortcut in shortcuts.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (File.Exists(shortcut))
            {
                File.Delete(shortcut);
            }
        }
    }

    private static bool EnsureInstalledExecutable()
    {
        if (string.Equals(Paths.Process, Paths.Application, StringComparison.OrdinalIgnoreCase) || File.Exists(Paths.Application))
        {
            return true;
        }
        try
        {
            Directory.CreateDirectory(Paths.Base);
            File.Copy(Paths.Process, Paths.Application);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Initialize(useTempDir: true);
            Logger.WriteException("App::EnsureInstalledExecutable", ex);
            LaunchHandler.LaunchInstaller();
            return false;
        }
    }

    private static void PrepareCloudSyncedInstall()
    {
        if (!Paths.CloudSynced)
        {
            return;
        }
        Logger.WriteLine(
            "App::PrepareCloudSyncedInstall",
            "The install folder is synced by a cloud provider, Roblox data is stored under " + Paths.RobloxBase
        );
        Voidstrap.Utility.CloudFiles.Hydrate(Paths.Application);
        Voidstrap.Utility.CloudFiles.PinInstallRoot();
    }

    private static void LogResolvedPaths()
    {
        Logger.WriteLine("App::LogResolvedPaths", "Loaded from " + Paths.Process);
        Logger.WriteLine("App::LogResolvedPaths", "Temp path is " + Paths.Temp);
        _ = Task.Run(Installer.RemoveReplacedExecutables);
        Voidstrap.Utility.LogDiagnostics.WriteEnvironment();
        if (Logger.Initialized && !Logger.NoWriteMode)
            Voidstrap.Utility.LogDiagnostics.MarkSessionStarted(Logger.FileLocation);
        Voidstrap.Utility.HiddenErrorLog.Install();
        Voidstrap.Utility.RequestErrorLog.Install();

        if (!Voidstrap.Utility.Platform.IsWindows)
            return;

        Logger.WriteLine("App::LogResolvedPaths", "Start menu path is " + Paths.WindowsStartMenu);
        Logger.WriteLine(
            "App::LogResolvedPaths",
            "DLL hijack protection pinned " + Voidstrap.Utility.LoaderHardening.PinnedModuleCount + " system modules"
        );
    }

    private static void LoadPersistentState()
    {
        long started = Stopwatch.GetTimestamp();

        Task.WaitAll(
            Task.Run(() => TimedLoad("Download stats", () => DownloadStats.Load(alertFailure: false))),
            Task.Run(() => TimedLoad("State", () => State.Load(alertFailure: false))),
            Task.Run(() => TimedLoad("Roblox state", () => RobloxState.Load(alertFailure: false))),
            Task.Run(() => TimedLoad("Settings", () => Settings.Load(alertFailure: false))),
            Task.Run(() => TimedLoad("FastFlags", () => FastFlags.Load(alertFailure: false)))
        );

        App.Logger.WriteLine(
            "App::LoadPersistentState",
            "Parallel state load completed in " + (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds + " ms"
        );

        ResetHardwareAccelerationOnce();
        ResetWindowBackdropOnce();
        Voidstrap.UI.Effects.AmbientEffects.MigrateLegacySnow();
        FoldKeystrokesScalePreset();
        ResetServerInfoInTitleOnce();
        ResetClockOverlayOnce();
        LegacyInstallArchives.RestoreAll();
        Voidstrap.Integrations.TextureSwaps.LegacyTextureMods.CleanUp();
    }

    private static void FoldKeystrokesScalePreset()
    {
        AppSettings settings = Settings.Prop;
        double factor = settings.KeystrokesScalePreset switch
        {
            "Compact" => 0.80,
            "Large" => 1.25,
            _ => 1.00,
        };
        settings.KeystrokesScalePreset = "Normal";
        if (factor == 1.00)
            return;
        IEnumerable<OverlayLayoutSettings?> layouts = (settings.SessionOverlayPresets ?? [])
            .Select(static preset => preset.Settings?.OverlayLayout)
            .Append(settings.SessionOverlayPresetSnapshot?.OverlayLayout)
            .Append(settings.OverlayLayout ??= new());
        foreach (OverlayLayoutSettings layout in layouts.OfType<OverlayLayoutSettings>())
            layout.KeystrokesScale = Math.Round(layout.SafeKeystrokesScale * factor, 2);
        Settings.Save();
    }

    private static string WindowMenuText(string key) =>
        key switch
        {
            "Restore" => Strings.Ui_TitleBar_Restore,
            "Minimize" => Strings.Ui_TitleBar_Minimize,
            "Maximize" => Strings.Ui_TitleBar_Maximize,
            "Close" => Strings.Common_Close,
            _ => key,
        };

    private static void TimedLoad(string name, Action load)
    {
        long started = Stopwatch.GetTimestamp();
        load();
        LinuxUiPerformance.Duration(name + " load", started);
    }

    private const int HardwareAccelerationResetVersion = 2;

    private static void ResetHardwareAccelerationOnce()
    {
        if (
            Settings.LastFileHash is null
            || State.LastFileHash is null
            || State.Prop.HardwareAccelerationResetVersion >= HardwareAccelerationResetVersion
        )
            return;
        Settings.Prop.WPFSoftwareRender = false;
        try
        {
            Settings.SaveChecked();
            State.Prop.HardwareAccelerationResetVersion = HardwareAccelerationResetVersion;
            State.SaveChecked();
            Logger.WriteLine("App::ResetHardwareAccelerationOnce", "Hardware acceleration reset to on");
        }
        catch (Exception ex)
        {
            State.Prop.HardwareAccelerationResetVersion = 0;
            Logger.WriteException("App::ResetHardwareAccelerationOnce", ex);
        }
    }

    private const int WindowBackdropResetVersion = 2;

    private static void ResetWindowBackdropOnce()
    {
        if (Settings.Prop.WindowBackdropResetVersion >= WindowBackdropResetVersion)
            return;
        Settings.Prop.WindowBackdrop = Voidstrap.Models.Persistable.AppSettings.DefaultWindowBackdrop;
        Settings.Prop.WindowBackdropResetVersion = WindowBackdropResetVersion;
        Settings.Save();
        Logger.WriteLine("App::ResetWindowBackdropOnce", "Window backdrop reset to the default " + Settings.Prop.WindowBackdrop);
    }

    private const int ServerInfoInTitleResetVersion = 1;

    private static void ResetServerInfoInTitleOnce()
    {
        if (Settings.Prop.ServerInfoInTitleResetVersion >= ServerInfoInTitleResetVersion)
            return;
        Settings.Prop.ShowServerInfoInTitle = false;
        Settings.Prop.ServerInfoInTitleResetVersion = ServerInfoInTitleResetVersion;
        Settings.Save();
        Logger.WriteLine("App::ResetServerInfoInTitleOnce", "Add the server info for the Roblox window title reset to off");
    }

    private const int ClockOverlayResetVersion = 1;

    private static void ResetClockOverlayOnce()
    {
        if (Settings.Prop.ClockOverlayResetVersion >= ClockOverlayResetVersion)
            return;
        Settings.Prop.CurrentTimeDisplay = false;
        Settings.Prop.ClockOverlayResetVersion = ClockOverlayResetVersion;
        Settings.Save();
        Logger.WriteLine("App::ResetClockOverlayOnce", "Clock overlay reset to off");
    }

    private void StartDeferredServices()
    {
        long servicesStarted = Stopwatch.GetTimestamp();
        InitializeServices();
        Logger.WriteLine(
            "App::StartDeferredServices",
            "Background services started after the first window, took "
                + Stopwatch.GetElapsedTime(servicesStarted).TotalMilliseconds.ToString("0")
                + " ms"
        );
    }

    private void InitializeServices()
    {
        TryStartup("Controller service", UI.ControllerService.Initialize);
        InstallEnabledOverlays();
        TryStartup("Roblox telemetry restore", () => Task.Run(Voidstrap.Integrations.TelemetryBlockCleanup.RunAtStartup));
        TryStartup("Classic client redirect cleanup", () => Task.Run(Voidstrap.Integrations.OrcHostsCleanup.RunAtStartup));
        TryStartup("Old Roblox client cleanup", () => Task.Run(Voidstrap.Utility.LegacyClientCleanup.RemoveOldClients));
        if (Voidstrap.Utility.Platform.SupportsAudioDucking)
        {
            TryStartup("Audio ducking", Voidstrap.Integrations.AudioDucker.ApplyFromSettings);
            TryStartup("Headset audio", Voidstrap.Integrations.HeadsetAudio.ApplyFromSettings);
            TryStartup("Audio routing", Voidstrap.Integrations.RobloxAudioRouting.ApplyFromSettings);
        }
        if (
            !LaunchSettings.IsHelperInvocation
            && (
                !Voidstrap.Utility.Platform.SupportsWindowsClient
                || LaunchSettings.RobloxLaunchMode is LaunchMode.None or LaunchMode.Studio
            )
        )
            TryStartup("Spotify engine", StartSpotifyEngineFromSettings);
        if (!LaunchSettings.IsHelperInvocation)
            TryStartup("Snap Tap", ApplySnapTapFromSettings);
        if (!LaunchSettings.WatcherFlag.Active)
        {
            TryStartup("Rojo updater", Voidstrap.Integrations.Rojo.RojoManager.AutoUpdate);
            if (!Voidstrap.Utility.Platform.UsesLinuxHost)
                _ = RefreshRemoteDataAsync(_lifetimeCancellation.SafeToken());
        }
        if (!LaunchSettings.WatcherFlag.Active && !LaunchSettings.IsHelperInvocation)
        {
            if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                _ = Voidstrap.Utility.SavedAccounts.EnsureCurrentAccountSavedAsync(_lifetimeCancellation.SafeToken());
                _ = CleanupTempAsync(_lifetimeCancellation.SafeToken());
                _ = ShrinkCacheAsync(_lifetimeCancellation.SafeToken());
            }
        }
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            TryStartup("GPU inventory warmup", () => Task.Run(() => _ = Voidstrap.Utility.GpuInventory.HasNvidia));
    }

    internal void StartLinuxDeferredServices()
    {
        if (
            !Voidstrap.Utility.Platform.UsesLinuxHost
            || LaunchSettings.WindowAuditFlag.Active
            || Interlocked.Exchange(ref _linuxDeferredStarted, 1) != 0
        )
            return;
        _ = RunLinuxDeferredServicesAsync(_lifetimeCancellation.SafeToken());
    }

    private async Task StartLinuxDeferredFallbackAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(1500, token).ConfigureAwait(false);
            StartLinuxDeferredServices();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task RunLinuxDeferredServicesAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(750, token).ConfigureAwait(false);
            _ = TextFontInstaller.RefreshPendingAsync(token);
            if (!Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed && !LaunchSettings.UninstallFlag.Active)
                _ = Task.Run(
                    () =>
                        TryStartup(
                            "Linux desktop integration",
                            () => Voidstrap.Utility.LinuxDesktopEntry.EnsureInstalled(Paths.Application)
                        ),
                    token
                );
            else if (!LaunchSettings.UninstallFlag.Active)
                _ = Task.Run(
                    () =>
                        TryStartup(
                            "Linux desktop integration",
                            () =>
                            {
                                Voidstrap.Utility.LinuxDesktopEntry.EnsureInstalled(Paths.Application);
                                Voidstrap.Utility.LinuxDesktopEntry.RegisterSandboxSchemeHandlers();
                            }
                        ),
                    token
                );
            if (Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed)
                _ = Voidstrap.Utility.LinuxFlatpakScope.ReleaseLauncherAsync(token);
            if (LaunchSettings.WatcherFlag.Active)
                return;
            _ = RefreshRemoteDataAsync(token);
            if (LaunchSettings.IsHelperInvocation)
                return;
            _ = Voidstrap.Utility.SavedAccounts.EnsureCurrentAccountSavedAsync(token);
            _ = CleanupTempAsync(token);
            _ = ShrinkCacheAsync(token);
            _ = Task.Run(Voidstrap.Platform.Linux.LinuxGlobalHotkey.RestorePlasmaShortcuts, token);
            _ = Task.Run(() => _ = Voidstrap.Utility.GpuInventory.HasNvidia, token);
            Voidstrap.Utility.LinuxRuntimeChoice.PrefetchRosemary();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::LinuxDeferredServices", "Background startup work failed: " + ex.Message);
        }
    }

    private static void InitializeWatcherServices()
    {
        TryStartup("Memory manager", Voidstrap.Utility.MemoryManager.Start);
        Voidstrap.Integrations.Overlays.OverlayHub.MarkHostProcess();
        InstallEnabledOverlays();
        if (Voidstrap.Utility.Platform.SupportsAudioDucking)
        {
            TryStartup("Audio ducking", Voidstrap.Integrations.AudioDucker.ApplyFromSettings);
            TryStartup("Headset audio", Voidstrap.Integrations.HeadsetAudio.ApplyFromSettings);
            TryStartup("Audio routing", Voidstrap.Integrations.RobloxAudioRouting.ApplyFromSettings);
        }
        TryStartup("Snap Tap", ApplySnapTapFromSettings);
        TryStartup("Spotify engine", StartWatcherSpotifyEngine);
    }

    private static void StartWatcherSpotifyEngine() => _ = WaitForSpotifyHostAsync();

    private static async Task WaitForSpotifyHostAsync()
    {
        const string LOG_IDENT = "App::WaitForSpotifyHostAsync";
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (
                Settings.Prop.SpotifyEngineStartTrigger != SpotifyEngineStartTrigger.WhenVoidstrapStarts
                || !Settings.Prop.SpotifySignedIn
            )
                return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;
            bool requested = await dispatcher.InvokeAsync(
                () =>
                    Voidstrap.Integrations.SpotifyEngine.Shared.RequestAutomaticStart(
                        SpotifyEngineStartTrigger.WhenVoidstrapStarts
                    )
            );
            if (requested)
                return;
            await Task.Delay(500);
        }
        Logger.WriteLine(LOG_IDENT, "Another Voidstrap window keeps the Spotify engine");
    }

    private static void StartSpotifyEngineFromSettings() =>
        Voidstrap.Integrations.SpotifyEngine.Shared.RequestAutomaticStart(SpotifyEngineStartTrigger.WhenVoidstrapStarts);

    private static void InstallEnabledOverlays()
    {
        bool nativeOverlays = Voidstrap.Utility.Platform.SupportsOverlays;
        bool linuxHomepage =
            Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Integrations.Overlays.OverlaySettings.HomepageBackgroundEnabled;
        if (!nativeOverlays && !linuxHomepage)
        {
            return;
        }
        if (nativeOverlays && Settings.Prop.RiShadeEnabled)
        {
            TryStartup("RiShade", Voidstrap.Integrations.RiShade.RiShadeManager.Install);
        }
        if (nativeOverlays && Voidstrap.Integrations.AntiAliasing.AntiAliasingSettings.MethodIndex > 0)
        {
            TryStartup("Anti aliasing", Voidstrap.Integrations.AntiAliasing.AntiAliasingManager.Install);
        }
        TryStartup("Overlay hub", () => Voidstrap.Integrations.Overlays.OverlayHub.Refresh());
    }

    private static void InitializeAppearance()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            TryStartup("Linux animation parity", LinuxAnimationParity.Apply);
            TryStartup("Linux animation frames", MacAnimationPump.Install);
            TryStartup("Portable popup animations", PortablePopupAnimations.Install);
            TryStartup("Linux screen metrics", LinuxScreenMetrics.Apply);
            TryStartup("Linux window state", LinuxWindowState.Install);
            TryStartup(
                "Render loop warm up",
                () =>
                {
                    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(WarmRenderLoop));
                }
            );
            TryStartup(
                "Linux image scaling",
                () =>
                {
                    EventManager.RegisterClassHandler(
                        typeof(System.Windows.Controls.Image),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler(ApplyLinuxImageScaling)
                    );
                }
            );
            TryStartup("Linux tooltip placement", InstallPortableToolTipPlacement);
        }
        else if (Voidstrap.Utility.Platform.IsMacOS)
        {
            TryStartup("macOS animation parity", LinuxAnimationParity.Apply);
            TryStartup("macOS animation frames", MacAnimationPump.Install);
            TryStartup("Portable popup animations", PortablePopupAnimations.Install);
            TryStartup("macOS Dock presence", MacDockPresence.Install);
            TryStartup(
                "Render loop warm up",
                () =>
                {
                    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(WarmRenderLoop));
                }
            );
            TryStartup(
                "macOS image scaling",
                () =>
                {
                    EventManager.RegisterClassHandler(
                        typeof(System.Windows.Controls.Image),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler(ApplyLinuxImageScaling)
                    );
                }
            );
            TryStartup("macOS tooltip placement", InstallPortableToolTipPlacement);
            TryStartup(
                "macOS window activation",
                () =>
                {
                    EventManager.RegisterClassHandler(
                        typeof(Window),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler(ActivateMacApplication)
                    );
                }
            );
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            TryStartup(
                "Smooth font edges",
                () =>
                    EventManager.RegisterClassHandler(
                        typeof(Window),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler(ApplySmoothFontEdges)
                    )
            );
        }
        TryStartup(
            "Clear font",
            () =>
            {
                EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(ApplyClearFont));
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler(ApplyClearFont));
                EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, new RoutedEventHandler(ApplyClearFont));
            }
        );
        TryStartup("Linux file dialogs", Voidstrap.UI.LinuxFileDialog.Install);
        TryStartup("macOS file dialogs", Voidstrap.UI.MacOSFileDialog.Install);
        TryStartup("Editor compatibility", Voidstrap.UI.LinuxEditorCompat.Install);
        TryStartup(
            "Smooth scrolling",
            () =>
            {
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                {
                    Voidstrap.UI.LinuxScrollWheel.Install();
                }
                else
                {
                    Wpf.Ui.Controls.SmoothScroll.SetGlobalEnabled(Settings.Prop.SmooothBARRyesirikikthxlucipook);
                    Wpf.Ui.Controls.SmoothScroll.Register();
                }
                if (Voidstrap.Utility.Platform.IsWindows)
                    TextOptions.TextHintingModeProperty.OverrideMetadata(
                        typeof(Window),
                        new FrameworkPropertyMetadata(TextHintingMode.Fixed, FrameworkPropertyMetadataOptions.Inherits)
                    );
            }
        );
        TryStartup("Tooltip behavior", Voidstrap.UI.ToolTipBehavior.Install);
        TryStartup("Global background", GlobalBackground.Register);
        TryStartup("Application font", AppFont.Initialize);
        TryStartup("Memory manager", Voidstrap.Utility.MemoryManager.Start);
        TryStartup("Render diagnostics", LogRenderMode);
        TryStartup("Keyboard focus", Voidstrap.UI.MacKeyboardFocus.Install);
    }

    private static bool _macApplicationActivated;

    private static void ActivateMacApplication(object sender, RoutedEventArgs e)
    {
        if (_macApplicationActivated || LaunchSettings?.WindowAuditFlag.Active == true || sender is not Window { ShowActivated: true } window)
            return;
        _macApplicationActivated = true;
        _macActivationTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, window.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _macActivationTimer.Tick += OnMacActivationTick;
        _macActivationTimer.Start();
        if (Environment.GetEnvironmentVariable("VOIDSTRAP_INPUT_TRACE") == "1")
            System.Windows.Input.InputManager.Current.PreProcessInput += TraceMacInput;
    }

    private static DispatcherTimer? _macActivationTimer;

    private static int _macActivationAttempts;

    private static void OnMacActivationTick(object? sender, EventArgs e)
    {
        bool keyWindow = Voidstrap.Platform.MacOS.MacOSApplication.Activate();
        if (!keyWindow && ++_macActivationAttempts < 20)
            return;
        if (_macActivationTimer != null)
        {
            _macActivationTimer.Stop();
            _macActivationTimer.Tick -= OnMacActivationTick;
            _macActivationTimer = null;
        }
        Logger.Write(
            keyWindow ? LogSeverity.Info : LogSeverity.Warning,
            "App::OnMacActivationTick",
            (keyWindow ? "Brought Voidstrap to the front, " : "Voidstrap could not be brought to the front, ")
                + Voidstrap.Platform.MacOS.MacOSApplication.Describe()
        );
        Voidstrap.Utility.Branding.ApplyDockIcon();
    }

    private static int _tracedMacInput;

    private static void TraceMacInput(object sender, System.Windows.Input.PreProcessInputEventArgs e)
    {
        if (
            e.StagingItem.Input is System.Windows.Input.KeyEventArgs key
            && key.RoutedEvent == System.Windows.Input.Keyboard.PreviewKeyDownEvent
        )
        {
            Logger.WriteLine(
                "App::TraceMacInput",
                $"key {key.Key} system {key.SystemKey} modifiers {System.Windows.Input.Keyboard.Modifiers} focus {System.Windows.Input.Keyboard.FocusedElement?.GetType().Name ?? "none"}"
            );
            return;
        }
        if (
            e.StagingItem.Input is not System.Windows.Input.MouseEventArgs
            || e.StagingItem.Input.RoutedEvent != System.Windows.Input.Mouse.PreviewMouseMoveEvent
                && e.StagingItem.Input.RoutedEvent != System.Windows.Input.Mouse.PreviewMouseDownEvent
        )
            return;
        if (++_tracedMacInput > 40)
            return;
        Logger.WriteLine(
            "App::TraceMacInput",
            $"{e.StagingItem.Input.RoutedEvent.Name} over={System.Windows.Input.Mouse.DirectlyOver?.GetType().Name ?? "none"} {Voidstrap.Platform.MacOS.MacOSApplication.Describe()}"
        );
    }

    private static void WarmRenderLoop(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            Wpf.Ui.Animations.RenderReady.Warm(window);
        }
    }

    private static void ApplySmoothFontEdges(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window)
            return;
        try
        {
            TextOptions.SetTextRenderingMode(window, Voidstrap.Utility.Platform.UsesLinuxHost ? TextRenderingMode.Grayscale : TextRenderingMode.ClearType);
            RenderOptions.SetClearTypeHint(window, Voidstrap.Utility.Platform.UsesLinuxHost ? ClearTypeHint.Auto : ClearTypeHint.Enabled);
        }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::ApplySmoothFontEdges", "Smooth font edges could not be applied: " + ex.Message);
        }
    }

    private static void ApplyClearFont(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
            SetClearFont(element, Settings.Prop.ClearFont);
    }

    internal static void ApplyClearFontToOpenWindows()
    {
        if (Current == null)
            return;
        bool enabled = Settings.Prop.ClearFont;
        foreach (Window window in Current.Windows)
            SetClearFont(window, enabled);
    }

    private static void SetClearFont(FrameworkElement element, bool enabled)
    {
        const string LOG_IDENT = "App::SetClearFont";
        if (!enabled && TextOptions.GetTextFormattingMode(element) != TextFormattingMode.Display)
            return;
        try
        {
            if (enabled && Voidstrap.Utility.Platform.IsWindows)
            {
                TextOptions.SetTextFormattingMode(element, TextFormattingMode.Display);
                TextOptions.SetTextRenderingMode(element, TextRenderingMode.ClearType);
                RenderOptions.SetClearTypeHint(element, ClearTypeHint.Enabled);
                element.UseLayoutRounding = true;
            }
            else
            {
                element.ClearValue(TextOptions.TextFormattingModeProperty);
                if (!Voidstrap.Utility.Platform.UsesLinuxHost)
                {
                    element.ClearValue(TextOptions.TextRenderingModeProperty);
                    element.ClearValue(RenderOptions.ClearTypeHintProperty);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.WriteWarning(LOG_IDENT, "Clear font could not be applied, keeping the default text rendering: " + ex.Message);
            try
            {
                element.ClearValue(TextOptions.TextFormattingModeProperty);
            }
            catch { }
        }
    }

    private static void LogRenderMode()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            Logger.WriteLine(
                "App::LogRenderMode",
                "Rendering through ProGPU on WebGPU, the adapter is logged once the first window has a GPU device"
            );
            Logger.WriteLine(
                "App::LogRenderMode",
                "Linux session: "
                    + (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "unknown")
                    + ", windowing: "
                    + (Environment.GetEnvironmentVariable("PROGPU_WPF_LINUX_WINDOWING") ?? "auto")
                    + ", renderer stage: "
                    + Voidstrap.Utility.LinuxStartup.ActiveStage
                    + ", backend: "
                    + (Environment.GetEnvironmentVariable("VOIDSTRAP_RENDER_BACKEND") ?? "Auto")
            );
            Voidstrap.Platform.Linux.LinuxSteamOSInfo steamOS = Voidstrap.Platform.Linux.LinuxSteamOS.Current;
            if (steamOS.IsSteamOSLike || steamOS.IsGamescopeSession)
                Logger.WriteLine("App::LogRenderMode", "Running " + steamOS.Describe());
            if (Voidstrap.Platform.Linux.LinuxFlatpakHost.IsSandboxed)
            {
                bool hasX11 = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
                Logger.WriteLine(
                    "App::LogRenderMode",
                    hasX11
                        ? "Running inside the Flatpak sandbox with X11 access"
                        : "Running inside the Flatpak sandbox without X11 access, so windows cannot be dragged, snapped or shaped. Allow the X11 socket for "
                            + Voidstrap.Platform.Linux.LinuxFlatpakHost.CurrentApplicationId
                            + " in Flatseal or with flatpak override, then restart Voidstrap"
                );
            }
        }
    }

    private static void ApplyLinuxImageScaling(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Image image)
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
    }

    private const double LinuxToolTipCursorHeight = 20.0;

    private static bool _portableToolTipPlacementInstalled;

    private static void InstallPortableToolTipPlacement()
    {
        if (Voidstrap.Utility.Platform.IsWindows || _portableToolTipPlacementInstalled)
            return;
        _portableToolTipPlacementInstalled = true;
        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            FrameworkElement.ToolTipOpeningEvent,
            new System.Windows.Controls.ToolTipEventHandler(ApplyLinuxToolTipPlacement),
            true
        );
        EventManager.RegisterClassHandler(
            typeof(FrameworkContentElement),
            FrameworkContentElement.ToolTipOpeningEvent,
            new System.Windows.Controls.ToolTipEventHandler(ApplyLinuxToolTipPlacement),
            true
        );
    }

    private sealed class LinuxToolTipAnchor
    {
        public double HorizontalOffset;
        public double VerticalOffset;
        public bool AtCursorPoint;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, LinuxToolTipAnchor> LinuxToolTipAnchors =
        new();

    private static void ApplyLinuxToolTipPlacement(object sender, System.Windows.Controls.ToolTipEventArgs e)
    {
        if (sender is not DependencyObject owner)
            return;
        System.Windows.Controls.Primitives.PlacementMode placement = System.Windows.Controls.ToolTipService.GetPlacement(owner);
        if (!LinuxToolTipAnchors.TryGetValue(owner, out LinuxToolTipAnchor? anchor))
        {
            if (
                placement
                is not (
                    System.Windows.Controls.Primitives.PlacementMode.Mouse
                    or System.Windows.Controls.Primitives.PlacementMode.MousePoint
                )
            )
                return;
            anchor = new LinuxToolTipAnchor
            {
                HorizontalOffset = System.Windows.Controls.ToolTipService.GetHorizontalOffset(owner),
                VerticalOffset = System.Windows.Controls.ToolTipService.GetVerticalOffset(owner),
                AtCursorPoint = placement == System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            };
            LinuxToolTipAnchors.Add(owner, anchor);
        }
        else if (placement != System.Windows.Controls.Primitives.PlacementMode.Bottom)
        {
            LinuxToolTipAnchors.Remove(owner);
            return;
        }

        UIElement? target = owner as UIElement ?? FindToolTipHost(owner);
        if (target is null || !target.IsVisible)
        {
            System.Windows.Controls.ToolTipService.SetPlacement(owner, System.Windows.Controls.Primitives.PlacementMode.Bottom);
            LinuxToolTipAnchors.Remove(owner);
            return;
        }

        Point cursor = System.Windows.Input.Mouse.GetPosition(target);
        if (double.IsNaN(cursor.X) || double.IsNaN(cursor.Y))
            return;

        System.Windows.Controls.ToolTipService.SetPlacement(owner, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        if (!ReferenceEquals(target, owner))
            System.Windows.Controls.ToolTipService.SetPlacementTarget(owner, target);
        System.Windows.Controls.ToolTipService.SetPlacementRectangle(
            owner,
            new Rect(cursor.X, cursor.Y, 1.0, anchor.AtCursorPoint ? 1.0 : LinuxToolTipCursorHeight)
        );
        System.Windows.Controls.ToolTipService.SetHorizontalOffset(owner, anchor.HorizontalOffset);
        System.Windows.Controls.ToolTipService.SetVerticalOffset(owner, anchor.VerticalOffset);
        object? content =
            owner is FrameworkElement element ? element.ToolTip
            : owner is FrameworkContentElement contentElement ? contentElement.ToolTip
            : null;
        if (
            content is System.Windows.Controls.ToolTip toolTip
            && toolTip.ReadLocalValue(System.Windows.Controls.ToolTip.PlacementProperty)
                is System.Windows.Controls.Primitives.PlacementMode localPlacement
            && localPlacement
                is System.Windows.Controls.Primitives.PlacementMode.Mouse
                    or System.Windows.Controls.Primitives.PlacementMode.MousePoint
        )
        {
            toolTip.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            toolTip.PlacementTarget = target;
            toolTip.PlacementRectangle = new Rect(
                cursor.X,
                cursor.Y,
                1.0,
                localPlacement == System.Windows.Controls.Primitives.PlacementMode.MousePoint ? 1.0 : LinuxToolTipCursorHeight
            );
        }
    }

    private static UIElement? FindToolTipHost(DependencyObject element)
    {
        DependencyObject? current = element;
        for (int depth = 0; current is not null && depth < 32; depth++)
        {
            if (current is UIElement host)
                return host;
            current = current is FrameworkContentElement content ? content.Parent : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void InitializeLanguage()
    {
        if (!Locale.SupportedLocales.ContainsKey(Settings.Prop.Locale))
        {
            Settings.Prop.Locale = "nil";
            Settings.Save();
        }
        Locale.Set(Settings.Prop.Locale);
        TryStartup("Resource proxy", ResourceProxy.Inject);
        TryStartup("Translation service", TranslationService.Initialize);
        TryStartup("Language refresher", Voidstrap.UI.LiveLanguageRefresher.Initialize);
    }

    private static async Task RefreshRemoteDataAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(RemoveWebsiteLeftovers, cancellationToken).ConfigureAwait(false);
            await Voidstrap.Utility.RemoteData.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.WriteException("App::RefreshRemoteData", ex);
        }
    }

    private static void RemoveWebsiteLeftovers()
    {
        string documents = Paths.DocumentsData;
        string[] files =
        [
            Path.Combine(documents, "WebsiteAuth.json"),
            Path.Combine(documents, "WebsiteAuth.json.bak"),
            Path.Combine(documents, "WebsiteAuth.key"),
            Path.Combine(documents, "BootstrapperChat.json"),
            Path.Combine(Paths.Config, "WebsiteSaveQueue.dat"),
            Path.Combine(Paths.Config, "WebsiteHistorySync.json"),
            Path.Combine(Paths.Config, "QuestSession.json"),
            Path.Combine(Paths.Cache, "WebsiteProfile.json"),
            Path.Combine(Paths.Cache, "TranslationsRemote.json"),
            Path.Combine(Paths.Temp, "blackmarket-bg.png"),
        ];
        foreach (string file in files)
        {
            TryDeleteLeftover(file);
        }
        try
        {
            if (Directory.Exists(Paths.Config))
            {
                foreach (string file in Directory.EnumerateFiles(Paths.Config, "WebsiteCache_*.json"))
                {
                    TryDeleteLeftover(file);
                }
            }
            foreach (string folder in new[] { Path.Combine(Paths.Cache, "Forums"), Path.Combine(Paths.Cache, "Banners") })
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            if (Directory.Exists(documents) && !Directory.EnumerateFileSystemEntries(documents).Any())
            {
                Directory.Delete(documents);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::RemoveWebsiteLeftovers", "Could not remove old website data: " + ex.Message);
        }
    }

    private static void TryDeleteLeftover(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                Logger.WriteLine("App::TryDeleteLeftover", "Removed " + Path.GetFileName(path));
            }
        }
        catch (Exception ex)
        {
            Logger.WriteWarning("App::TryDeleteLeftover", "Could not remove " + Path.GetFileName(path) + ": " + ex.Message);
        }
    }

    private static async Task ShrinkCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            await CacheCompression.RunAsync(cancellationToken).ConfigureAwait(false);
            if (!cancellationToken.IsCancellationRequested)
                Voidstrap.Integrations.RobloxAvatar.TrimSavedAssets();
        }
        catch (Exception ex)
        {
            Logger.WriteException("App::ShrinkCacheAsync", ex);
        }
    }

    private static async Task CleanupTempAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            Installer.CleanupStaleBundleExtractions();
            Installer.CleanupUpdateBackups();
            Installer.CleanupOldHelpers();
            RobloxCacheCleaner.RemoveLeftovers();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Logger.WriteException("App::CleanupTemp", ex);
        }
    }

    private static void ApplySnapTapFromSettings()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost || !Settings.Prop.SnapTapEnabled)
        {
            Voidstrap.KeyRouting.SnapTapHook.ApplyFromSettings();
            return;
        }

        _ = Task.Run(() =>
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                Voidstrap.KeyRouting.SnapTapHook.ApplyFromSettings();
            }
            catch (Exception ex)
            {
                Logger.WriteException("App::ApplySnapTapFromSettings", ex);
            }
            finally
            {
                LinuxUiPerformance.Duration("Snap Tap in the background", started);
            }
        });
    }

    private static void TryStartup(string component, Action action)
    {
        long started = Stopwatch.GetTimestamp();
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Logger.WriteException("App::TryStartup", component + " could not start", ex);
        }
        finally
        {
            LinuxUiPerformance.Duration(component, started);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Voidstrap.UI.LinuxWindowUpdatePump.StopAllForShutdown();
        Voidstrap.UI.LinuxSharedGpuDevice.StopForShutdown();
        Voidstrap.Utility.RequestErrorLog.Uninstall();
        Voidstrap.Utility.HiddenErrorLog.Uninstall();
        Voidstrap.Utility.LogDiagnostics.MarkSessionEnded();
        LinuxUiPerformance.Shutdown();
        UnregisterExceptionHandlers();
        if (!Voidstrap.Utility.Platform.IsWindows)
            TryShutdown(() => Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle));
        TryShutdown(Voidstrap.Platform.MacOS.MacOSUrlEvents.Shutdown);
        TryShutdown(DisposeDiscordClient);
        TryShutdown(DisposeMusicPlayer);
        TryShutdown(VpnHttpClient.Shutdown);
        TryShutdown(_lifetimeCancellation.Cancel);
        TryShutdown(Voidstrap.Utility.ScreenColorEffect.Shutdown);
        TryShutdown(Voidstrap.Integrations.ServerFetchStore.Shutdown);
        TryShutdown(Voidstrap.Utility.MemoryManager.Shutdown);
        TryShutdown(Voidstrap.Utility.LinuxStartup.Shutdown);
        TryShutdown(Voidstrap.UI.ControllerService.Shutdown);
        TryShutdown(Voidstrap.Integrations.RiShade.RiShadeManager.Shutdown);
        TryShutdown(Voidstrap.Integrations.AntiAliasing.AntiAliasingManager.Shutdown);
        TryShutdown(Voidstrap.Integrations.FrameGeneration.FrameGenManager.Shutdown);
        TryShutdown(Voidstrap.Integrations.RobloxAudioRouting.Shutdown);
        TryShutdown(Voidstrap.Integrations.HeadsetAudio.Shutdown);
        TryShutdown(Voidstrap.Integrations.AudioDucker.Shutdown);
        TryShutdown(Voidstrap.Integrations.MusicDucking.MusicDucker.Shutdown);
        TryShutdown(Voidstrap.KeyRouting.SnapTapHook.Shutdown);
        TryShutdown(Voidstrap.Integrations.Rojo.RojoManager.Shutdown);
        TryShutdown(Voidstrap.Integrations.Studio.StudioIntegration.Shutdown);
        TryShutdown(() =>
            Voidstrap.Integrations.Plugins.PluginHost.Invoke("session.end", new System.Text.Json.Nodes.JsonObject { ["reason"] = "exit" })
        );
        TryShutdown(Voidstrap.Integrations.Plugins.PluginCursor.Shutdown);
        TryShutdown(Voidstrap.Integrations.Plugins.PluginHost.Shutdown);
        TryShutdown(Voidstrap.Integrations.Mcp.McpBridgeServer.Stop);
        TryShutdown(AssetCaptureStore.Shutdown);
        TryShutdown(Voidstrap.Integrations.Fullscreen.RobloxFullscreen.Shutdown);
        TryShutdown(Voidstrap.Integrations.Fullscreen.RobloxTitleBarGuard.Shutdown);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            TryShutdown(Voidstrap.Platform.Linux.LinuxClipboard.KeepAfterExit);
            TryShutdown(Voidstrap.Utility.MocktailPerformanceEngine.EndPowerBoostSession);
            TryShutdown(() =>
                Voidstrap.Platform.Linux.LinuxX11CompositorController.EndSession(
                    message => Logger.WriteLine("LinuxX11Compositor", message)
                )
            );
            TryShutdown(Voidstrap.Integrations.Overlays.OverlayHub.Shutdown);
        }
        TryShutdown(Voidstrap.Integrations.Overlays.RobloxWindowTracker.Shutdown);
        TryShutdown(Voidstrap.UI.LiveLanguageRefresher.Shutdown);
        TryShutdown(Voidstrap.UI.Utility.WindowScaling.Shutdown);
        TryShutdown(Voidstrap.Utility.SystemAccent.Shutdown);
        TryShutdown(Voidstrap.Utility.TranslationService.Shutdown);
        TryShutdown(Voidstrap.UI.GlobalBackground.ClearCache);
        TryShutdown(Voidstrap.Utility.DynamicRenderSystem.ClearCache);
        TryShutdown(Settings.FlushDeferred);
        TryShutdown(FastFlags.FlushDeferred);
        TryShutdown(Voidstrap.Utility.AppNotifications.Shutdown);
        TryShutdown(_httpClient.Dispose);
        TryShutdown(_lifetimeCancellation.Dispose);
        try
        {
            Logger.Dispose();
        }
        catch { }
        base.OnExit(e);
    }

    private static void TryShutdown(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is System.IO.FileNotFoundException or System.IO.FileLoadException)
        {
            try
            {
                Logger.WriteWarning(
                    "App::TryShutdown",
                    "Skipped a shutdown step because a library could not be loaded, usually because Voidstrap was just updated while running: "
                        + ex.Message
                );
            }
            catch { }
        }
        catch (Exception ex)
        {
            try
            {
                Logger.WriteException("App::TryShutdown", ex);
            }
            catch { }
        }
    }

    private static void DisposeDiscordClient()
    {
        DiscordClient?.Dispose();
        DiscordClient = null;
    }

    private static void DisposeMusicPlayer()
    {
        if (Application.Current.MainWindow?.DataContext is MusicPlayerViewModel musicPlayerViewModel)
        {
            musicPlayerViewModel.Dispose();
        }
    }
}
