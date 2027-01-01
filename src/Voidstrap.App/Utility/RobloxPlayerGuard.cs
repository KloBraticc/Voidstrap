using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;

namespace Voidstrap.Utility;

internal static partial class RobloxPlayerGuard
{
    internal readonly record struct RunningPlayer(int ProcessId, DateTime StartedUtc);

    private const string LaunchGateName = "Voidstrap-PlayerLaunch";

    private const string PlayerWindowClass = "WINDOWSCLIENT";

    private const string PlayerCompany = "Roblox Corporation";

    private const string PlayerDescription = "Roblox Game Client";

    private const string PlayerOriginalName = "RobloxApp.exe";

    private const uint QueryLimitedInformation = 0x1000;

    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan OverlapLimit = TimeSpan.FromSeconds(20);

    private static readonly TimeSpan WatchInterval = TimeSpan.FromSeconds(5);

    private static readonly HashSet<RunningPlayer> Approved = [];

    private static int _messageOpen;

    private static bool ReplacesRunningPlayer =>
        App.LaunchSettings.MatchmakerRejoinFlag.Active
        || App.LaunchSettings.OverlayServerJoinFlag.Active
        || JoinsFromLink(App.LaunchSettings.RobloxLaunchArgs);

    private static bool JoinsFromLink(string link) =>
        link.Length > 0 && !link.Contains("launchmode:app", StringComparison.OrdinalIgnoreCase);

    internal static bool NeedsConfirmation() => Platform.IsWindows && !ReplacesRunningPlayer && IsRunning();

    internal static bool IsRunning() => FindRunning().Count > 0;

    internal static async Task<bool> ConfirmLaunchAsync(CancellationToken token)
    {
        if (ReplacesRunningPlayer)
            return true;
        List<RunningPlayer> running = await FindSettledAsync(false, token).ConfigureAwait(false);
        return running.Count == 0 || AskToReplace(running);
    }

    private static async Task<AsyncMutex?> ClaimLaunchAsync(bool replaceRunning, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxPlayerGuard::ClaimLaunchAsync";

        replaceRunning |= ReplacesRunningPlayer;
        while (true)
        {
            AsyncMutex gate = await EnterGateAsync(GateTimeout, token).ConfigureAwait(false);
            bool claimed = false;
            List<RunningPlayer> unapproved;
            try
            {
                List<RunningPlayer> running = await FindSettledAsync(replaceRunning, token).ConfigureAwait(false);
                unapproved = replaceRunning ? [] : running.Where(player => !Approved.Contains(player)).ToList();
                if (unapproved.Count == 0)
                {
                    claimed = await CloseAsync(running, token).ConfigureAwait(false);
                    if (claimed)
                        return gate;
                    App.Logger.WriteWarning(LOG_IDENT, "The running Roblox could not be closed, so the launch was stopped");
                    Frontend.ShowMessageBox(Strings.Accounts_CloseRobloxFailed, MessageBoxImage.Warning);
                    return null;
                }
            }
            finally
            {
                if (!claimed)
                    await ReleaseAsync(gate).ConfigureAwait(false);
            }
            if (!AskToReplace(unapproved))
                return null;
        }
    }

    internal static async Task<Process?> StartPlayerAsync(ProcessStartInfo startInfo, bool replaceRunning, CancellationToken token)
    {
        if (await ClaimLaunchAsync(replaceRunning, token).ConfigureAwait(false) is not { } gate)
            return null;
        try
        {
            return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Roblox process.");
        }
        finally
        {
            await ReleaseAsync(gate).ConfigureAwait(false);
        }
    }

    internal static bool RefuseIntegration(CustomIntegration integration)
    {
        if (!Platform.IsWindows || !IsPlayerExecutable(integration.Location))
            return false;
        App.Logger.WriteWarning("RobloxPlayerGuard::RefuseIntegration", $"Integration '{integration.Name}' opens the Roblox player, so it was not started");
        Notify(string.Format(Strings.Bootstrapper_SecondRoblox_Integration, integration.Name));
        return true;
    }

    private static async Task ReleaseAsync(AsyncMutex gate)
    {
        try
        {
            await gate.ReleaseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or UnauthorizedAccessException or IOException)
        {
        }
        try
        {
            await gate.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }
    }

