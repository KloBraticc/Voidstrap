using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.Integrations.AssetProxy;
using Voidstrap.UI.Elements.Dialogs;
using Voidstrap.UI.ViewModels.Settings;
using Windows.Win32.Foundation;

namespace Voidstrap;

public static class LaunchHandler
{
    private static int _portableLaunchActive;

    internal static bool KeepSettingsOpenAfterPlayerLaunch =>
        OperatingSystem.IsWindows() && App.Settings.Prop.KeepVoidstrapOpenAfterRobloxLaunch && !App.LaunchSettings.TestModeFlag.Active;

    internal static bool PreserveSettingsWindowForLaunch =>
        OperatingSystem.IsWindows() &&
        ((App.LaunchSettings.RobloxLaunchMode == LaunchMode.Player && KeepSettingsOpenAfterPlayerLaunch)
         || (App.LaunchSettings.MenuFlag.Active && (KeepSettingsOpenAfterPlayerLaunch || App.LaunchSettings.MenuFlag.Data == TaskbarJumpList.HomeView)));

    public static void ProcessNextAction(NextAction action, bool isUnfinishedInstall = false)
    {
        switch (action)
        {
            case NextAction.LaunchSettings:
                App.Logger.WriteLine("LaunchHandler::ProcessNextAction", "Opening settings");
                LaunchSettings();
                break;
            case NextAction.LaunchRoblox:
                App.Logger.WriteLine("LaunchHandler::ProcessNextAction", "Opening Roblox");
                LaunchRoblox(LaunchMode.Player);
                break;
            case NextAction.LaunchRobloxStudio:
                App.Logger.WriteLine("LaunchHandler::ProcessNextAction", "Opening Roblox Studio");
                LaunchRoblox(LaunchMode.Studio);
                break;
            default:
                App.Logger.WriteLine("LaunchHandler::ProcessNextAction", "Closing");
                App.Terminate(isUnfinishedInstall ? ErrorCode.ERROR_INSTALL_USEREXIT : ErrorCode.ERROR_SUCCESS);
                break;
        }
    }

    private static void RunWindowAudit()
    {
        Dictionary<string, byte[]> configuration = SnapshotConfiguration();
        bool passed = false;
        try
        {
            passed = Voidstrap.Utility.WindowAudit.Run();
        }
        catch (Exception auditEx)
        {
            App.Logger.WriteWarning("WindowAudit", "audit harness failed: " + auditEx);
        }
        RestoreConfiguration(configuration);
        App.Terminate(passed ? ErrorCode.ERROR_SUCCESS : ErrorCode.ERROR_INSTALL_FAILURE);
    }

