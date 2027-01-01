using Voidstrap.AppData;
using Voidstrap.RobloxInterfaces;

namespace Voidstrap.Utility;

internal static class LaunchTargetUpdates
{
    private const string SoberFlatpak = "org.vinegarhq.Sober";

    private const string VinegarFlatpak = "org.vinegarhq.Vinegar";

    private static readonly object StateLock = new object();

    private static readonly HashSet<LaunchMode> Available = new HashSet<LaunchMode>();

    private static readonly SemaphoreSlim CheckGate = new SemaphoreSlim(1, 1);

    private static long _lastCheck;

    public static event Action? Changed;

    public static bool IsAvailable(LaunchMode mode)
    {
        lock (StateLock)
            return Available.Contains(mode);
    }

    public static void Clear(LaunchMode mode)
    {
        bool removed;
        lock (StateLock)
            removed = Available.Remove(mode);
        if (removed)
            Changed?.Invoke();
    }

    public static async Task RefreshAsync(bool force = false)
    {
        const string LOG_IDENT = "LaunchTargetUpdates::Refresh";
        long now = Environment.TickCount64;
        if (!force && _lastCheck != 0 && now - Interlocked.Read(ref _lastCheck) < 600000)
            return;
        if (!await CheckGate.WaitAsync(0).ConfigureAwait(false))
            return;
        try
        {
            Interlocked.Exchange(ref _lastCheck, now);
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            HashSet<string> flatpaks = Platform.UsesLinuxHost ? await GetFlatpakUpdatesAsync(timeout.Token).ConfigureAwait(false) : new HashSet<string>();
            bool changed = false;
            foreach (LaunchMode mode in new[] { LaunchMode.Player, LaunchMode.Studio })
            {
                bool available;
                try
                {
                    available = await CheckAsync(mode, flatpaks, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteWarning(LOG_IDENT, "Could not check " + mode + " for updates: " + ex.Message);
                    continue;
                }
                lock (StateLock)
                    changed |= available ? Available.Add(mode) : Available.Remove(mode);
            }
            if (changed)
            {
                App.Logger.WriteLine(LOG_IDENT, "Updates available for: " + string.Join(", ", Snapshot()));
                Changed?.Invoke();
            }
        }
        finally
        {
            CheckGate.Release();
        }
    }

    public static async Task<bool> UpdateFlatpakIfNeededAsync(LaunchMode mode)
    {
        const string LOG_IDENT = "LaunchTargetUpdates::UpdateFlatpak";
        if (!Platform.UsesLinuxHost || !IsAvailable(mode))
            return true;
        if (LinuxRuntimeChoice.UsesMocktail(mode) || LinuxRuntimeChoice.UsesRosemary(mode))
            return true;
        string id = mode == LaunchMode.Studio ? VinegarFlatpak : SoberFlatpak;
        try
        {
            using Process? process = Process.Start(CreateFlatpak(false, "update", "--assumeyes", "--noninteractive", id));
            if (process == null)
                return false;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            App.Logger.WriteLine(LOG_IDENT, "Updated " + id + ", exit code " + process.ExitCode);
            if (process.ExitCode == 0)
                Clear(mode);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not update " + id + ": " + ex.Message);
            return false;
        }
    }

    private static string[] Snapshot()
    {
        lock (StateLock)
            return Available.Select(mode => mode.ToString()).ToArray();
    }

    private static async Task<bool> CheckAsync(LaunchMode mode, HashSet<string> flatpaks, CancellationToken token)
    {
        bool studio = mode == LaunchMode.Studio;
        if (!Platform.UsesLinuxHost)
        {
            IAppData data = studio ? new RobloxStudioData() : new RobloxPlayerData();
            string installed = data.State.VersionGuid;
            if (string.IsNullOrEmpty(installed))
                return false;
            bool vng = data is RobloxPlayerData { UseVng: true };
            ClientVersion info = await Deployment
                .GetInfo(vng ? "production" : App.Settings.Prop.Channel, binaryType: studio ? "WindowsStudio64" : "WindowsPlayer")
                .ConfigureAwait(false);
            return !string.IsNullOrEmpty(info?.VersionGuid) && !string.Equals(info.VersionGuid, installed, StringComparison.OrdinalIgnoreCase);
        }
        if (LinuxRuntimeChoice.UsesMocktail(mode))
            return flatpaks.Contains(Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.ApplicationId);
        if (LinuxRuntimeChoice.UsesRosemary(mode))
            return await Voidstrap
                .Platform.Linux.LinuxRosemary.HasUpdateAsync(
                    studio ? Voidstrap.Platform.Linux.RosemaryApplication.Studio : Voidstrap.Platform.Linux.RosemaryApplication.Player,
                    App.Settings.Prop.IsChannelEnabled ? App.Settings.Prop.Channel : null,
                    token
                )
                .ConfigureAwait(false);
        return flatpaks.Contains(studio ? VinegarFlatpak : SoberFlatpak);
    }

    private static async Task<HashSet<string>> GetFlatpakUpdatesAsync(CancellationToken token)
    {
        const string LOG_IDENT = "LaunchTargetUpdates::GetFlatpakUpdates";
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using Process? process = Process.Start(CreateFlatpak(true, "remote-ls", "--updates", "--app", "--columns=application"));
            if (process == null)
                return ids;
            string output;
            try
            {
                output = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                throw;
            }
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                ids.Add(line);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException or IOException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Flatpak updates could not be listed: " + ex.Message);
        }
        return ids;
    }

    private static ProcessStartInfo CreateFlatpak(bool capture, params string[] arguments)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo("flatpak")
        {
            UseShellExecute = false,
            RedirectStandardOutput = capture,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }
}