    internal static async Task WaitForLaunchAsync(CancellationToken token)
    {
        if (!Platform.IsWindows)
            return;
        try
        {
            if (!Mutex.TryOpenExisting(LaunchGateName, out Mutex? active))
                return;
            active.Dispose();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }
        await ReleaseAsync(await EnterGateAsync(StartupGrace, token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private static bool IsPlayerExecutable(string path)
    {
        try
        {
            FileVersionInfo version = FileVersionInfo.GetVersionInfo(path);
            return string.Equals(version.CompanyName?.Trim(), PlayerCompany, StringComparison.OrdinalIgnoreCase)
                && (
                    string.Equals(version.OriginalFilename?.Trim(), PlayerOriginalName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(version.FileDescription?.Trim(), PlayerDescription, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(path), App.RobloxPlayerExeName, StringComparison.OrdinalIgnoreCase)
                );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static async Task WatchAsync(CancellationToken token)
    {
        const string LOG_IDENT = "RobloxPlayerGuard::WatchAsync";

        if (!Platform.IsWindows)
            return;
        Dictionary<RunningPlayer, DateTime> seen = [];
        bool handled = false;
        try
        {
            while (true)
            {
                await Task.Delay(WatchInterval, token).ConfigureAwait(false);
                List<RunningPlayer> running = FindRunning(respondingOnly: true);
                List<RunningPlayer> lasting = TrackLasting(seen, running, OverlapLimit);
                if (running.Count < 2)
                {
                    seen.Clear();
                    handled = false;
                    continue;
                }
                if (lasting.Count < 2 || handled)
                    continue;

                RunningPlayer extra = lasting.MaxBy(static player => player.StartedUtc);
                App.Logger.WriteWarning(LOG_IDENT, $"Roblox process {extra.ProcessId} is a second Roblox that was started outside Voidstrap");
                if (await CloseAsync([extra], token).ConfigureAwait(false))
                {
                    seen.Remove(extra);
                    Notify(Strings.Bootstrapper_SecondRoblox_Closed);
                    continue;
                }
                handled = true;
                Notify(Strings.Bootstrapper_SecondRoblox_CloseExtra);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private static bool AskToReplace(List<RunningPlayer> running)
    {
        const string LOG_IDENT = "RobloxPlayerGuard::AskToReplace";

        App.Logger.WriteLine(LOG_IDENT, "Roblox is already running as " + string.Join(", ", running.Select(static player => player.ProcessId)));
        MessageBoxResult answer = Frontend.ShowMessageBox(
            Strings.Bootstrapper_SecondRoblox_Terms + "\n\n" + Strings.Accounts_CloseRobloxPrompt,
            MessageBoxImage.Exclamation,
            MessageBoxButton.YesNo,
            MessageBoxResult.No
        );
        if (answer != MessageBoxResult.Yes)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The second Roblox was not started");
            return false;
        }
        Approved.UnionWith(running);
        return true;
    }

    private static void Notify(string message)
    {
        if (Interlocked.Exchange(ref _messageOpen, 1) != 0)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                Frontend.ShowMessageBox(message + "\n\n" + Strings.Bootstrapper_SecondRoblox_Terms, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("RobloxPlayerGuard::Notify", ex);
            }
            finally
            {
                Volatile.Write(ref _messageOpen, 0);
            }
        });
    }

    private static async Task<AsyncMutex> EnterGateAsync(TimeSpan timeout, CancellationToken token)
    {
        AsyncMutex gate = new(false, LaunchGateName);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        try
        {
            await gate.AcquireAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (!token.IsCancellationRequested && ex is OperationCanceledException or UnauthorizedAccessException or IOException)
        {
            App.Logger.WriteWarning("RobloxPlayerGuard::EnterGateAsync", "The launch gate is unavailable, checking the running processes only");
        }
        return gate;
    }

    private static async Task<List<RunningPlayer>> FindSettledAsync(bool acceptAll, CancellationToken token)
    {
        Dictionary<RunningPlayer, DateTime> seen = [];
        Stopwatch waited = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            List<RunningPlayer> running = FindRunning();
            bool starting = IsPlayerStarting(running);
            if (!starting && running.TrueForAll(player => acceptAll || Approved.Contains(player)))
                return running;
            List<RunningPlayer> lasting = TrackLasting(seen, running, SettleTime);
            if ((!starting && lasting.Count == running.Count) || waited.Elapsed > StartupGrace + SettleTime)
                return lasting;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
    }

    private static List<RunningPlayer> TrackLasting(Dictionary<RunningPlayer, DateTime> seen, List<RunningPlayer> running, TimeSpan duration)
    {
        DateTime now = DateTime.UtcNow;
        foreach (RunningPlayer gone in seen.Keys.Except(running).ToList())
            seen.Remove(gone);
        foreach (RunningPlayer player in running)
            seen.TryAdd(player, now);
        return running.Where(player => now - seen[player] >= duration).ToList();
    }

    private static List<RunningPlayer> FindRunning(bool respondingOnly = false)
    {
        Dictionary<int, bool> windows = [];
        WindowCallback callback = (window, _) =>
        {
            if (!IsWindowVisible(window) || !HasPlayerClass(window))
                return true;
            GetWindowThreadProcessId(window, out uint owner);
            windows[(int)owner] = windows.GetValueOrDefault((int)owner) || !IsHungAppWindow(window);
            return true;
        };
        _ = EnumWindows(Marshal.GetFunctionPointerForDelegate(callback), IntPtr.Zero);
        GC.KeepAlive(callback);

        List<RunningPlayer> found = [];
        foreach ((int processId, bool responding) in windows)
        {
            if (respondingOnly && !responding)
                continue;
            if (ReadStartTime(processId) is { } started && ReadExecutablePath(processId) is { } path && IsPlayerExecutable(path))
                found.Add(new RunningPlayer(processId, started));
        }
        return found;
    }

    private static bool IsPlayerStarting(List<RunningPlayer> running)
    {
        using Process self = Process.GetCurrentProcess();
        bool starting = false;
        foreach (Process process in Process.GetProcessesByName(App.RobloxPlayerAppName))
        {
            using (process)
            {
                int processId = process.Id;
                if (starting || running.Exists(player => player.ProcessId == processId))
                    continue;
                try
                {
                    starting = process.SessionId == self.SessionId
                        && ReadStartTime(processId) is { } started
                        && DateTime.UtcNow - started < StartupGrace
                        && ReadExecutablePath(processId) is { } path
                        && IsPlayerExecutable(path);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
        return starting;
    }

    private static async Task<bool> CloseAsync(List<RunningPlayer> players, CancellationToken token)
    {
        const string LOG_IDENT = "RobloxPlayerGuard::CloseAsync";

        bool closed = true;
        foreach (RunningPlayer player in players)
        {
            try
            {
                using Process process = Process.GetProcessById(player.ProcessId);
                if (process.HasExited || process.StartTime.ToUniversalTime() != player.StartedUtc)
                    continue;
                process.Kill();
                if (!await RobloxProcesses.WaitForExitAsync(process, CloseTimeout, token).ConfigureAwait(false))
                {
                    App.Logger.WriteWarning(LOG_IDENT, $"Roblox process {player.ProcessId} did not close in time");
                    closed = false;
                    continue;
                }
                App.Logger.WriteLine(LOG_IDENT, $"Closed Roblox process {player.ProcessId}");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
            }
            catch (Exception ex) when (ex is Win32Exception or NotSupportedException)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"Roblox process {player.ProcessId} could not be closed: {ex.Message}");
                closed = false;
            }
        }
        return closed;
    }

    private static DateTime? ReadStartTime(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return process.HasExited ? null : process.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    internal static string? ReadExecutablePath(int processId)
    {
        IntPtr process = OpenProcess(QueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            char[] buffer = new char[32768];
            uint length = (uint)buffer.Length;
            return QueryFullProcessImageName(process, 0, buffer, ref length) ? new string(buffer, 0, (int)length) : null;
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    private static bool HasPlayerClass(IntPtr window)
    {
        char[] name = new char[64];
        int length = GetClassName(window, name, name.Length);
        return length > 0 && name.AsSpan(0, length).SequenceEqual(PlayerWindowClass);
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumWindows(IntPtr callback, IntPtr parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(IntPtr window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsHungAppWindow(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetClassName(IntPtr window, [Out] char[] name, int capacity);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] name, ref uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);
}