    private static Dictionary<string, byte[]> SnapshotConfiguration()
    {
        Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(Paths.Config))
            {
                foreach (string file in Directory.GetFiles(Paths.Config))
                    files[file] = File.ReadAllBytes(file);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("WindowAudit", "Could not snapshot the configuration: " + ex.Message);
        }
        return files;
    }

    private static void RestoreConfiguration(Dictionary<string, byte[]> files)
    {
        if (files.Count == 0)
            return;
        try
        {
            foreach (string file in Directory.GetFiles(Paths.Config))
            {
                if (!files.ContainsKey(file))
                    File.Delete(file);
            }
            foreach (KeyValuePair<string, byte[]> entry in files)
                File.WriteAllBytes(entry.Key, entry.Value);
            App.Settings.Load(false);
            App.State.Load(false);
            App.Logger.WriteLine("WindowAudit", "Restored the configuration from before the audit");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("WindowAudit", "Could not restore the configuration: " + ex.Message);
        }
    }

    public static void ProcessLaunchArgs()
    {
        if (App.LaunchSettings.ResumeLaunchFlag.Active && App.State.Prop.PendingLaunchMode > 0)
        {
            int pendingMode = App.State.Prop.PendingLaunchMode;
            App.State.Prop.PendingLaunchMode = 0;
            App.State.Save();
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Resuming deferred launch as mode " + pendingMode);
            LaunchRoblox((LaunchMode)pendingMode);
            return;
        }
        if (App.LaunchSettings.WindowAuditFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Running window audit");
            Application? auditApplication = Application.Current;
            if (auditApplication == null)
            {
                RunWindowAudit();
                return;
            }
            auditApplication.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunWindowAudit));
            return;
        }
        if (App.LaunchSettings.NvApplyFlag.Active)
        {
            bool applied = Voidstrap.Integrations.Nvidia.NvidiaProfileManager.RunElevatedChanges(App.LaunchSettings.NvApplyFlag.Data);
            Environment.ExitCode = applied ? 0 : 1;
            App.Terminate(applied ? ErrorCode.ERROR_SUCCESS : ErrorCode.ERROR_INSTALL_FAILURE);
            return;
        }
        if (App.LaunchSettings.TelemetryBlockFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Removing the legacy telemetry block from the hosts file");
            TelemetryBlockCleanup.Remove();
            App.Terminate();
            return;
        }
        if (App.LaunchSettings.FleasionUninstallFlag.Active)
        {
            int code = Voidstrap.Utility.Platform.IsWindows
                ? Voidstrap.Integrations.FleasionCleanup.RunElevatedCleanup(App.LaunchSettings.FleasionUninstallFlag.Data)
                : 1;
            Environment.ExitCode = code;
            App.Terminate(code == 0 ? ErrorCode.ERROR_SUCCESS : ErrorCode.ERROR_INSTALL_FAILURE);
            return;
        }
        if (App.LaunchSettings.OrcCleanupFlag.Active)
        {
            int code = OrcHostsCleanup.Remove() ? 0 : 1;
            Environment.ExitCode = code;
            App.Terminate(code == 0 ? ErrorCode.ERROR_SUCCESS : ErrorCode.ERROR_INSTALL_FAILURE);
            return;
        }
        if (App.LaunchSettings.DiscordJoinFlag.Active && App.LaunchSettings.RobloxLaunchMode == LaunchMode.None)
        {
            _ = JoinFromDiscordAsync();
            return;
        }
        if (!App.LaunchSettings.WatcherFlag.Active && !AwaitsPlayerConfirmation(App.LaunchSettings.RobloxLaunchMode))
        {
            if (App.LaunchSettings.RobloxLaunchMode == LaunchMode.None)
                CloseOtherInstances(PreserveSettingsWindowForLaunch);
            else
                BeginClosingOtherInstances(PreserveSettingsWindowForLaunch);
        }
        if (App.LaunchSettings.UninstallFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Opening uninstaller");
            LaunchUninstaller();
        }
        else if (App.LaunchSettings.MenuFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Opening settings");
            LaunchSettings();
        }
        else if (App.LaunchSettings.WatcherFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Opening watcher");
            LaunchWatcher();
        }
        else if (App.LaunchSettings.RejectedLink)
        {
            Frontend.ShowMessageBox(Strings.Dialog_PlayerError_FailedLaunch + "\n\n" + Strings.Library_InvalidPlace, MessageBoxImage.Warning);
            if (App.LaunchSettings.QuietFlag.Active)
                App.Terminate(ErrorCode.ERROR_INVALID_FUNCTION);
            else
                LaunchMenu();
        }
        else if (App.LaunchSettings.RobloxLaunchMode != LaunchMode.None)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", $"Opening bootstrapper ({App.LaunchSettings.RobloxLaunchMode})");
            LaunchRoblox(App.LaunchSettings.RobloxLaunchMode);
        }
        else if (App.LaunchSettings.BloxshadeFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Opening Bloxshade");
            LaunchBloxshadeConfig();
        }
        else if (!App.LaunchSettings.QuietFlag.Active)
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Opening menu");
            LaunchMenu();
        }
        else
        {
            App.Logger.WriteLine("LaunchHandler::ProcessLaunchArgs", "Closing (quiet flag active)");
            App.Terminate();
        }
    }

    private static async Task JoinFromDiscordAsync()
    {
        const string LOG_IDENT = "LaunchHandler::JoinFromDiscordAsync";

        App.Logger.WriteLine(LOG_IDENT, "Waiting for the Discord join secret");
        string? deeplink = await DiscordInvites.WaitForJoinAsync();
        Application.Current?.Dispatcher.Invoke(() =>
        {
            if (deeplink == null)
            {
                Frontend.ShowMessageBox(Strings.Discord_Invites_JoinFailed, MessageBoxImage.Warning);
                App.Terminate();
                return;
            }
            App.LaunchSettings.RobloxLaunchMode = LaunchMode.Player;
            App.LaunchSettings.RobloxLaunchArgs = deeplink;
            ProcessLaunchArgs();
        });
    }

    public static void LaunchInstaller()
    {
        InterProcessLock interProcessLock = new InterProcessLock("Installer");
        try
        {
            if (!interProcessLock.IsAcquired)
            {
                Frontend.ShowMessageBox(Strings.Dialog_AlreadyRunning_Installer, MessageBoxImage.Hand);
                App.Terminate();
                return;
            }
            else if (App.LaunchSettings.UninstallFlag.Active)
            {
                Frontend.ShowMessageBox(Strings.Bootstrapper_FirstRunUninstall, MessageBoxImage.Hand);
                App.Terminate(ErrorCode.ERROR_INVALID_FUNCTION);
                return;
            }
            else if (App.LaunchSettings.QuietFlag.Active)
            {
                Installer installer = new Installer();
                if (!installer.CheckInstallLocation())
                {
                    App.Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                    return;
                }
                try
                {
                    installer.DoInstall();
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("LaunchHandler::LaunchInstaller", ex);
                    Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Hand);
                    App.Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                    return;
                }
                interProcessLock.Dispose();
                ProcessLaunchArgs();
            }
            else
            {
                if (new LanguageSelectorDialog().ShowTopLevelDialog() != true)
                {
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchInstaller",
                        "The language picker was closed without a choice, setup continues in the current language"
                    );
                }
                Voidstrap.UI.Elements.Installer.MainWindow mainWindow = new Voidstrap.UI.Elements.Installer.MainWindow();
                mainWindow.ShowTopLevelDialog();
                interProcessLock.Dispose();
                ProcessNextAction(mainWindow.CloseAction, !mainWindow.Finished);
            }
        }
        finally
        {
            interProcessLock.Dispose();
        }
    }

    public static async void LaunchUninstaller()
    {
        try
        {
            if (Voidstrap.Utility.Platform.IsWindows && !ProcessElevation.IsAdministrator())
            {
                if (ProcessElevation.TryRestartElevated(App.LaunchSettings.Args))
                {
                    App.SoftTerminate();
                    return;
                }
                App.Terminate(ErrorCode.ERROR_CANCELLED);
                return;
            }
            using InterProcessLock interProcessLock = new InterProcessLock("Uninstaller");
            if (!interProcessLock.IsAcquired)
            {
                Frontend.ShowMessageBox(Strings.Dialog_AlreadyRunning_Uninstaller, MessageBoxImage.Hand);
                App.Terminate();
                return;
            }
            UninstallOptions options = UninstallOptions.Default;
            bool flag;
            if (App.LaunchSettings.QuietFlag.Active)
            {
                flag = true;
            }
            else
            {
                UninstallerDialog uninstallerDialog = new UninstallerDialog();
                uninstallerDialog.ShowTopLevelDialog();
                flag = uninstallerDialog.Confirmed;
                options = uninstallerDialog.Options;
            }
            if (!flag)
            {
                App.Terminate();
                return;
            }
            if (!await Installer.DoUninstallAsync(options))
            {
                App.Terminate(ErrorCode.ERROR_INSTALL_FAILURE);
                return;
            }
            Frontend.ShowMessageBox(Strings.Bootstrapper_SuccessfullyUninstalled, MessageBoxImage.Asterisk);
            App.Terminate();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException("LaunchHandler::LaunchUninstaller", ex);
        }
    }

    public static void LaunchSettings()
    {
        WaitForElevationPredecessor();
        if (OperatingSystem.IsWindows())
            Voidstrap.UI.TaskbarJumpList.Apply();
        using InterProcessLock interProcessLock = AcquireSettingsLock();
        if (interProcessLock.IsAcquired)
        {
            App.Logger.WriteLine("LaunchHandler::LaunchSettings", "Creating the settings window");
            Voidstrap.UI.Elements.Settings.MainWindow window = new(SavedAccounts.IsRobloxRunning());
            window.RequestStartupView(App.LaunchSettings.MenuFlag.Data);
            Application? application = Application.Current;
            Window? previousMainWindow = null;
            bool ownsLinuxMainWindow = Voidstrap.Utility.Platform.UsesLinuxHost && application != null;
            if (ownsLinuxMainWindow)
            {
                previousMainWindow = application!.MainWindow;
                application.MainWindow = window;
            }
            try
            {
                window.ShowTopLevelDialog();
            }
            finally
            {
                if (ownsLinuxMainWindow && ReferenceEquals(application!.MainWindow, window))
                    application.MainWindow = previousMainWindow!;
            }
            return;
        }
        App.Logger.WriteLine("LaunchHandler::LaunchSettings", "Found an already existing menu window");
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            bool raised = Voidstrap.Platform.Linux.LinuxWindowInterop.TryRaiseVoidstrapWindow(Strings.Menu_Title);
            App.Logger.Write(
                raised ? LogSeverity.Info : LogSeverity.Warning,
                "LaunchHandler::LaunchSettings",
                raised ? "Brought the open Voidstrap window to the front" : "The open Voidstrap window could not be found on this desktop"
            );
            App.Terminate();
            return;
        }
        if (OperatingSystem.IsMacOS())
        {
            bool raised = false;
            Process[] others = Process.GetProcessesByName("Voidstrap");
            try
            {
                foreach (Process other in others)
                {
                    if (other.Id != Environment.ProcessId && Voidstrap.Platform.MacOS.MacOSOverlayWindow.ActivateProcess(other.Id))
                        raised = true;
                }
            }
            finally
            {
                foreach (Process other in others)
                    other.Dispose();
            }
            App.Logger.Write(
                raised ? LogSeverity.Info : LogSeverity.Warning,
                "LaunchHandler::LaunchSettings",
                raised ? "Brought the open Voidstrap window to the front" : "The open Voidstrap window could not be brought to the front"
            );
            App.Terminate();
            return;
        }
        Process[] processesSafe = Utilities.GetProcessesSafe();
        try
        {
            Process? process = processesSafe.FirstOrDefault((Process x) => x.MainWindowTitle == Strings.Menu_Title);
            if (process != null && process.MainWindowHandle != IntPtr.Zero)
            {
                Windows.Win32.PInvoke.SetForegroundWindow(new HWND(process.MainWindowHandle));
                if (Voidstrap.UI.TaskbarJumpList.PostOpenView(process.MainWindowHandle, App.LaunchSettings.MenuFlag.Data))
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchSettings",
                        "Asked the open window to show " + App.LaunchSettings.MenuFlag.Data
                    );
            }
        }
        finally
        {
            Process[] array = processesSafe;
            foreach (Process process2 in array)
            {
                try
                {
                    process2.Dispose();
                }
                catch { }
            }
        }
        App.Terminate();
    }

    private static InterProcessLock AcquireSettingsLock()
    {
        const string LOG_IDENT = "LaunchHandler::AcquireSettingsLock";
        bool linux = Voidstrap.Utility.Platform.UsesLinuxHost;
        InterProcessLock settingsLock = new InterProcessLock("Settings", TimeSpan.Zero, linux);
        if (settingsLock.IsAcquired || !(OperatingSystem.IsWindows() || linux))
            return settingsLock;
        Stopwatch waited = Stopwatch.StartNew();
        TimeSpan longestWait = TimeSpan.FromSeconds(linux ? 5 : 20);
        while (waited.Elapsed < longestWait)
        {
            if (linux ? Voidstrap.Platform.Linux.LinuxWindowInterop.TryRaiseVoidstrapWindow(Strings.Menu_Title) : FindVisibleSettingsWindow())
            {
                App.Logger.WriteLine(LOG_IDENT, "Another Voidstrap holds the settings window");
                return settingsLock;
            }
            settingsLock.Dispose();
            settingsLock = new InterProcessLock("Settings", TimeSpan.FromMilliseconds(500), linux);
            if (settingsLock.IsAcquired)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Took over the settings lock after {waited.ElapsedMilliseconds} ms from a closing instance");
                return settingsLock;
            }
        }
        App.Logger.WriteLine(LOG_IDENT, "The settings lock is held by an instance with no visible window");
        return settingsLock;
    }

    private static bool FindVisibleSettingsWindow()
    {
        using Process self = Process.GetCurrentProcess();
        Process[] processes = Process.GetProcessesByName(self.ProcessName);
        try
        {
            foreach (Process process in processes)
            {
                try
                {
                    if (process.Id != self.Id && process.MainWindowHandle != IntPtr.Zero && process.MainWindowTitle == Strings.Menu_Title)
                        return true;
                }
                catch (InvalidOperationException)
                {
                }
            }
            return false;
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
    }

    private static void WaitForElevationPredecessor()
    {
        const string LOG_IDENT = "LaunchHandler::WaitForElevationPredecessor";
        if (!int.TryParse(App.LaunchSettings.ElevatedWaitFlag.Data, out int predecessorId)
            || predecessorId <= 0 || predecessorId == Environment.ProcessId)
            return;

        Process[] candidates = [];
        try
        {
            using Process self = Process.GetCurrentProcess();
            candidates = Process.GetProcessesByName(self.ProcessName);
            Process? predecessor = Array.Find(candidates, process => process.Id == predecessorId);
            if (predecessor is { HasExited: false } && predecessor.StartTime <= self.StartTime)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Waiting for previous instance ({predecessorId}) to exit");
                predecessor.WaitForExit(10000);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        finally
        {
            foreach (Process candidate in candidates)
                candidate.Dispose();
        }
    }

    public static void LaunchMenu()
    {
        LaunchMenuDialog launchMenuDialog = new LaunchMenuDialog();
        launchMenuDialog.ShowTopLevelDialog();
        if (launchMenuDialog.CloseAction == NextAction.LaunchRoblox)
        {
            App.Logger.WriteLine("LaunchHandler::LaunchMenu", "Opening the selected Roblox version");
            MainWindowViewModel.LaunchTarget(MainWindowViewModel.StoredLaunchClient, Voidstrap.UI.ViewModels.Installer.LaunchMenuViewModel.StudioSelected);
            return;
        }
        ProcessNextAction(launchMenuDialog.CloseAction);
    }

    public static void LaunchRoblox(LaunchMode launchMode)
    {
        if (launchMode == LaunchMode.None)
        {
            throw new InvalidOperationException("No Roblox launch mode set");
        }
        App.Settings.FlushDeferred();
        App.FastFlags.FlushDeferred();
        if (launchMode == LaunchMode.Player && ShouldKeepCurrentSettingsWindow())
        {
            StartPlayerBesideSettings();
            return;
        }
        Voidstrap.Integrations.Plugins.PluginHost.WaitForFirstLoad();
        if (
            Voidstrap.Integrations.Plugins.PluginHost.Invoke(
                "roblox.launch",
                new System.Text.Json.Nodes.JsonObject
                {
                    ["mode"] = launchMode == LaunchMode.Player ? "player" : "studio",
                    ["args"] = App.LaunchSettings.RobloxLaunchArgs,
                }
            )
            is System.Text.Json.Nodes.JsonObject launch
        )
        {
            if (launch["cancel"] is System.Text.Json.Nodes.JsonValue cancel && cancel.TryGetValue(out bool cancelled) && cancelled)
            {
                App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "A plugin cancelled the Roblox launch");
                return;
            }
            if (launch["args"] is System.Text.Json.Nodes.JsonValue args && args.TryGetValue(out string? rewritten) && rewritten != null)
                App.LaunchSettings.RobloxLaunchArgs = rewritten;
        }
        if (!Voidstrap.Utility.Platform.SupportsWindowsClient)
        {
            App.LaunchSettings.RobloxLaunchMode = launchMode;
            RunPortableLaunch(launchMode);
            return;
        }
        bool needsAssetWarpCleanup = AssetWarpLegacyCleanup.HasHostsEntries();
        if (needsAssetWarpCleanup && !ProcessElevation.IsAdministrator())
        {
            if (App.LaunchSettings.AdminRetriedFlag.Active)
            {
                App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Elevation already attempted or declined, continuing launch.");
            }
            else
            {
                App.State.Prop.PendingLaunchMode = (int)launchMode;
                App.State.Save();
                List<string> elevateArgs = ["-resumelaunch", "-adminretried"];
                if (App.LaunchSettings.RobloxLaunchArgs.Length > 0)
                {
                    elevateArgs.Add(launchMode == LaunchMode.Player ? "-player" : "-studio");
                    elevateArgs.Add(App.LaunchSettings.RobloxLaunchArgs);
                }
                App.Logger.WriteLine(
                    "LaunchHandler::LaunchRoblox",
                    "Leftover AssetWarp routing needs administrator access to remove. Requesting elevation to resume launch."
                );
                bool elevated = ProcessElevation.TryRestartElevated(elevateArgs);
                if (elevated)
                {
                    App.SoftTerminate();
                    return;
                }
                App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "User declined elevation. Continuing launch.");
                App.State.Prop.PendingLaunchMode = 0;
                App.State.Save();
            }
        }
        if (needsAssetWarpCleanup)
        {
            if (ProcessElevation.IsAdministrator())
            {
                AssetWarpLegacyCleanup.RemoveHostsEntries();
            }
            if (AssetWarpLegacyCleanup.HasHostsEntries())
            {
                App.Logger.WriteWarning(
                    "LaunchHandler::LaunchRoblox",
                    "Leftover AssetWarp routing is still in the hosts file, Roblox assets will fail to load until it is removed"
                );
                if (!App.LaunchSettings.QuietFlag.Active)
                {
                    Frontend.ShowMessageBox(Strings.Bootstrapper_AssetWarpRoutingLeftover, MessageBoxImage.Exclamation);
                }
            }
        }
        App.LaunchSettings.RobloxLaunchMode = launchMode;
        LaunchHeadStart.Begin(launchMode, App.LaunchSettings.RobloxLaunchArgs);
        if (!App.LaunchSettings.MatchmakerRejoinFlag.Active)
        {
            try
            {
                if (App.State.Prop.MatchmakerAttempts != null && App.State.Prop.MatchmakerAttempts.Count > 0)
                {
                    App.State.Prop.MatchmakerAttempts.Clear();
                    try
                    {
                        App.State.Save();
                    }
                    catch { }
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchRoblox",
                        "New launch by the user, cleared the old matchmaker attempt counters"
                    );
                }
            }
            catch { }
        }
        if (Voidstrap.Utility.Platform.SupportsWindowsClient && !File.Exists(Path.Combine(Paths.System, "mfplat.dll")))
        {
            Frontend.ShowMessageBox(Strings.Bootstrapper_WMFNotFound, MessageBoxImage.Hand);
            if (!App.LaunchSettings.QuietFlag.Active)
            {
                Utilities.ShellExecute(
                    "https://support.microsoft.com/en-us/topic/media-feature-pack-list-for-windows-n-editions-c1c6fffa-d052-8338-7a79-a4bb980a700a"
                );
            }
            App.Terminate(ErrorCode.ERROR_FILE_NOT_FOUND);
            return;
        }
        bool flag2 = string.Equals(Environment.GetEnvironmentVariable("VOIDSTRAP_FORCE_NATIVE"), "1", StringComparison.Ordinal);
        if (!flag2 && !AwaitsPlayerConfirmation(launchMode))
        {
            BeginClosingOtherInstances(launchMode == LaunchMode.Player && KeepSettingsOpenAfterPlayerLaunch);
        }
        App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Initializing bootstrapper");
        Bootstrapper bootstrapper = new(launchMode) { CancellationHandledByCaller = true };
        App.Bootstrapper = bootstrapper;
        Application? application = Application.Current;
        var settingsWindow = application?.Dispatcher.Invoke(
            () => application.Windows.OfType<Voidstrap.UI.Elements.Settings.MainWindow>().FirstOrDefault()
        );
        IBootstrapperDialog? bootstrapperDialog = null;
        bool showDialog = !App.LaunchSettings.QuietFlag.Active && !flag2;
        TaskCompletionSource dialogReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (showDialog)
            bootstrapper.DialogReady = dialogReady.Task;
        Task launching = Task.Run(bootstrapper.Run);
        if (showDialog)
        {
            App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Initializing bootstrapper dialog");
            try
            {
                bootstrapperDialog = App.Settings.Prop.BootstrapperStyle.GetNew();
                bootstrapperDialog.Bootstrapper = bootstrapper;
                bootstrapper.Dialog = bootstrapperDialog;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, dialogReady.SetResult);
            }
            catch
            {
                dialogReady.SetResult();
                throw;
            }
        }
        if (App.Settings.Prop.ExclusiveFullscreen && Voidstrap.Utility.Platform.IsWindows)
        {
            _ = RobloxFullscreen.WaitAndTriggerFullscreenAsync(bootstrapper.CancellationToken);
        }
        launching
            .ContinueWith(
                delegate (Task t)
                {
                    App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Bootstrapper task has finished");
                    bool cancelled = bootstrapper.UserRequestedCancellation;
                    bool keepSettingsOpen = false;
                    try
                    {
                        if (cancelled || bootstrapper.LaunchRefused)
                        {
                            if (cancelled)
                                bootstrapper.StopCancelledLaunch();
                            try
                            {
                                bootstrapperDialog?.CloseBootstrapper();
                            }
                            catch (InvalidOperationException) { }

                            if (settingsWindow != null && application is { Dispatcher.HasShutdownStarted: false })
                                keepSettingsOpen = application.Dispatcher.Invoke(() => application.Windows.Cast<Window>().Contains(settingsWindow));
                            if (keepSettingsOpen)
                                App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Roblox launch cancelled, keeping the settings window open");
                            else if (cancelled)
                                Watcher.ReopenHomeIfEnabled("Roblox launch cancelled");
                        }
                        else if (t.IsFaulted)
                        {
                            App.Logger.WriteWarning("LaunchHandler::LaunchRoblox", "An exception occurred when running the bootstrapper");
                            if (t.Exception != null)
                            {
                                App.FinalizeExceptionHandling(t.Exception);
                            }
                        }
                    }
                    finally
                    {
                        if (!keepSettingsOpen)
                            App.SoftTerminate(cancelled ? ErrorCode.ERROR_CANCELLED : ErrorCode.ERROR_SUCCESS);
                    }
                }
            );
        if (!launching.IsCompleted)
            bootstrapperDialog?.ShowBootstrapper();
        App.Logger.WriteLine("LaunchHandler::LaunchRoblox", "Exiting");
    }

    internal static bool ShouldKeepCurrentSettingsWindow()
    {
        if (!KeepSettingsOpenAfterPlayerLaunch || Application.Current is not { } application || application.Dispatcher.HasShutdownStarted)
            return false;

        return application.Dispatcher.Invoke(() => application.Windows.OfType<UI.Elements.Settings.MainWindow>().Any(window => window.IsVisible));
    }

    private static void StartPlayerBesideSettings()
    {
        const string LOG_IDENT = "LaunchHandler::StartPlayerBesideSettings";

        try
        {
            ProcessStartInfo info = new(Paths.LaunchExecutable) { UseShellExecute = false };
            info.ArgumentList.Add("-player");
            if (!string.IsNullOrEmpty(App.LaunchSettings.RobloxLaunchArgs))
                info.ArgumentList.Add(App.LaunchSettings.RobloxLaunchArgs);
            using Process? process = Process.Start(info);
            if (process == null)
                throw new InvalidOperationException("The launch process did not start");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(string.Format(Strings.Ui_Shortcuts_LaunchFailed, ex.Message), MessageBoxImage.Error);
        }
    }

    private static readonly CancellationTokenSource _residentCancellation = new();

    private static int _residentActive;

    private static readonly TaskCompletionSource<bool> PortableSessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static bool PortableSessionActive { get; private set; }

    private static void RunPortableLaunch(LaunchMode launchMode)
    {
        PortableSessionActive = true;
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            _ = Task.Run(() => LaunchPortableRuntimeAsync(launchMode));
        KeepAliveUntilPortableSessionEnds();
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
            _ = LaunchPortableRuntimeAsync(launchMode);
    }

    private const string LaunchKeepAliveTitle = "Voidstrap Launch";

    private static Window? _launchKeepAliveWindow;

    private static void KeepAliveUntilPortableSessionEnds()
    {
        Application? application = Application.Current;
        if (application is null || !application.Dispatcher.CheckAccess())
        {
            WaitForPortableSession();
            return;
        }

        try
        {
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::KeepAliveUntilPortableSessionEnds", "The shutdown mode could not be set: " + ex.Message);
        }

        try
        {
            Window window = new()
            {
                Title = LaunchKeepAliveTitle,
                Width = 1,
                Height = 1,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                WindowState = Voidstrap.Utility.Platform.UsesLinuxHost
                    ? System.Windows.WindowState.Normal
                    : System.Windows.WindowState.Minimized,
            };
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                Voidstrap.Integrations.Overlays.LinuxOverlaySurface.ReleaseMainWindowClaim(window);
            }
            window.Show();
            window.Hide();
            _launchKeepAliveWindow = window;
            application.MainWindow = window;
            Voidstrap.UI.LinuxHiddenWindow.Hide(window, LaunchKeepAliveTitle);
            Voidstrap.UI.LinuxIdleLoop.Attach(window);
            CloseSettingsWindows(application);
            App.Logger.WriteLine("LaunchHandler::KeepAliveUntilPortableSessionEnds", "Holding the session open while Roblox starts");
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::KeepAliveUntilPortableSessionEnds", "The session could not be held open: " + ex.Message);
        }

        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.UI.LinuxWindowMemory.KeepSessionTrimmed(application.Dispatcher, PortableSessionEnded.Task);

        PortableSessionEnded.Task.ContinueWith(
            delegate
            {
                ReleaseLaunchKeepAlive();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

    private static void CloseSettingsWindows(Application application)
    {
        try
        {
            foreach (Window open in application.Windows.OfType<Window>().ToArray())
            {
                if (open is Voidstrap.UI.Elements.Settings.MainWindow settings)
                {
                    App.Logger.WriteLine(
                        "LaunchHandler::CloseSettingsWindows",
                        "Closing the Voidstrap window so the session runs from the tray"
                    );
                    settings.Close();
                    Voidstrap.UI.LinuxWindowMemory.ReleaseAfterClose(settings, compact: true);
                }
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::CloseSettingsWindows", "The Voidstrap window could not be closed: " + ex.Message);
        }
    }

    private static void ReleaseLaunchKeepAlive()
    {
        Voidstrap.UI.LinuxTaskbarPresence.StopForShutdown();
        Window? window = Interlocked.Exchange(ref _launchKeepAliveWindow, null);
        if (window is null)
        {
            return;
        }

        Application? application = Application.Current;
        if (application is null)
        {
            return;
        }

        void close()
        {
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("LaunchHandler::ReleaseLaunchKeepAlive", "The session window could not be closed: " + ex.Message);
            }
        }

        try
        {
            if (application.Dispatcher.CheckAccess())
            {
                close();
            }
            else
            {
                application.Dispatcher.Invoke(close);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::ReleaseLaunchKeepAlive", "The session window could not be reached: " + ex.Message);
        }
    }

    private static void WaitForPortableSession()
    {
        try
        {
            PortableSessionEnded.Task.Wait();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::WaitForPortableSession", "The launch wait ended early: " + ex.Message);
        }
    }

    private const int SoberStartupAttempts = 60;

    private const int SoberExitConfirmations = 5;

    private static async Task<int> WaitForMacProcessAsync(
        string processName,
        DateTime launchRequestedUtc,
        CancellationToken cancellationToken
    )
    {
        for (int attempt = 0; attempt < 120; attempt++)
        {
            int newest = 0;
            DateTime newestStart = DateTime.MinValue;
            foreach (Process process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    try
                    {
                        DateTime started = process.StartTime.ToUniversalTime();
                        if (!process.HasExited && started > newestStart && (attempt >= 20 || started >= launchRequestedUtc.AddSeconds(-1)))
                        {
                            newest = process.Id;
                            newestStart = started;
                        }
                    }
                    catch (Exception) { }
                }
            }
            if (newest > 0)
            {
                App.Logger.WriteLine("LaunchHandler::WaitForMacProcessAsync", $"Watching Roblox process {newest}");
                return newest;
            }
            await Task.Delay(500, cancellationToken);
        }
        App.Logger.WriteWarning(
            "LaunchHandler::WaitForMacProcessAsync",
            processName + " did not appear in the process list, activity tracking is skipped for this launch"
        );
        return 0;
    }

    private static async Task<bool> WaitForLinuxPlayerExitAsync(bool mocktail, CancellationToken cancellationToken)
    {
        string runtimeName = mocktail ? "Mocktail" : "Sober";
        Voidstrap.Platform.Linux.LinuxSoberProcessProbe? probe = mocktail
            ? null
            : new Voidstrap.Platform.Linux.LinuxSoberProcessProbe(new Voidstrap.Core.SystemProcessService());

        async Task<bool> IsRunningAsync()
        {
            return mocktail
                ? await Task.Run(Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow, cancellationToken)
                : await probe!.IsRunningAsync(cancellationToken);
        }

        bool started = false;

        for (int attempt = 0; attempt < SoberStartupAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsRunningAsync())
            {
                started = true;
                break;
            }

            if (await Voidstrap.Utility.LinuxSessionHandoff.WaitForHandoffAsync(TimeSpan.FromSeconds(1), cancellationToken))
            {
                App.Logger.WriteLine("LaunchHandler::WaitForLinuxPlayerExitAsync", "Another Voidstrap launch is taking over the Roblox session");
                return true;
            }
        }

        if (!started)
        {
            App.Logger.WriteLine(
                "LaunchHandler::WaitForLinuxPlayerExitAsync",
                "Roblox never appeared in the process list, falling back to the launch process lifetime"
            );
            return false;
        }

        int missed = 0;
        bool waitingForRejoin = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (await IsRunningAsync())
            {
                missed = 0;
                waitingForRejoin = false;
            }
            else if (Voidstrap.Integrations.ServerMatchmaker.LinuxRejoinInProgress)
            {
                missed = 0;
                if (!waitingForRejoin)
                {
                    waitingForRejoin = true;
                    App.Logger.WriteLine(
                        "LaunchHandler::WaitForLinuxPlayerExitAsync",
                        runtimeName + " is restarting for a matchmaker rejoin, keeping Voidstrap resident"
                    );
                }
            }
            else
            {
                missed++;

                if (missed >= SoberExitConfirmations)
                {
                    return true;
                }

                App.Logger.WriteLine(
                    "LaunchHandler::WaitForLinuxPlayerExitAsync",
                    runtimeName
                        + " was not found on process check "
                        + missed
                        + " of "
                        + SoberExitConfirmations
                        + ", waiting before deciding it closed"
                );
            }

            if (await Voidstrap.Utility.LinuxSessionHandoff.WaitForHandoffAsync(TimeSpan.FromSeconds(2), cancellationToken))
            {
                App.Logger.WriteLine("LaunchHandler::WaitForLinuxPlayerExitAsync", "Another Voidstrap launch is taking over the Roblox session");
                return true;
            }
        }

        return false;
    }

    private static bool StartStudioResident(int processId)
    {
        try
        {
            Voidstrap.Integrations.Studio.StudioIntegration.Start(studioSession: true);
            _ = Task.Run(
                async delegate
                {
                    try
                    {
                        await WaitForStudioExitAsync(processId, _residentCancellation.Token);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning("LaunchHandler::StartStudioResident", "Waiting for Roblox Studio failed: " + ex.Message);
                    }

                    App.Logger.WriteLine("LaunchHandler::StartStudioResident", "Roblox Studio has exited, shutting down");
                    try
                    {
                        Voidstrap.Integrations.Studio.StudioIntegration.Shutdown();
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::StartStudioResident",
                            "The Studio integration could not be stopped: " + ex.Message
                        );
                    }

                    if (App.Settings.Prop.CleanerOptions != CleanerOptions.Never)
                    {
                        try
                        {
                            Cleaner.DoCleaning();
                        }
                        catch (Exception ex)
                        {
                            App.Logger.WriteWarning("LaunchHandler::StartStudioResident", "The cleaner could not finish: " + ex.Message);
                        }
                    }

                    Volatile.Write(ref _residentActive, 0);
                    Watcher.ReopenSettingsForTestModeOnce();
                    PortableSessionEnded.TrySetResult(true);
                    App.Terminate();
                }
            );

            Volatile.Write(ref _residentActive, 1);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                Voidstrap.UI.LinuxTaskbarPresence.HideWhileSessionRuns();
            App.Logger.WriteLine(
                "LaunchHandler::StartStudioResident",
                "Voidstrap is staying resident so the Roblox Studio presence keeps running"
            );
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(
                "LaunchHandler::StartStudioResident",
                "Voidstrap could not stay resident for Roblox Studio: " + ex.Message
            );
            return false;
        }
    }

    private static bool IsAnyProcessRunning(string processName) => Voidstrap.Utility.ProcessScan.Any(processName);

    private static bool IsProcessAlive(int processId) => Voidstrap.Utility.ProcessScan.IsAlive(processId);

    private static async Task WaitForStudioExitAsync(int processId, CancellationToken cancellationToken)
    {
        Voidstrap.Platform.Linux.LinuxVinegarProcessProbe probe = new(new Voidstrap.Core.SystemProcessService());
        int missed = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            bool running =
                IsProcessAlive(processId)
                || (
                    Voidstrap.Utility.Platform.IsMacOS
                        ? IsAnyProcessRunning(Voidstrap.Utility.Platform.RobloxStudioProcessName)
                        : await probe.IsRunningAsync(cancellationToken)
                );
            if (running)
            {
                missed = 0;
            }
            else if (++missed >= SoberExitConfirmations)
            {
                return;
            }
            await Task.Delay(2000, cancellationToken);
        }
    }

    private static bool StartResidentWatcher(
        int processId,
        bool isPlayer,
        bool waitForLinuxPlayerExit = false,
        Task<Voidstrap.Platform.ProcessExecution>? processCompletion = null,
        bool mocktail = false,
        bool resumed = false,
        Task<int>? rosemaryExit = null,
        string? logFile = null
    )
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !isPlayer)
            return StartStudioResident(processId);

        try
        {
            Voidstrap.Models.WatcherData watcherData = new()
            {
                ProcessId = processId,
                LogFile = logFile,
                AutoclosePids = [],
                JoiningGame = !resumed && Voidstrap.Integrations.LaunchInterceptor.IsGameJoin(App.LaunchSettings.RobloxLaunchArgs),
            };

            Watcher resident = new(watcherData);
            Voidstrap.Integrations.LinuxAutoFullscreen? autoFullscreen = null;

            if (Voidstrap.Utility.Platform.UsesLinuxHost && isPlayer && !resumed)
            {
                System.Windows.Application? application = System.Windows.Application.Current;

                application?.Dispatcher.Invoke(
                    delegate
                    {
                        autoFullscreen = new Voidstrap.Integrations.LinuxAutoFullscreen();
                        autoFullscreen.Start();
                    }
                );
            }

            _ = Task.Run(
                async delegate
                {
                    try
                    {
                        Task residentTask = resident.Run();
                        bool playerExitObserved =
                            Voidstrap.Utility.Platform.UsesLinuxHost
                            && waitForLinuxPlayerExit
                            && await WaitForLinuxPlayerExitAsync(mocktail, _residentCancellation.Token);
                        if (!playerExitObserved)
                            await residentTask;
                        // The next launch only closes this game once this session is gone, so waiting for it would hold up both
                        if (
                            processCompletion != null
                            && !(Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxSessionHandoff.IsHandoffRequested())
                        )
                            await LogRuntimeProcessExitAsync(processCompletion);
                        if (Voidstrap.Utility.Platform.IsMacOS)
                            await Task.WhenAny(Voidstrap.Integrations.ServerMatchmaker.MacHandoffTask, Task.Delay(20000));
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::StartResidentWatcher",
                            "The resident watcher stopped unexpectedly: " + ex.Message
                        );
                    }

                    App.Logger.WriteLine("LaunchHandler::StartResidentWatcher", "Roblox has exited, shutting down");
                    Voidstrap.Utility.LinuxSessionGuard.Disarm();
                    if (Voidstrap.Utility.Platform.UsesLinuxHost)
                    {
                        Voidstrap.Utility.MocktailPerformanceEngine.EndPowerBoostSession();
                        Voidstrap.Platform.Linux.LinuxX11CompositorController.EndSession(
                            message => App.Logger.WriteLine("LinuxX11Compositor", message)
                        );
                    }
                    Voidstrap.Integrations.Overlays.LinuxGameOverlay.Stop();
                    if (Voidstrap.Utility.Platform.IsMacOS && !Voidstrap.Integrations.ServerMatchmaker.MacHandoffStarted)
                        Voidstrap.Utility.MacRobloxIcon.Restore();
                    try
                    {
                        autoFullscreen?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning("LaunchHandler::StartResidentWatcher", "Auto fullscreen could not be released: " + ex.Message);
                    }

                    try
                    {
                        resident.Dispose();
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning("LaunchHandler::StartResidentWatcher", "The watcher could not be disposed: " + ex.Message);
                    }

                    if (App.Settings.Prop.CleanerOptions != CleanerOptions.Never)
                    {
                        try
                        {
                            Cleaner.DoCleaning();
                        }
                        catch (Exception ex)
                        {
                            App.Logger.WriteWarning("LaunchHandler::StartResidentWatcher", "The cleaner could not finish: " + ex.Message);
                        }
                    }

                    if (Voidstrap.Utility.Platform.UsesLinuxHost)
                        Voidstrap.Utility.LinuxSessionHandoff.ClearResident();
                    Volatile.Write(ref _residentActive, 0);
                    if (rosemaryExit != null && !_residentCancellation.IsCancellationRequested)
                        await ReportRosemaryCrashAsync(rosemaryExit);
                    resident.ShowCrashMessage();
                    await Voidstrap.Integrations.VoidEditClipHandoff.PromptAsync();
                    Watcher.ReopenSettingsForTestModeOnce();
                    PortableSessionEnded.TrySetResult(true);
                    App.Terminate();
                }
            );

            if (Voidstrap.Utility.Platform.UsesLinuxHost && isPlayer)
            {
                Voidstrap.Utility.LinuxSessionHandoff.RegisterResident();
                Voidstrap.Utility.LinuxSessionGuard.Arm(
                    new WatcherData
                    {
                        ProcessId = processId,
                        LogFile = logFile,
                        AutoclosePids = [],
                        Mocktail = mocktail,
                        WaitForLinuxRuntime = waitForLinuxPlayerExit,
                        HomepageShader = Voidstrap.Integrations.Overlays.OverlayHub.LinuxHomepageNativeShaderActive,
                    }
                );
            }
            Volatile.Write(ref _residentActive, 1);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
                Voidstrap.UI.LinuxTaskbarPresence.HideWhileSessionRuns();
            App.Logger.WriteLine(
                "LaunchHandler::StartResidentWatcher",
                "Voidstrap is staying resident so overlays and integrations keep running"
            );
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::StartResidentWatcher", "The resident watcher could not start: " + ex.Message);
            return false;
        }
    }

    private static async Task ReportRosemaryCrashAsync(Task<int> exit)
    {
        const string LOG_IDENT = "LaunchHandler::ReportRosemaryCrash";
        try
        {
            int exitCode = await exit.WaitAsync(TimeSpan.FromSeconds(5));
            if (!Voidstrap.Platform.Linux.LinuxRosemary.IsCrashExitCode(exitCode))
            {
                App.Logger.WriteLine(LOG_IDENT, "Rosemary closed normally with code " + exitCode);
                return;
            }
            App.Logger.WriteWarning(LOG_IDENT, "Rosemary closed unexpectedly with code " + exitCode);
            ShowRosemaryFailure(Strings.Dialog_PlayerError_ClosedUnexpectedly, canRetry: false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The Rosemary exit code could not be read: " + ex.Message);
        }
    }

    private static async Task<int> WaitForRosemaryExitAsync(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    private static void ShowRosemaryFailure(string message, bool canRetry = true)
    {
        string? reason = Voidstrap.Platform.Linux.LinuxRosemary.ReadLaunchError();
        ShowPortableLaunchFailure(reason == null ? message : message + "\n\n" + reason, canRetry);
    }

    private static async Task LogRuntimeProcessExitAsync(Task<Voidstrap.Platform.ProcessExecution> completion)
    {
        try
        {
            Voidstrap.Platform.ProcessExecution result = await completion.ConfigureAwait(false);
            if (result.ExitCode == 0)
                return;

            string error = result.StandardError.Trim();
            if (error.Length > 4096)
                error = error[..4096];
            App.Logger.WriteLine(
                "LaunchHandler::RuntimeProcessExit",
                "Mocktail exited with code " + result.ExitCode + (error.Length > 0 ? ": " + error : string.Empty)
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::RuntimeProcessExit", "Mocktail exit diagnostics could not be read: " + ex.Message);
        }
    }

    private static async Task<bool> LaunchRosemaryAsync(
        Bootstrapper bootstrapper,
        Voidstrap.Platform.RuntimeKind runtimeKind,
        string launchTarget,
        CancellationToken cancellation
    )
    {
        const string LOG_IDENT = "LaunchHandler::LaunchRosemary";
        bool player = runtimeKind == Voidstrap.Platform.RuntimeKind.Player;
        Voidstrap.Platform.Linux.RosemaryApplication application = player
            ? Voidstrap.Platform.Linux.RosemaryApplication.Player
            : Voidstrap.Platform.Linux.RosemaryApplication.Studio;

        SetPortableLaunchStatus("Checking for Rosemary updates");
        Voidstrap.Platform.Linux.LinuxRosemary.DownloadSegments = DownloadConfiguration.NormalizeSegments(
            App.Settings.Prop.MaxDownloadSegments
        );
        Voidstrap.Platform.Linux.RosemaryRobloxOptions options = new(
            App.Settings.Prop.IsChannelEnabled ? App.Settings.Prop.Channel : null,
            App.Settings.Prop.ForceRobloxReinstall
        );
        System.Diagnostics.Stopwatch prepareClock = System.Diagnostics.Stopwatch.StartNew();
        Task<Voidstrap.Platform.OperationResult<string>> runtimeTask = Voidstrap.Platform.Linux.LinuxRosemary.EnsureRuntimeAsync(
            SetPortableLaunchStatus,
            cancellation
        );
        Task<Voidstrap.Platform.OperationResult<string>> robloxTask = Voidstrap.Platform.Linux.LinuxRosemary.EnsureRobloxAsync(
            application,
            options,
            SetPortableLaunchStatus,
            cancellation
        );
        await Task.WhenAll(runtimeTask, robloxTask);
        cancellation.ThrowIfCancellationRequested();
        Voidstrap.Platform.OperationResult<string> runtime = runtimeTask.Result;
        Voidstrap.Platform.OperationResult<string> roblox = robloxTask.Result;
        if (!runtime.Succeeded || runtime.Value is null)
        {
            ShowPortableLaunchFailure(runtime.Failure?.Message ?? "Rosemary could not be installed.");
            return false;
        }
        App.Logger.WriteLine(
            LOG_IDENT,
            "Using Rosemary " + Voidstrap.Platform.Linux.LinuxRosemary.InstalledRuntimeVersion + " from " + runtime.Value
        );
        if (player && roblox.Failure?.Code == "RobloxRunning")
        {
            if (!await CloseRosemaryPlayerAsync(cancellation))
                return false;
            roblox = await Voidstrap.Platform.Linux.LinuxRosemary.EnsureRobloxAsync(
                application,
                options,
                SetPortableLaunchStatus,
                cancellation
            );
        }
        if (!roblox.Succeeded || roblox.Value is null)
        {
            ShowPortableLaunchFailure(
                roblox.Failure?.Code == "RobloxRunning"
                    ? Strings.Accounts_CloseRobloxFailed
                    : roblox.Failure?.Message ?? "Roblox could not be installed."
            );
            return false;
        }
        if (player && !await CloseRosemaryPlayerAsync(cancellation))
            return false;
        App.Logger.WriteLine(
            LOG_IDENT,
            "Rosemary and Roblox were ready in " + prepareClock.ElapsedMilliseconds + " ms"
        );
        if (App.Settings.Prop.ForceRobloxReinstall)
        {
            App.Settings.Prop.ForceRobloxReinstall = false;
            App.Settings.Save();
        }
        string robloxVersion = Voidstrap.Platform.Linux.LinuxRosemary.InstalledRobloxVersion(application) ?? "";
        App.Logger.WriteLine(
            LOG_IDENT,
            "Using macOS " + (player ? "Roblox " : "Roblox Studio ") + robloxVersion + " from " + roblox.Value
        );

        SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
        try
        {
            if (player)
            {
                App.FastFlags.RestoreAssetWarpPreloadFlags();
                try
                {
                    Directory.CreateDirectory(Voidstrap.Platform.Linux.LinuxRosemary.GuestRobloxRoot);
                    App.GlobalSettings.Load();
                    if (!File.Exists(App.GlobalSettings.FileLocation) && !App.GlobalSettings.Save())
                        App.Logger.WriteWarning(LOG_IDENT, "Roblox's global settings file could not be created");
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Roblox's global settings could not be prepared: " + ex.Message);
                }
            }
            App.FastFlags.Save();
            Voidstrap.Platform.MacOS.MacOSRobloxInstaller.WriteClientSettings(
                roblox.Value,
                bootstrapper.FastFlagsAllowedForThisLaunch() ? App.FastFlags.FileLocation : null
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "FastFlags could not be applied: " + ex.Message);
        }
        try
        {
            await bootstrapper.PrepareMacLaunchAsync(roblox.Value, robloxVersion, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Mods could not be applied: " + ex.Message);
        }

        launchTarget = await TakePortableServerAsync(player ? LaunchMode.Player : LaunchMode.Studio, launchTarget, cancellation);
        SetPortableLaunchStatus(Strings.Bootstrapper_Status_Starting);
        Dictionary<string, string> environment = new(Voidstrap.Utility.LinuxRuntimeChoice.RosemaryEnvironment(), StringComparer.Ordinal);
        if (player)
            await AddRosemaryReShadeAsync(environment, cancellation);
        IReadOnlyDictionary<string, string>? overlay = player ? Voidstrap.Integrations.Overlays.LinuxGameOverlay.PrepareLaunch() : null;
        if (overlay != null)
        {
            string? effectLayers = environment.GetValueOrDefault("VK_ADD_LAYER_PATH");
            foreach ((string name, string value) in overlay)
                environment[name] = value;
            if (!string.IsNullOrEmpty(effectLayers))
                environment["VK_ADD_LAYER_PATH"] += Path.PathSeparator + effectLayers;
        }
        bool residentStarted = false;
        try
        {
            ProcessStartInfo startInfo = Voidstrap.Platform.Linux.LinuxRosemary.CreateLaunch(
                runtime.Value,
                application,
                launchTarget,
                environment
            );
            Voidstrap.Platform.Linux.LinuxRosemary.CaptureErrors(startInfo);
            Process? started;
            try
            {
                started = Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                ShowPortableLaunchFailure(Strings.Dialog_PlayerError_FailedLaunch);
                return false;
            }
            if (started is not { } process)
            {
                ShowPortableLaunchFailure(Strings.Dialog_PlayerError_FailedLaunch);
                return false;
            }

            int processId = await ObserveRosemaryStartupAsync(process, application, cancellation);
            if (processId == 0)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Rosemary exited during startup with code " + process.ExitCode);
                ShowRosemaryFailure(Strings.Dialog_PlayerError_FailedLaunch);
                return false;
            }

            App.Logger.WriteLine(LOG_IDENT, "Rosemary accepted the Roblox launch request as process " + processId);
            ClosePortableLaunchDialog();
            if (overlay != null)
                Voidstrap.Integrations.Overlays.LinuxGameOverlay.Start();
            residentStarted = StartResidentWatcher(
                processId,
                player,
                rosemaryExit: processId == process.Id ? WaitForRosemaryExitAsync(process) : null
            );
            return residentStarted;
        }
        finally
        {
            if (!residentStarted && overlay != null)
                Voidstrap.Integrations.Overlays.LinuxGameOverlay.Stop();
        }
    }

    private static async Task<bool> CloseRosemaryPlayerAsync(CancellationToken cancellation)
    {
        const string LOG_IDENT = "LaunchHandler::CloseRosemaryPlayer";
        var application = Voidstrap.Platform.Linux.RosemaryApplication.Player;
        if (Voidstrap.Platform.Linux.LinuxRosemary.RunningProcessIds(application).Count == 0)
            return true;

        SetPortableLaunchStatus("Closing the current Roblox session");
        if (await Voidstrap.Platform.Linux.LinuxRosemary.CloseAsync(application, cancellation))
            return true;

        App.Logger.WriteWarning(LOG_IDENT, "The previous Rosemary session did not exit");
        ShowPortableLaunchFailure(Strings.Accounts_CloseRobloxFailed);
        return false;
    }

    private static async Task<int> ObserveRosemaryStartupAsync(
        Process process,
        Voidstrap.Platform.Linux.RosemaryApplication application,
        CancellationToken cancellation
    )
    {
        try
        {
            await Voidstrap.Platform.Linux.LinuxRosemary.WaitForStartupAsync(process, cancellation);
            if (!process.HasExited)
                return process.Id;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            throw;
        }
        return process.ExitCode == 0
            ? Voidstrap.Platform.Linux.LinuxRosemary.RunningProcessIds(application).FirstOrDefault()
            : 0;
    }

    private static async Task LaunchPortableRuntimeAsync(LaunchMode launchMode)
    {
        if (Interlocked.CompareExchange(ref _portableLaunchActive, 1, 0) != 0)
        {
            ShowPortableLaunchFailure("A Roblox launch is already in progress.", canRetry: false);
            return;
        }

        IDisposable? soberLaunchLease = null;
        bool restarting = false;
        bool stayResident = false;
        bool soberStartupStatusInstalled = false;
        bool mocktailStartupStatusInstalled = false;
        CancellationToken cancellation = CancellationToken.None;
        CancellationTokenRegistration cancelRequested = default;
        Bootstrapper? linuxBootstrapper = null;

        try
        {
            Voidstrap.Platform.IPlatformHost? host = Voidstrap.Utility.Platform.RuntimeHost;
            if (host == null)
            {
                ShowPortableLaunchFailure("Roblox runtime services are not available on this platform.");
                return;
            }

            if (Voidstrap.Utility.Platform.UsesLinuxHost || OperatingSystem.IsMacOS())
            {
                linuxBootstrapper = new(launchMode) { CancellationHandledByCaller = true };
                linuxBootstrapper.BeginLauncherUpdateSearch();
                cancellation = linuxBootstrapper.CancellationToken;
                cancelRequested = cancellation.Register(OnPortableLaunchCancelRequested);
                ShowPortableLaunchDialog(linuxBootstrapper);
            }

            if (host is Voidstrap.Platform.Linux.LinuxPlatformHost linuxHost)
            {
                if (launchMode == LaunchMode.Player && !await OfferInstalledRuntimeAsync(linuxHost, cancellation))
                {
                    ClosePortableLaunchDialog();
                    return;
                }
                linuxHost.SelectPlayerRuntime(
                    Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime,
                    App.Settings.Prop.MocktailExecutablePath
                );
            }

            Voidstrap.Platform.RuntimeKind runtimeKind =
                launchMode == LaunchMode.Player ? Voidstrap.Platform.RuntimeKind.Player : Voidstrap.Platform.RuntimeKind.Studio;
            bool rosemary = Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxRuntimeChoice.UsesRosemary(launchMode);
            bool mocktail = Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxRuntimeChoice.UsesMocktail(launchMode);
            bool sober = runtimeKind == Voidstrap.Platform.RuntimeKind.Player && !rosemary && !mocktail;
            if (Voidstrap.Utility.Platform.UsesLinuxHost && (sober || mocktail))
            {
                soberLaunchLease = mocktail
                    ? Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.TryAcquireLaunchLease()
                    : Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.TryAcquireLaunchLease();
                if (soberLaunchLease is null)
                {
                    string runtimeLabel = mocktail ? "Mocktail" : "Sober";
                    ShowPortableLaunchFailure("Another Voidstrap process is already starting " + runtimeLabel + ". Wait for that launch to finish.");
                    return;
                }
            }
            string launchTarget = App.LaunchSettings.RobloxLaunchArgs;
            if (string.IsNullOrWhiteSpace(launchTarget))
            {
                launchTarget =
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player ? "roblox://experiences/start" : "roblox-studio://launch";
            }
            Voidstrap.Utility.LaunchHeadStart.Begin(launchMode, launchTarget);

            if (rosemary && linuxBootstrapper is not null)
            {
                if (await linuxBootstrapper.TryUpdateLauncherAsync())
                    return;
                cancellation.ThrowIfCancellationRequested();
                stayResident = await LaunchRosemaryAsync(linuxBootstrapper, runtimeKind, launchTarget, cancellation);
                return;
            }

            if (Voidstrap.Utility.Platform.UsesLinuxHost && linuxBootstrapper is not null)
            {
                Bootstrapper bootstrapper = linuxBootstrapper;
                if (await bootstrapper.TryUpdateLauncherAsync())
                {
                    return;
                }
                cancellation.ThrowIfCancellationRequested();
                if (mocktail)
                {
                    SetPortableLaunchStatus("Closing the current Roblox session");
                    await Voidstrap.Utility.LinuxSessionHandoff.RequestHandoffAsync(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if (
                        Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
                        && !await Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.TryCloseMocktailAsync(cancellation)
                    )
                    {
                        cancellation.ThrowIfCancellationRequested();
                        ShowPortableLaunchFailure("The current Mocktail session could not be closed. Close Mocktail and try joining again.");
                        return;
                    }
                }
                else if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
                {
                    SetPortableLaunchStatus("Closing the current Roblox session");
                    await Voidstrap.Utility.LinuxSessionHandoff.RequestHandoffAsync(cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.ForceX11Session =
                        Voidstrap.Integrations.Overlays.OverlaySettings.RequiresLinuxX11Session
                        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchPortableRuntime",
                        Voidstrap.Integrations.Overlays.OverlaySettings.DescribeLinuxSoberSession(
                            Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.ForceX11Session
                        )
                    );
                    Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.LauncherCommand =
                        await Voidstrap.Utility.SoberLauncherCommand.ResolveAsync(App.Settings.Prop.SoberLauncher, cancellation);
                    if (!await PrepareLinuxEffectLayersAsync(cancellation: cancellation))
                        return;
                    Voidstrap.Utility.LinuxNvidiaSettings.Choices nvidiaChoices = await PrepareLinuxNvidiaSettingsAsync();
                    cancellation.ThrowIfCancellationRequested();
                    SetPortableLaunchStatus("Closing the current Roblox session");
                    if (!await Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.TryCloseSoberAsync(cancellation))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        ShowPortableLaunchFailure("The current Sober session could not be closed. Close Sober and try joining again.");
                        return;
                    }
                    Voidstrap.Utility.LinuxNvidiaSettings.ApplyFrameRateLimit(nvidiaChoices);
                    try
                    {
                        SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
                        await bootstrapper.PrepareLinuxLaunchAsync(cancellation);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::LaunchPortableRuntime",
                            "Linux modifications could not be prepared: " + ex.Message
                        );
                    }
                }
                else
                {
                    try
                    {
                        SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
                        await bootstrapper.PrepareLinuxStudioLaunchAsync(cancellation);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::LaunchPortableRuntime",
                            "Studio modifications could not be prepared: " + ex.Message
                        );
                    }
                }

                Voidstrap.Platform.IRobloxRuntimeProvider provider =
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player ? host.PlayerRuntime : host.StudioRuntime;
                SetPortableLaunchStatus(Strings.Bootstrapper_Status_Connecting);
                Voidstrap.Platform.RuntimeInstallation installation = await provider.FindInstallationAsync(cancellation);
                if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player && mocktail)
                {
                    installation = await Bootstrapper.EnsureMocktailReadyAsync(
                        provider,
                        installation,
                        host,
                        SetPortableLaunchStatus,
                        cancellation
                    );
                }
                else if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
                {
                    installation = await Bootstrapper.EnsureSoberInstalledAsync(
                        provider,
                        installation,
                        host,
                        SetPortableLaunchStatus,
                        cancellation
                    );
                }
                else if (runtimeKind == Voidstrap.Platform.RuntimeKind.Studio)
                {
                    installation = await Bootstrapper.EnsureVinegarInstalledAsync(
                        provider,
                        installation,
                        host,
                        SetPortableLaunchStatus,
                        cancellation
                    );
                }
                cancellation.ThrowIfCancellationRequested();
                if (!installation.Capability.IsAvailable)
                {
                    ShowPortableLaunchFailure(
                        string.IsNullOrWhiteSpace(installation.Capability.Reason)
                            ? Strings.Dialog_PlayerError_FailedLaunch
                            : installation.Capability.Reason
                    );
                    return;
                }

                bool usesFlatpakRuntime =
                    (runtimeKind == Voidstrap.Platform.RuntimeKind.Player && !mocktail)
                    || (mocktail && string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal))
                    || (runtimeKind == Voidstrap.Platform.RuntimeKind.Studio && string.Equals(installation.Provider, "Vinegar Flatpak", StringComparison.Ordinal));
                if (usesFlatpakRuntime)
                {
                    await Voidstrap.Platform.Linux.LinuxFlatpakNvidiaDriver.EnsureInstalledAsync(
                        host.Processes,
                        SetPortableLaunchStatus,
                        message => App.Logger.WriteLine("LaunchHandler::FlatpakNvidiaDriver", message),
                        cancellation
                    );
                    cancellation.ThrowIfCancellationRequested();
                }

                if (mocktail)
                {
                    bool mocktailFlatpak = string.Equals(installation.Provider, "Mocktail (Flatpak)", StringComparison.Ordinal);
                    Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ForceX11Session =
                        Voidstrap.Integrations.Overlays.OverlaySettings.RequiresLinuxX11Session
                        && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"));
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchPortableRuntime",
                        Voidstrap.Integrations.Overlays.OverlaySettings.DescribeLinuxSoberSession(
                            Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ForceX11Session
                        )
                    );
                    Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.LauncherCommand =
                        await Voidstrap.Utility.SoberLauncherCommand.ResolveAsync(
                            App.Settings.Prop.SoberLauncher,
                            mocktailFlatpak,
                            mocktailFlatpak ? Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ApplicationId : null,
                            cancellation
                        );
                    if (!await PrepareLinuxEffectLayersAsync(forMocktail: true, flatpak: mocktailFlatpak, cancellation: cancellation))
                        return;
                    cancellation.ThrowIfCancellationRequested();
                    Voidstrap.Utility.LinuxNvidiaSettings.Choices mocktailNvidiaChoices = await PrepareLinuxNvidiaSettingsAsync(
                        forMocktail: true,
                        flatpak: mocktailFlatpak
                    );
                    cancellation.ThrowIfCancellationRequested();
                    Voidstrap.Utility.LinuxNvidiaSettings.ApplyFrameRateLimit(mocktailNvidiaChoices);
                    try
                    {
                        SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
                        await bootstrapper.PrepareLinuxLaunchAsync(cancellation);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::LaunchPortableRuntime",
                            "Linux modifications could not be prepared: " + ex.Message
                        );
                    }
                    try
                    {
                        await Voidstrap.Utility.MocktailConfiguration.PrepareLaunchAsync(mocktailFlatpak, cancellation);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteWarning(
                            "LaunchHandler::LaunchPortableRuntime",
                            "Mocktail settings could not be prepared: " + ex.Message
                        );
                    }
                }

                if (
                    !mocktail
                    &&
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player
                    && !await Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.IsRobloxPackageInstalledAsync(cancellation)
                )
                {
                    SetPortableLaunchStatus("Downloading Sober");
                    App.Logger.WriteLine(
                        "LaunchHandler::FirstRun",
                        "Roblox is not downloaded yet, fetching it before applying settings and mods"
                    );

                    bool downloaded = await Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.TryDownloadRobloxPackageAsync(
                        cancellation,
                        SetPortableLaunchStatus,
                        ClosePortableLaunchDialog
                    );

                    App.Logger.Write(
                        downloaded ? LogSeverity.Info : LogSeverity.Warning,
                        "LaunchHandler::FirstRun",
                        downloaded
                            ? "Roblox downloaded, settings and mods will apply on this launch"
                            : "Roblox did not finish downloading in Sober"
                    );
                    cancellation.ThrowIfCancellationRequested();
                    if (!downloaded)
                    {
                        ShowPortableLaunchFailure(
                            "Sober has not finished downloading Roblox yet. Finish the setup in the Sober window, then launch again."
                        );
                        return;
                    }
                }

                if (
                    !mocktail
                    &&
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player
                    && await Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.NeedsSandboxRefreshAsync(cancellation)
                )
                {
                    if (App.LaunchSettings.SoberRefreshFlag.Active)
                    {
                        ShowPortableLaunchFailure(
                            "Sober's folder is unavailable in this Flatpak session. Check Sober filesystem permissions and restart Voidstrap."
                        );
                        return;
                    }
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchPortableRuntime",
                        "Refreshing Flatpak filesystem access after Sober installation"
                    );
                    ClosePortableLaunchDialog();
                    soberLaunchLease?.Dispose();
                    soberLaunchLease = null;
                    launchTarget = await TakePortableServerAsync(launchMode, launchTarget, cancellation);
                    List<string> resumeArguments = ["-soberrefresh", "-player", launchTarget];
                    if (App.LaunchSettings.QuietFlag.Active)
                        resumeArguments.Add("-quiet");
                    if (!(restarting = App.RestartApplication(resumeArguments, closeRuntime: false)))
                        ShowPortableLaunchFailure("Voidstrap could not refresh access to Sober. Close Voidstrap and launch it again.");
                    return;
                }

                if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player && !File.Exists(App.GlobalSettings.FileLocation))
                {
                    App.GlobalSettings.Load();
                    if (!App.GlobalSettings.Save())
                    {
                        ShowPortableLaunchFailure(
                            "Roblox's settings file could not be created. Check write access to the runtime data folder."
                        );
                        return;
                    }
                }

                if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
                    Bootstrapper.ReapplyFpsUnlocker();

                cancellation.ThrowIfCancellationRequested();
                SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
                Voidstrap.Platform.Linux.LinuxRuntimeConfiguration configuration =
                    Voidstrap.Platform.Linux.LinuxRuntimeConfiguration.CreateDefault(Paths.Mods, host.Processes);
                Task<Voidstrap.Platform.OperationResult> prepareConfiguration() => configuration.PrepareAsync(
                    installation,
                    Voidstrap.Utility.SoberConfigurationMapper.CreatePlayerOptions(App.Settings.Prop, bootstrapper.PreparedLinuxControllerTextures, bootstrapper.FindLinuxTextureSwapsAsync),
                    Voidstrap.Utility.VinegarConfigurationMapper.CreateStudioOptions(App.Settings.Prop, bootstrapper.FindLinuxTextureSwapsAsync),
                    cancellation
                );
                Voidstrap.Platform.OperationResult prepared = await prepareConfiguration();
                if (
                    configuration.DamagedConfigurationFile is { } damagedFile
                    && Frontend.ShowMessageBox(
                        prepared.Failure?.Message + "\n\n" + damagedFile + "\n\n" + Strings.Ui_LinuxLaunch_OriginalKept,
                        MessageBoxImage.Warning,
                        Strings.Common_Reset,
                        "",
                        Strings.Common_Cancel
                    ) == MessageBoxResult.Yes
                )
                {
                    prepared = configuration.ResetDamagedConfiguration();
                    if (prepared.Succeeded)
                        prepared = await prepareConfiguration();
                }
                if (configuration.RetainedConfigurationFile is { } retainedFile)
                {
                    App.Logger.WriteWarning("LaunchHandler::LaunchPortableRuntime", "The damaged runtime configuration was replaced, the original is kept as " + retainedFile);
                    Voidstrap.Utility.AppNotifications.RecordInfo("runtime:recovery", Strings.Notifications_Recovery, retainedFile);
                }
                if (!prepared.Succeeded)
                {
                    ShowPortableLaunchFailure(prepared.Failure?.Message ?? "Linux runtime preparation failed.");
                    return;
                }
                if (configuration.AssetWarning is { } assetWarning)
                    App.Logger.WriteLine("LaunchHandler::LaunchPortableRuntime", assetWarning);

                if (configuration.AddedAssets.Count > 0)
                {
                    App.Logger.WriteLine(
                        "LaunchHandler::LaunchPortableRuntime",
                        configuration.AddedAssets.Count
                            + " mod files were added to the Roblox package: "
                            + string.Join(", ", configuration.AddedAssets.Take(20))
                    );
                }

                ReportSkippedAssets(configuration);
                if (configuration.ConflictingAssets.Count > 0)
                {
                    App.Logger.WriteWarning(
                        "LaunchHandler::LaunchPortableRuntime",
                        configuration.ConflictingAssets.Count
                            + " mod files were skipped because an overlay path already exists: "
                            + string.Join(", ", configuration.ConflictingAssets.Take(20))
                    );
                }
            }

            if (OperatingSystem.IsMacOS() && linuxBootstrapper is not null && await linuxBootstrapper.TryUpdateLauncherAsync())
                return;

            if (OperatingSystem.IsMacOS() && linuxBootstrapper is not null)
            {
                Voidstrap.Platform.IRobloxRuntimeProvider provider =
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player ? host.PlayerRuntime : host.StudioRuntime;
                Voidstrap.Platform.RuntimeInstallation installation = await provider.FindInstallationAsync(cancellation);
                Voidstrap.Platform.MacOS.MacOSRobloxInstaller installer = new(host.Processes);
                Voidstrap.Platform.MacOS.MacInstallOptions installOptions = new(
                    DownloadConfiguration.NormalizeSegments(App.Settings.Prop.MaxDownloadSegments),
                    DownloadConfiguration.NormalizeBuffer(App.Settings.Prop.DownloadBufferKb) * 1024,
                    App.Settings.Prop.PreferredMirror,
                    App.Settings.Prop.IsChannelEnabled ? App.Settings.Prop.Channel : null,
                    App.Settings.Prop.ForceRobloxReinstall
                );
                Voidstrap.Platform.OperationResult<string> ensured = await installer.EnsureLatestAsync(
                    runtimeKind,
                    installation.Location,
                    SetPortableLaunchStatus,
                    installOptions,
                    cancellation
                );
                cancellation.ThrowIfCancellationRequested();
                if (!ensured.Succeeded || ensured.Value is null)
                {
                    ShowPortableLaunchFailure(ensured.Failure?.Message ?? "Roblox could not be installed.");
                    return;
                }
                if (App.Settings.Prop.ForceRobloxReinstall)
                {
                    App.Settings.Prop.ForceRobloxReinstall = false;
                    App.Settings.Save();
                }
                App.Logger.WriteLine("LaunchHandler::LaunchPortableRuntime", "Using " + ensured.Value);
                if (App.LaunchSettings.NoLaunchFlag.Active)
                {
                    App.Terminate();
                    return;
                }

                SetPortableLaunchStatus(Strings.Bootstrapper_Status_Configuring);
                try
                {
                    if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
                    {
                        App.FastFlags.RestoreAssetWarpPreloadFlags();
                        if (!File.Exists(App.GlobalSettings.FileLocation))
                        {
                            App.GlobalSettings.Load();
                            if (!App.GlobalSettings.Save())
                                App.Logger.WriteWarning(
                                    "LaunchHandler::LaunchPortableRuntime",
                                    "Roblox's global settings file could not be created"
                                );
                        }
                    }
                    App.FastFlags.Save();
                    Voidstrap.Platform.MacOS.MacOSRobloxInstaller.WriteClientSettings(
                        ensured.Value,
                        linuxBootstrapper.FastFlagsAllowedForThisLaunch() ? App.FastFlags.FileLocation : null
                    );
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning("LaunchHandler::LaunchPortableRuntime", "FastFlags could not be applied: " + ex.Message);
                }
                try
                {
                    string robloxVersion = await installer.ReadBundleVersionAsync(ensured.Value, cancellation) ?? "";
                    await linuxBootstrapper.PrepareMacLaunchAsync(ensured.Value, robloxVersion, cancellation);
                    if (runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
                        Voidstrap.Utility.MacRobloxIcon.Restore(ensured.Value);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning("LaunchHandler::LaunchPortableRuntime", "Mods could not be applied: " + ex.Message);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            SetPortableLaunchStatus(Strings.Bootstrapper_Status_Starting);
            if (Voidstrap.Utility.Platform.UsesLinuxHost && sober)
            {
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartupStatus = message =>
                {
                    App.Logger.WriteLine("LaunchHandler::SoberStartup", message);
                    SetPortableLaunchStatus(message);
                };
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartupLog = message =>
                    App.Logger.WriteLine("LaunchHandler::SoberStartup", message);
                soberStartupStatusInstalled = true;
            }
            else if (Voidstrap.Utility.Platform.UsesLinuxHost && mocktail)
            {
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartupStatus = message =>
                {
                    App.Logger.WriteLine("LaunchHandler::MocktailStartup", message);
                    SetPortableLaunchStatus(message);
                };
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartupLog = message =>
                    App.Logger.WriteLine("LaunchHandler::MocktailStartup", message);
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.UpdateStarted = ClosePortableLaunchDialog;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.RetryAfterTimeout = OfferMocktailRetry;
                mocktailStartupStatusInstalled = true;
                Voidstrap.Utility.MocktailPerformanceEngine.BeginPowerBoostSession();
            }
            if (Voidstrap.Utility.Platform.UsesLinuxHost && runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
            {
                Voidstrap.Platform.Linux.LinuxX11CompositorController.BeginSession(
                    (Voidstrap.Platform.Linux.LinuxX11CompositorMode)Math.Clamp(App.Settings.Prop.LinuxX11CompositorMode, 0, 2),
                    message => App.Logger.WriteLine("LinuxX11Compositor", message)
                );
            }
            if (OperatingSystem.IsMacOS() && runtimeKind == Voidstrap.Platform.RuntimeKind.Player)
            {
                Voidstrap.Utility.MacRobloxProcesses.CloseIdleMenuBarHelpers();
                await PrestartMacVirtualDisplayAsync(cancellation);
            }
            launchTarget = await TakePortableServerAsync(launchMode, launchTarget, cancellation);
            if (Voidstrap.Utility.Platform.UsesLinuxHost && (sober || mocktail))
                App.Logger.WriteLine(
                    "LaunchHandler::LaunchPortableRuntime",
                    Voidstrap.Platform.Linux.SoberLaunchLink.Describe(App.LaunchSettings.RobloxLaunchArgs.Length > 0 ? launchTarget : null)
                );
            DateTime launchRequestedUtc = DateTime.UtcNow;
            Voidstrap.Core.RuntimeLaunchCoordinator coordinator = new(host.PlayerRuntime, host.StudioRuntime);
            using CancellationTokenSource launchFinished = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            Task<string?> followedLog =
                Voidstrap.Utility.Platform.UsesLinuxHost
                && (sober || mocktail)
                && Voidstrap.Integrations.Overlays.OverlaySettings.HomepageBackgroundEnabled
                    ? Voidstrap.Integrations.ActivityWatcher.FollowLaunchAsync(
                        Voidstrap.Integrations.LaunchInterceptor.IsGameJoin(launchTarget),
                        launchFinished.Token
                    )
                    : Task.FromResult<string?>(null);
            Voidstrap.Platform.OperationResult<Voidstrap.Platform.LaunchSession> result;
            try
            {
                result = await coordinator.LaunchAsync(runtimeKind, launchTarget, cancellation);
            }
            finally
            {
                await launchFinished.CancelAsync();
            }
            if (!result.Succeeded || result.Value == null)
            {
                string failure = result.Failure?.Message ?? "The Roblox runtime did not accept the launch request.";
                ShowPortableLaunchFailure(
                    result.Failure?.Code == "MocktailStartupFailed" ? Strings.Dialog_PlayerError_FailedLaunch + "\n\n" + failure : failure
                );
                return;
            }

            App.Logger.WriteLine("LaunchHandler::LaunchPortableRuntime", result.Value.Provider + " accepted the Roblox launch request");
            ClosePortableLaunchDialog();
            if (
                Voidstrap.Utility.Platform.UsesLinuxHost
                && StartResidentWatcher(
                    result.Value.ProcessId,
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player,
                    sober || mocktail,
                    result.Value.ProcessCompletion,
                    mocktail,
                    logFile: await followedLog
                )
            )
            {
                stayResident = true;
            }
            else if (
                OperatingSystem.IsMacOS()
                && !(
                    runtimeKind == Voidstrap.Platform.RuntimeKind.Player
                    && App.Settings.Prop.LaunchWithoutVoidstrap
                    && !App.LaunchSettings.TestModeFlag.Active
                )
            )
            {
                bool player = runtimeKind == Voidstrap.Platform.RuntimeKind.Player;
                int runtimeId = await WaitForMacProcessAsync(
                    player ? Voidstrap.Utility.Platform.RobloxPlayerProcessName : Voidstrap.Utility.Platform.RobloxStudioProcessName,
                    launchRequestedUtc,
                    cancellation
                );
                if (runtimeId > 0 && (player ? StartResidentWatcher(runtimeId, true) : StartStudioResident(runtimeId)))
                    stayResident = true;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            App.Logger.WriteLine("LaunchHandler::LaunchPortableRuntime", "The launch was cancelled");
            ClosePortableLaunchDialog();
        }
        catch (Exception ex)
        {
            ShowPortableLaunchFailure("Roblox could not start: " + ex.Message);
        }
        finally
        {
            if (soberStartupStatusInstalled)
            {
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartupStatus = null;
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartupLog = null;
            }
            if (mocktailStartupStatusInstalled)
            {
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartupStatus = null;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartupLog = null;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.UpdateStarted = null;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.RetryAfterTimeout = null;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.RebuildModAssets = null;
            }
            Voidstrap.Utility.MacVirtualDisplaySession.TakePrestarted()?.Dispose();
            cancelRequested.Dispose();
            soberLaunchLease?.Dispose();
            Interlocked.Exchange(ref _portableLaunchActive, 0);
            Task rememberingUpdate = linuxBootstrapper?.RememberFoundUpdateAsync() ?? Task.CompletedTask;
            if (!stayResident && !restarting)
            {
                if (Voidstrap.Utility.Platform.UsesLinuxHost)
                {
                    Voidstrap.Utility.MocktailPerformanceEngine.EndPowerBoostSession();
                    Voidstrap.Platform.Linux.LinuxX11CompositorController.EndSession(
                        message => App.Logger.WriteLine("LinuxX11Compositor", message)
                    );
                }
                if (!TryRestartPortableLaunch(launchMode))
                {
                    await rememberingUpdate;
                    PortableSessionEnded.TrySetResult(true);
                    App.SoftTerminate();
                }
            }
        }
    }

    private static async Task<string> TakePortableServerAsync(LaunchMode launchMode, string launchTarget, CancellationToken cancellation)
    {
        Task<string> search = Voidstrap.Utility.LaunchHeadStart.TakeServerAsync(launchMode, launchTarget);
        if (!search.IsCompleted && Voidstrap.Utility.Platform.UsesLinuxHost)
            await ShowPortableServerSearchAsync(launchTarget, search, cancellation);
        string rewritten = await search.WaitAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (!string.Equals(rewritten, launchTarget, StringComparison.Ordinal))
            App.LaunchSettings.RobloxLaunchArgs = rewritten;
        return rewritten;
    }

    private static async Task ShowPortableServerSearchAsync(string launchTarget, Task search, CancellationToken cancellation)
    {
        const string LOG_IDENT = "LaunchHandler::ShowPortableServerSearchAsync";

        string? game = null;

        void Show()
        {
            string details = VoidstrapMatchmaker.LaunchSearch is { } state ? "\n" + LaunchServerStatus.Describe(state) : "";
            SetPortableLaunchStatus(LaunchServerStatus.Joining(Volatile.Read(ref game)) + details);
        }

        async Task FindGameNameAsync()
        {
            try
            {
                long placeId = LaunchInterceptor.ExtractPlaceId(launchTarget);
                string? name = placeId > 0 ? (await Bootstrapper.FindGameAsync(placeId, cancellation).ConfigureAwait(false))?.Data?.Name?.Trim() : null;
                if (string.IsNullOrEmpty(name) || search.IsCompleted)
                    return;
                Volatile.Write(ref game, name);
                Show();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The name of the game could not be loaded: " + ex.Message);
            }
        }

        VoidstrapMatchmaker.LaunchSearchChanged += Show;
        try
        {
            Show();
            _ = Task.Run(FindGameNameAsync, CancellationToken.None);
            await search.WaitAsync(cancellation);
            Show();
        }
        finally
        {
            VoidstrapMatchmaker.LaunchSearchChanged -= Show;
        }
    }

    private static async Task PrestartMacVirtualDisplayAsync(CancellationToken cancellation)
    {
        if (!Voidstrap.Utility.MacVirtualDisplaySession.Enabled)
            return;
        Bootstrapper.ReapplyFpsUnlocker();
        SetPortableLaunchStatus(Strings.Bootstrapper_Status_StartingVirtualDisplay);
        Voidstrap.Utility.MacVirtualDisplaySession session = new();
        Voidstrap.Utility.MacVirtualDisplaySession.Prestart(session);
        session.Start();
        Stopwatch waited = Stopwatch.StartNew();
        bool ready = await session.WaitUntilReadyAsync(TimeSpan.FromSeconds(12), cancellation);
        App.Logger.Write(
            ready ? LogSeverity.Info : LogSeverity.Warning,
            "LaunchHandler::PrestartMacVirtualDisplayAsync",
            (ready ? "The virtual display was ready" : "The virtual display did not start")
                + " after "
                + waited.ElapsedMilliseconds
                + " ms, launching Roblox"
        );
    }

    private static IBootstrapperDialog? _portableDialog;
    private static PortableDownloadStatus? _portableDownloadStatus;

    private sealed class PortableDownloadStatus : Animatable, IDisposable
    {
        private static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
            "Message",
            typeof(string),
            typeof(PortableDownloadStatus),
            new PropertyMetadata(string.Empty, OnMessageChanged)
        );

        private IBootstrapperDialog? _dialog;

        public PortableDownloadStatus(IBootstrapperDialog dialog, string prefix = "Downloading Sober")
        {
            _dialog = dialog;
            StringAnimationUsingKeyFrames animation = new()
            {
                Duration = TimeSpan.FromMilliseconds(1500),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            animation.KeyFrames.Add(new DiscreteStringKeyFrame(prefix + ".", KeyTime.FromTimeSpan(TimeSpan.Zero)));
            animation.KeyFrames.Add(
                new DiscreteStringKeyFrame(prefix + "..", KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500)))
            );
            animation.KeyFrames.Add(
                new DiscreteStringKeyFrame(prefix + "...", KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000)))
            );
            dialog.Message = prefix + ".";
            BeginAnimation(MessageProperty, animation);
        }

        private PortableDownloadStatus() { }

        protected override Freezable CreateInstanceCore() => new PortableDownloadStatus();

        private static void OnMessageChanged(DependencyObject owner, DependencyPropertyChangedEventArgs args)
        {
            if (((PortableDownloadStatus)owner)._dialog is { } dialog)
                dialog.Message = (string)args.NewValue;
        }

        public void Dispose()
        {
            _dialog = null;
            BeginAnimation(MessageProperty, null);
        }
    }

    private static readonly char[] anyOf = new[] { '/', '?', '#', '&' };

    private static void OnPortableLaunchCancelRequested()
    {
        SetPortableLaunchStatus("Cancelling");
    }

    private static void ShowMacLauncherTitle(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window)
            return;
        window.Loaded -= ShowMacLauncherTitle;
        Wpf.Ui.Controls.TitleBar? titleBar = FindTitleBar(window);
        if (titleBar is not null && string.IsNullOrEmpty(titleBar.Title))
            titleBar.Title = window.Title;
    }

    private static Wpf.Ui.Controls.TitleBar? FindTitleBar(DependencyObject parent)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is Wpf.Ui.Controls.TitleBar titleBar)
                return titleBar;
            if (FindTitleBar(child) is { } nested)
                return nested;
        }
        return null;
    }

    private static void ShowPortableLaunchDialog(Bootstrapper bootstrapper)
    {
        if (App.LaunchSettings.QuietFlag.Active)
        {
            return;
        }

        Application? application = Application.Current;
        if (application is null)
        {
            return;
        }

        void show()
        {
            try
            {
                IBootstrapperDialog dialog = App.Settings.Prop.BootstrapperStyle.GetNew();
                dialog.Bootstrapper = bootstrapper;
                bootstrapper.Dialog = dialog;
                dialog.CancelEnabled = true;
                dialog.Message = FormatLaunchStatus(Strings.Bootstrapper_Status_Starting);
                _portableDialog = dialog;
                if (dialog is Window window)
                {
                    if (OperatingSystem.IsMacOS())
                        window.Loaded += ShowMacLauncherTitle;
                    window.Show();
                }
                else
                {
                    dialog.ShowBootstrapper();
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("LaunchHandler::ShowPortableLaunchDialog", "The launch dialog could not be shown: " + ex.Message);
            }
        }

        try
        {
            if (application.Dispatcher.CheckAccess())
            {
                show();
            }
            else
            {
                application.Dispatcher.BeginInvoke(show);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::ShowPortableLaunchDialog", "The launch dialog could not be reached: " + ex.Message);
        }
    }

    private static async Task EnsureReShadeShadersAsync(CancellationToken cancellation)
    {
        if (!Voidstrap.Integrations.RiShade.LinuxReShade.ShouldApply)
            return;
        Voidstrap.Integrations.RiShade.LinuxReShade.RepairShaders();
        if (!Voidstrap.Integrations.RiShade.LinuxReShade.ShadersInstalled || !Voidstrap.Integrations.RiShade.LinuxReShade.CompatibilityChecked)
        {
            if (!Voidstrap.Integrations.RiShade.LinuxReShade.ShadersInstalled)
                SetPortableLaunchStatus(Strings.Ui_ReShade_Linux_Downloading);
            await Voidstrap.Integrations.RiShade.LinuxReShade.EnsureShadersAsync(cancellationToken: cancellation);
        }
        if (Voidstrap.Integrations.RiShade.LinuxReShade.MissingEffects() is { Count: > 0 } missingEffects)
        {
            string missingText = Strings.FlagSearch_NotFound + ": " + string.Join(", ", missingEffects);
            App.Logger.WriteWarning("LaunchHandler::EnsureReShadeShaders", "ReShade effects missing: " + string.Join(", ", missingEffects));
            Voidstrap.Utility.AppNotifications.RecordInfo("reshade:missing", "ReShade", missingText);
        }
    }

    private static async Task AddRosemaryReShadeAsync(Dictionary<string, string> environment, CancellationToken cancellation)
    {
        const string LOG_IDENT = "LaunchHandler::AddRosemaryReShade";
        if (!Voidstrap.Integrations.RiShade.LinuxReShade.ShouldApply)
            return;
        try
        {
            await EnsureReShadeShadersAsync(cancellation);
            SetPortableLaunchStatus(Strings.Bootstrapper_Status_Starting);
            Voidstrap.Platform.Linux.LinuxEffectOptions options = Voidstrap.Utility.LinuxEffectMapper.CreateOptions();
            if (!options.WantsOverlay)
            {
                App.Logger.WriteWarning(LOG_IDENT, "ReShade is on but its Vulkan layer is not available, launching without it");
                return;
            }
            Voidstrap.Platform.OperationResult written = Voidstrap.Platform.Linux.LinuxEffectLayers.WriteConfiguration(options);
            if (!written.Succeeded)
            {
                App.Logger.WriteWarning(LOG_IDENT, written.Failure?.Message ?? "The effect configuration could not be written");
                return;
            }
            foreach ((string name, string value) in Voidstrap.Platform.Linux.LinuxEffectLayers.BuildNativeLaunchEnvironment(options))
            {
                if (name != "SDL_VIDEODRIVER")
                    environment[name] = value;
                else if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
                    environment["SDL_VIDEO_DRIVER"] = value;
            }
            App.Logger.WriteLine(
                LOG_IDENT,
                "ReShade effects: " + (options.ReShadeEffects?.Count ?? 0) + ", depth capture " + (options.DepthCapture ? "on" : "off")
            );
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "ReShade could not be prepared: " + ex.Message);
        }
    }

    private static async Task<bool> PrepareLinuxEffectLayersAsync(bool forMocktail = false, bool flatpak = true, CancellationToken cancellation = default)
    {
        string? flatpakAppId = forMocktail && flatpak ? Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ApplicationId : null;
        try
        {
            Voidstrap.Platform.Linux.LinuxEffectLayers.RefreshState();
            await EnsureReShadeShadersAsync(cancellation);
            Voidstrap.Platform.Linux.LinuxEffectOptions options = Voidstrap.Utility.LinuxEffectMapper.CreateOptions();
            if (App.Settings.Prop.LinuxReShadeEnabled)
                App.Logger.WriteLine(
                    "LaunchHandler::PrepareLinuxEffectLayers",
                    Voidstrap.Integrations.RiShade.LinuxReShade.BlockedByRiShade
                        ? "ReShade is skipped because RiShade is on, they cannot run together"
                        : "ReShade effects: " + (options.ReShadeEffects?.Count ?? 0) + ", depth capture " + (App.Settings.Prop.LinuxReShadeDepth ? "on" : "off")
                            + ", in-game menu " + (string.IsNullOrWhiteSpace(options.OverlayLayerDirectory) ? "unavailable" : "on Home")
                );
            App.Logger.WriteLine(
                "LaunchHandler::PrepareLinuxEffectLayers",
                "RiShade state: RiShadeEnabled=" + App.Settings.Prop.RiShadeEnabled
                    + ", Sky=" + (App.Settings.Prop.RiShadeSky ?? "")
                    + ", Shaders=" + Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.BuildShaderSpec()
            );
            Dictionary<string, string>? elixirEnv = Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.BuildEnvironment(forMocktail, flatpak);
            if (!options.Enabled)
            {
                if (forMocktail)
                {
                    if (!flatpak)
                    {
                        Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments = [];
                        Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment =
                            elixirEnv ?? new Dictionary<string, string>();
                    }
                    else
                    {
                        Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments =
                            elixirEnv is null
                                ? []
                                : Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.BuildFlatpakArguments(elixirEnv);
                        Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment = new Dictionary<string, string>();
                    }
                }
                else
                {
                    Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.EffectLayerArguments =
                        elixirEnv is null
                            ? []
                            : Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.BuildFlatpakArguments(elixirEnv);
                }
                Voidstrap.Integrations.Overlays.OverlayHub.SetLinuxHomepageNativeShaderActive(false);
                return true;
            }

            if (flatpak)
            {
                if (!await EnsureEffectLayersInstalledAsync(options, flatpakAppId))
                    return false;
            }
            else if (FindMissingHostLayer(options) is { } missingLayer && !ConfirmLaunchWithoutEffects(string.Format(Strings.Ui_LinuxLaunch_LayerMissing, missingLayer)))
            {
                return false;
            }
            // The window renderer draws the homepage background in that case
            if (!forMocktail && options.WantsOverlay && !options.ReShade && !Voidstrap.Platform.Linux.LinuxEffectLayers.SoberAcceptsOverlay)
                options = options with { OverlayLayerDirectory = null, HomepageShader = null };

            Voidstrap.Platform.OperationResult written = Voidstrap.Platform.Linux.LinuxEffectLayers.WriteConfiguration(options);
            if (!written.Succeeded)
            {
                App.Logger.WriteWarning(
                    "LaunchHandler::PrepareLinuxEffectLayers",
                    written.Failure?.Message ?? "The effect configuration could not be written"
                );
                if (forMocktail)
                {
                    Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments = [];
                    Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment = new Dictionary<string, string>();
                }
                else
                {
                    Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.EffectLayerArguments = [];
                }
                return true;
            }

            if (forMocktail && !flatpak)
            {
                Dictionary<string, string> nativeEnv = Voidstrap.Platform.Linux.LinuxEffectLayers.BuildNativeLaunchEnvironment(options);
                if (elixirEnv is not null)
                {
                    foreach (KeyValuePair<string, string> pair in elixirEnv)
                        nativeEnv[pair.Key] = pair.Value;
                }
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments = [];
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment = nativeEnv;
                Voidstrap.Integrations.Overlays.OverlayHub.SetLinuxHomepageNativeShaderActive(
                    !string.IsNullOrWhiteSpace(options.HomepageShader)
                        && (nativeEnv.ContainsKey("ENABLE_VKBASALT") || nativeEnv.ContainsKey("VK_LOADER_LAYERS_ENABLE"))
                        && !nativeEnv.ContainsKey("DISABLE_VKBASALT")
                );
                if (forMocktail && nativeEnv.ContainsKey("DISABLE_VKBASALT"))
                    App.Logger.WriteLine("LaunchHandler::PrepareLinuxEffectLayers", "RiShade excludes vkBasalt from Vulkan because it crashed Mocktail on this system");
                App.Logger.WriteLine(
                    "LaunchHandler::PrepareLinuxEffectLayers",
                    nativeEnv.Count == 0
                        ? "Effects are enabled but the host Vulkan layers are not installed, launching without them"
                        : "Applying " + nativeEnv.Count + " host Vulkan layer variables for the enabled effects"
                );
                return true;
            }

            List<string> arguments = [.. Voidstrap.Platform.Linux.LinuxEffectLayers.BuildLaunchArguments(options, flatpakAppId)];
            if (elixirEnv?.ContainsKey("VK_LOADER_LAYERS_DISABLE") == true)
                arguments.RemoveAll(argument => argument.StartsWith("--env=ENABLE_VKBASALT=", StringComparison.Ordinal));
            if (elixirEnv is not null)
                arguments.AddRange(Voidstrap.Integrations.RiShade.LinuxRiShadeShaders.BuildFlatpakArguments(elixirEnv));
            if (forMocktail)
            {
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments = arguments;
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment = new Dictionary<string, string>();
            }
            else
            {
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.EffectLayerArguments = arguments;
            }
            Voidstrap.Integrations.Overlays.OverlayHub.SetLinuxHomepageNativeShaderActive(
                !string.IsNullOrWhiteSpace(options.HomepageShader)
                    && Voidstrap.Platform.Linux.LinuxEffectLayers.UsesShaderLayer(arguments)
                    && !arguments.Any(argument => argument.Contains("DISABLE_VKBASALT=1", StringComparison.Ordinal))
            );
            if (forMocktail && elixirEnv?.ContainsKey("DISABLE_VKBASALT") == true)
                App.Logger.WriteLine("LaunchHandler::PrepareLinuxEffectLayers", "RiShade excludes vkBasalt from Vulkan because it crashed Mocktail on this system");
            App.Logger.WriteLine(
                "LaunchHandler::PrepareLinuxEffectLayers",
                arguments.Count == 0
                    ? "Effects are enabled but the Vulkan layers are not installed, launching without them"
                    : "Applying " + arguments.Count + " Vulkan layer arguments for the enabled effects"
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::PrepareLinuxEffectLayers", "The effect layers could not be prepared: " + ex.Message);
            if (forMocktail)
            {
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.EffectLayerArguments = [];
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeEffectEnvironment = new Dictionary<string, string>();
            }
            else
            {
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.EffectLayerArguments = [];
            }
            Voidstrap.Integrations.Overlays.OverlayHub.SetLinuxHomepageNativeShaderActive(false);
        }
        return true;
    }

    private static async Task<Voidstrap.Utility.LinuxNvidiaSettings.Choices> PrepareLinuxNvidiaSettingsAsync(
        bool forMocktail = false,
        bool flatpak = true
    )
    {
        string? flatpakAppId = forMocktail && flatpak ? Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ApplicationId : null;
        if (forMocktail)
        {
            Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NvidiaArguments = [];
            Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeNvidiaEnvironment = new Dictionary<string, string>();
        }
        else
        {
            Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.NvidiaArguments = [];
        }
        try
        {
            Voidstrap.Utility.LinuxNvidiaSettings.Choices choices = Voidstrap.Utility.LinuxNvidiaSettings.Read();
            bool wantsOverlay = Voidstrap.Utility.LinuxNvidiaSettings.OverlayConfiguration(choices.Overlay) is not null;
            string overlayLayer = Voidstrap.Platform.Linux.LinuxEffectLayers.MangoHudLayerId;
            if (
                flatpak
                && wantsOverlay
                && !Voidstrap.Platform.Linux.LinuxEffectLayers.IsInstalled(overlayLayer, flatpakAppId)
                && Voidstrap.Utility.Platform.RuntimeHost is { } host
                && !App.LaunchSettings.QuietFlag.Active
            )
            {
                await PromptInstallEffectLayerAsync(
                    host,
                    overlayLayer,
                    "The NVIDIA benchmark overlay needs the MangoHud Vulkan layer. Install it now?",
                    flatpakAppId
                );
            }

            bool overlayInstalled =
                wantsOverlay
                && (
                    flatpak
                        ? Voidstrap.Platform.Linux.LinuxEffectLayers.IsInstalled(overlayLayer, flatpakAppId)
                        : Voidstrap.Platform.Linux.LinuxEffectLayers.IsHostVulkanLayerInstalled(overlayLayer)
                );
            if (forMocktail && !flatpak)
            {
                Dictionary<string, string> nativeEnv = Voidstrap.Utility.LinuxNvidiaSettings.BuildNativeLaunchEnvironment(
                    choices,
                    overlayInstalled
                );
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NativeNvidiaEnvironment = nativeEnv;
                if (nativeEnv.Count > 0 || choices.FrameRateLimit > 0)
                {
                    App.Logger.WriteLine(
                        "LaunchHandler::PrepareLinuxNvidiaSettings",
                        "Applying the NVIDIA settings: " + nativeEnv.Count + " launch variables, frame rate limit " + choices.FrameRateLimit
                    );
                }
                return choices;
            }

            IReadOnlyList<string> arguments = Voidstrap.Utility.LinuxNvidiaSettings.BuildLaunchArguments(choices, overlayInstalled);
            if (forMocktail)
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.NvidiaArguments = arguments;
            else
                Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.NvidiaArguments = arguments;
            if (arguments.Count > 0 || choices.FrameRateLimit > 0)
            {
                App.Logger.WriteLine(
                    "LaunchHandler::PrepareLinuxNvidiaSettings",
                    "Applying the NVIDIA settings: " + arguments.Count + " launch arguments, frame rate limit " + choices.FrameRateLimit
                );
            }
            return choices;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::PrepareLinuxNvidiaSettings", "The NVIDIA settings could not be prepared: " + ex.Message);
            return Voidstrap.Utility.LinuxNvidiaSettings.Choices.None;
        }
    }

    private static async Task<bool> EnsureEffectLayersInstalledAsync(
        Voidstrap.Platform.Linux.LinuxEffectOptions options,
        string? flatpakAppId = null
    )
    {
        Voidstrap.Platform.IPlatformHost? host = Voidstrap.Utility.Platform.RuntimeHost;
        if (host is null || App.LaunchSettings.QuietFlag.Active)
        {
            return true;
        }

        bool shaderLayerMissing = options.WantsOverlay
            ? flatpakAppId is null && !options.ReShade && !Voidstrap.Platform.Linux.LinuxEffectLayers.SoberAcceptsOverlay
            : !Voidstrap.Platform.Linux.LinuxEffectLayers.IsInstalled(Voidstrap.Platform.Linux.LinuxEffectLayers.ShaderLayerId, flatpakAppId);
        if (options.WantsShaders && shaderLayerMissing)
        {
            bool proceed = await PromptInstallEffectLayerAsync(
                host,
                Voidstrap.Platform.Linux.LinuxEffectLayers.ShaderLayerId,
                "Shader effects and anti aliasing need the vkBasalt Vulkan layer. Install it now?",
                flatpakAppId
            );
            if (!proceed)
                return false;
        }

        if (
            options.FrameGenMultiplier > 1
            && !Voidstrap.Platform.Linux.LinuxEffectLayers.IsInstalled(Voidstrap.Platform.Linux.LinuxEffectLayers.FrameGenLayerId, flatpakAppId)
        )
        {
            return await PromptInstallEffectLayerAsync(
                host,
                Voidstrap.Platform.Linux.LinuxEffectLayers.FrameGenLayerId,
                "Frame generation needs the LSFG Vulkan layer. Install it now?",
                flatpakAppId
            );
        }
        return true;
    }

    private static string? FindMissingHostLayer(Voidstrap.Platform.Linux.LinuxEffectOptions options)
    {
        if (
            (options with { HomepageShader = null }).WantsShaders
            && !options.WantsOverlay
            && !Voidstrap.Platform.Linux.LinuxEffectLayers.IsHostVulkanLayerInstalled(Voidstrap.Platform.Linux.LinuxEffectLayers.ShaderLayerId)
        )
            return "vkBasalt";
        return
            options.FrameGenMultiplier > 1
            && !Voidstrap.Platform.Linux.LinuxEffectLayers.IsHostVulkanLayerInstalled(Voidstrap.Platform.Linux.LinuxEffectLayers.FrameGenLayerId)
            ? "LSFG"
            : null;
    }

    private static bool ConfirmLaunchWithoutEffects(string reason)
    {
        if (App.LaunchSettings.QuietFlag.Active)
            return true;
        return Frontend.ShowMessageBox(
                reason + "\n\n" + Strings.Ui_LinuxLaunch_WithoutEffects,
                MessageBoxImage.Warning,
                Strings.LaunchMenu_LaunchRoblox,
                "",
                Strings.Common_Cancel
            ) == MessageBoxResult.Yes;
    }

    private static async Task<bool> PromptInstallEffectLayerAsync(
        Voidstrap.Platform.IPlatformHost host,
        string layerId,
        string question,
        string? flatpakAppId = null
    )
    {
        MessageBoxResult answer = Frontend.ShowMessageBox(question, MessageBoxImage.Question, MessageBoxButton.YesNo);
        if (answer != MessageBoxResult.Yes)
        {
            App.Logger.WriteLine("LaunchHandler::PromptInstallEffectLayerAsync", "The user declined installing " + layerId);
            return true;
        }

        SetPortableLaunchStatus("Installing the effect layer, this can take a while");
        Voidstrap.Platform.OperationResult result = await Voidstrap.Platform.Linux.LinuxEffectLayers.InstallAsync(
            host.Processes,
            layerId,
            flatpakAppId,
            CancellationToken.None
        );
        App.Logger.Write(
            result.Succeeded ? LogSeverity.Info : LogSeverity.Warning,
            "LaunchHandler::PromptInstallEffectLayerAsync",
            result.Succeeded ? layerId + " installed" : (result.Failure?.Message ?? "The effect layer could not be installed")
        );
        return result.Succeeded
            || ConfirmLaunchWithoutEffects(
                "The "
                    + (
                        layerId == Voidstrap.Platform.Linux.LinuxEffectLayers.ShaderLayerId ? "vkBasalt"
                        : layerId == Voidstrap.Platform.Linux.LinuxEffectLayers.MangoHudLayerId ? "MangoHud"
                        : "LSFG"
                    )
                    + " effect layer could not be prepared.\n\n"
                    + (result.Failure?.Message ?? "The installation did not complete")
            );
    }

    private static string FormatLaunchStatus(string message)
    {
        return string.IsNullOrEmpty(message) || !message.Contains("{product}", StringComparison.Ordinal)
            ? message
            : message.Replace("{product}", "Roblox", StringComparison.Ordinal);
    }

    private static void SetPortableLaunchStatus(string message)
    {
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(new Action<string>(SetPortableLaunchStatus), message);
            return;
        }

        if (_portableDialog is not { } dialog)
        {
            return;
        }

        try
        {
            if (message is "Downloading Sober" or "Downloading Mocktail")
            {
                _portableDownloadStatus ??= new PortableDownloadStatus(dialog, message);
                return;
            }
            _portableDownloadStatus?.Dispose();
            _portableDownloadStatus = null;
            Bootstrapper.ShowStatus(dialog, FormatLaunchStatus(message), joining: message.Contains('\n'));
            int open = message.LastIndexOf('(');
            if (
                open >= 0
                && message.EndsWith("%)", StringComparison.Ordinal)
                && int.TryParse(message.AsSpan(open + 1, message.Length - open - 3), out int percent)
            )
            {
                dialog.ProgressStyle = System.Windows.Forms.ProgressBarStyle.Continuous;
                dialog.ProgressMaximum = 100;
                dialog.ProgressValue = Math.Clamp(percent, 0, 100);
            }
            else if (dialog.ProgressStyle != System.Windows.Forms.ProgressBarStyle.Marquee)
            {
                dialog.ProgressStyle = System.Windows.Forms.ProgressBarStyle.Marquee;
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::SetPortableLaunchStatus", "The launch dialog could not be updated: " + ex.Message);
        }
    }

    private static void ClosePortableLaunchDialog()
    {
        try
        {
            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(ClosePortableLaunchDialog, DispatcherPriority.Normal);
                return;
            }

            if (Interlocked.Exchange(ref _portableDialog, null) is not { } dialog)
            {
                return;
            }

            _portableDownloadStatus?.Dispose();
            _portableDownloadStatus = null;
            dialog.CloseBootstrapper();
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning("LaunchHandler::ClosePortableLaunchDialog", "The launch dialog could not be closed: " + ex.Message);
        }
    }

    private static bool _portableRetryRequested;

    private static bool TryRestartPortableLaunch(LaunchMode launchMode)
    {
        if (!_portableRetryRequested)
            return false;
        _portableRetryRequested = false;
        List<string> arguments = [launchMode == LaunchMode.Player ? "-player" : "-studio"];
        if (!string.IsNullOrWhiteSpace(App.LaunchSettings.RobloxLaunchArgs))
            arguments.Add(App.LaunchSettings.RobloxLaunchArgs);
        App.Logger.WriteLine("LaunchHandler::TryRestartPortableLaunch", "Trying the launch again");
        return App.RestartApplication(arguments, closeRuntime: false);
    }

    private static async Task<bool> OfferInstalledRuntimeAsync(Voidstrap.Platform.Linux.LinuxPlatformHost host, CancellationToken cancellation)
    {
        if (App.LaunchSettings.QuietFlag.Active || await Voidstrap.Utility.LinuxRuntimeChoice.FindInstalledAlternativeAsync(host, cancellation) is not { } runtime)
            return true;
        string selected = Voidstrap.Utility.LinuxRuntimeChoice.Label(Voidstrap.Utility.LinuxRuntimeChoice.PlayerRuntime);
        string alternative = Voidstrap.Utility.LinuxRuntimeChoice.Label(runtime);
        MessageBoxResult answer = Frontend.ShowMessageBox(
            string.Format(Strings.Ui_LinuxLaunch_RuntimeMissing, selected, alternative),
            MessageBoxImage.Question,
            string.Format(Strings.Ui_LinuxLaunch_UseRuntime, alternative),
            string.Format(Strings.Menu_InstallRuntime, selected),
            Strings.Common_Close
        );
        if (answer == MessageBoxResult.Yes)
            Voidstrap.Utility.LinuxRuntimeChoice.UseForThisLaunch(runtime);
        return answer is MessageBoxResult.Yes or MessageBoxResult.No;
    }

    private static bool OfferMocktailRetry(string? lastStep)
    {
        string message = Strings.Ui_LinuxLaunch_MocktailTimeout;
        if (!string.IsNullOrWhiteSpace(lastStep))
            message += "\n\n" + string.Format(Strings.Ui_LinuxLaunch_LastStep, lastStep);
        return Frontend.ShowMessageBox(message, MessageBoxImage.Warning, Strings.Ui_Session_TryAgain, "", Strings.Common_Close) == MessageBoxResult.Yes;
    }

    private static void ReportSkippedAssets(Voidstrap.Platform.Linux.LinuxRuntimeConfiguration configuration)
    {
        if (configuration.SkippedAssets.Count == 0)
            return;
        foreach (Voidstrap.Platform.Linux.LinuxSkippedAsset skipped in configuration.SkippedAssets.Take(50))
            App.Logger.WriteWarning("LaunchHandler::SkippedAssets", "Not applied: " + skipped);
        string names = string.Join(
            "\n",
            configuration.SkippedAssets.Take(5).Select(skipped =>
                skipped.RelativePath
                + " ("
                + (
                    skipped.UnsupportedExtension is { } extension
                        ? string.Format(Strings.Ui_LinuxLaunch_ModFileUnsupported, extension)
                        : Strings.Ui_LinuxLaunch_ModFileNotInRoblox
                )
                + ")"
            )
        );
        if (configuration.SkippedAssets.Count > 5)
            names += "\n+" + (configuration.SkippedAssets.Count - 5);
        Voidstrap.Utility.AppNotifications.RecordInfo("mods:skipped", Strings.Menu_Mods_Title, names);
    }

    private static void ShowPortableLaunchFailure(string message, bool canRetry = true)
    {
        bool keepDialogOpen = Voidstrap.Utility.Platform.UsesLinuxHost;
        if (!keepDialogOpen)
            ClosePortableLaunchDialog();
        App.Logger.WriteLine("LaunchHandler::ShowPortableLaunchFailure", message);
        void show()
        {
            try
            {
                if (keepDialogOpen && _portableDialog is { } failedDialog)
                {
                    failedDialog.Message = "Roblox could not start";
                    failedDialog.ProgressStyle = System.Windows.Forms.ProgressBarStyle.Continuous;
                    failedDialog.ProgressValue = 0;
                    failedDialog.TaskbarProgressState = System.Windows.Shell.TaskbarItemProgressState.Error;
                    failedDialog.CancelEnabled = false;
                }
                if (keepDialogOpen && canRetry)
                    _portableRetryRequested =
                        Frontend.ShowMessageBox(message, MessageBoxImage.Hand, Strings.Ui_Session_TryAgain, "", Strings.Common_Close)
                        == MessageBoxResult.Yes;
                else
                    Frontend.ShowMessageBox(message, MessageBoxImage.Hand);
            }
            finally
            {
                if (keepDialogOpen)
                    ClosePortableLaunchDialog();
            }
        }
        Application? application = Application.Current;
        if (application == null || application.Dispatcher.CheckAccess())
        {
            show();
            return;
        }

        application.Dispatcher.Invoke(show, DispatcherPriority.Normal);
    }

    private static bool AwaitsPlayerConfirmation(LaunchMode launchMode) =>
        launchMode == LaunchMode.Player && RobloxPlayerGuard.NeedsConfirmation();

    internal static Task ClosingOtherInstances { get; private set; } = Task.CompletedTask;

    internal static Task ClosingOtherLaunches { get; private set; } = Task.CompletedTask;

    internal static void BeginClosingOtherInstances(bool preserveSettings)
    {
        if (!ClosingOtherInstances.IsCompleted)
            return;
        TaskCompletionSource launchesClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ClosingOtherLaunches = launchesClosed.Task;
        ClosingOtherInstances = Task.Run(() =>
        {
            try
            {
                CloseOtherInstances(preserveSettings, launchesClosed: launchesClosed);
            }
            finally
            {
                launchesClosed.TrySetResult();
            }
        });
    }

    private static bool ShowsSettings(Process process)
    {
        try
        {
            return process.MainWindowTitle == Strings.Menu_Title;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    internal static void CloseOtherInstances(bool preserveSettings = false, bool closeSessions = false, TaskCompletionSource? launchesClosed = null)
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
        try
        {
            using InterProcessLock cleanupLock = new("LaunchCleanup", TimeSpan.FromSeconds(2));
            if (!cleanupLock.IsAcquired)
            {
                App.Logger.WriteLine(
                    "LaunchHandler::CloseOtherInstances",
                    "Another Voidstrap launch is already closing its peers, skipping"
                );
                return;
            }
            int processId = Environment.ProcessId;
            Process[] processesByName = [.. Process.GetProcessesByName("Voidstrap").OrderBy(ShowsSettings)];
            foreach (Process process in processesByName)
            {
                try
                {
                    if (process.Id == processId || process.MainWindowHandle == IntPtr.Zero)
                    {
                        continue;
                    }
                    if (ShowsSettings(process))
                    {
                        launchesClosed?.TrySetResult();
                        if (preserveSettings)
                            continue;
                    }
                    if (!closeSessions && Watcher.IsHostingSession(process.Id) && process.Responding)
                    {
                        App.Logger.WriteLine(
                            "LaunchHandler::CloseOtherInstances",
                            $"Leaving pid {process.Id} open, it ends by itself when its Roblox closes"
                        );
                        continue;
                    }

                    App.Logger.WriteLine("LaunchHandler::CloseOtherInstances", $"Closing the other Voidstrap window (pid {process.Id})");
                    if (!process.CloseMainWindow() || !process.WaitForExit(1500))
                    {
                        try
                        {
                            process.Kill();
                            App.Logger.WriteWarning("LaunchHandler::CloseOtherInstances", $"Stopped pid {process.Id} because it did not close in time");
                        }
                        catch { }
                        LogDiagnostics.ForgetSession(process.Id);
                    }
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning("LaunchHandler::CloseOtherInstances", $"Couldn't close pid {process.Id}: {ex.Message}");
                }
                finally
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex2)
        {
            App.Logger.WriteWarning("LaunchHandler::CloseOtherInstances", "Other Voidstrap windows could not be closed: " + ex2.Message);
        }
    }

    private static bool ResumeLinuxSession()
    {
        const string LOG_IDENT = "LaunchHandler::ResumeLinuxSession";
        try
        {
            string data = App.LaunchSettings.WatcherFlag.Data ?? string.Empty;
            WatcherData? session = System.Text.Json.JsonSerializer.Deserialize<WatcherData>(Convert.FromBase64String(data));
            if (session is null || !IsProcessAlive(session.ProcessId))
            {
                App.Logger.WriteLine(LOG_IDENT, "The game is not running anymore, there is no session to carry on");
                return false;
            }
            App.Logger.WriteLine(LOG_IDENT, "The last session ended while the game was still running, carrying on with it");
            if (session.Mocktail)
                Voidstrap.Utility.MocktailPerformanceEngine.BeginPowerBoostSession();
            Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.StartedInThisProcess = session.Mocktail;
            Voidstrap.Platform.Linux.LinuxSoberRuntimeProvider.StartedInThisProcess = session.WaitForLinuxRuntime && !session.Mocktail;
            Voidstrap.Integrations.Overlays.OverlayHub.SetLinuxHomepageNativeShaderActive(session.HomepageShader);
            return StartResidentWatcher(
                session.ProcessId,
                true,
                session.WaitForLinuxRuntime,
                mocktail: session.Mocktail,
                resumed: true,
                logFile: session.LogFile
            );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The session could not be carried on: " + ex.Message);
            return false;
        }
    }

    public static async void LaunchWatcher()
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            PortableSessionActive = true;
            KeepAliveUntilPortableSessionEnds();
            Voidstrap.UI.LinuxTaskbarPresence.HideWhileSessionRuns();
            if (!await Task.Run(ResumeLinuxSession))
            {
                PortableSessionEnded.TrySetResult(true);
                App.Terminate();
            }
            return;
        }
        Watcher watcher;
        try
        {
            watcher = await Task.Run(() => new Watcher());
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("LaunchHandler::LaunchWatcher", ex);
            App.FinalizeExceptionHandling(ex);
            return;
        }
        _ = Task.Run((Func<Task?>)watcher.Run)
            .ContinueWith(
                delegate (Task t)
                {
                    App.Logger.WriteLine("LaunchHandler::LaunchWatcher", "Watcher task has finished");
                    try
                    {
                        watcher.Dispose();
                    }
                    catch (Exception disposeEx)
                    {
                        App.Logger.WriteException("LaunchHandler::LaunchWatcher", disposeEx);
                    }
                    if (t.IsFaulted)
                    {
                        App.Logger.WriteWarning("LaunchHandler::LaunchWatcher", "An exception occurred when running the watcher");
                        if (t.Exception != null)
                        {
                            App.FinalizeExceptionHandling(t.Exception);
                        }
                    }
                    if (App.Settings.Prop.CleanerOptions != CleanerOptions.Never)
                    {
                        Cleaner.DoCleaning();
                    }
                    watcher.ShowCrashMessage();
                    Voidstrap.Integrations.VoidEditClipHandoff.PromptAsync().GetAwaiter().GetResult();
                    Watcher.ForceShutdownAfterRobloxExit("LaunchHandler::LaunchWatcher");
                }
            );
    }

    public static void LaunchBloxshadeConfig()
    {
        App.Logger.WriteWarning("LaunchHandler::LaunchBloxshade", "Showing unsupported warning");
        new BloxshadeDialog().ShowTopLevelDialog();
        App.SoftTerminate();
    }
}
