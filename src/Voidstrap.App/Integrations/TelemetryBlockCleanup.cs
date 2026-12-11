using System.ComponentModel;

namespace Voidstrap.Integrations;

public static class TelemetryBlockCleanup
{
    private const string Marker = "# VOIDSTRAP-TELEMETRYBLOCK";
    private static readonly SemaphoreSlim MutationGate = new(1, 1);

    private static string HostsPath =>
        Voidstrap.Utility.Platform.UsesLinuxHost ? Voidstrap.Platform.Linux.LinuxHostsBlock.HostsPath
        : OperatingSystem.IsMacOS() ? Voidstrap.Platform.MacOS.MacOSHostsBlock.HostsPath
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    public static bool IsApplied()
    {
        try
        {
            string hostsPath = HostsPath;
            if (!File.Exists(hostsPath))
            {
                return false;
            }
            return File.ReadAllLines(hostsPath).Any((string l) => l.Contains(Marker, StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    public static bool Remove()
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::Remove";
        try
        {
            string hostsPath = HostsPath;
            if (!File.Exists(hostsPath))
            {
                return true;
            }
            string[] all = File.ReadAllLines(hostsPath);
            string[] kept = all.Where((string l) => !l.Contains(Marker, StringComparison.Ordinal)).ToArray();
            if (kept.Length == all.Length)
            {
                return true;
            }
            WriteHosts(kept);
            if (Voidstrap.Utility.Platform.IsWindows)
            {
                FlushDns();
            }
            App.Logger?.WriteLine(LOG_IDENT, "Removed the legacy telemetry block entries from the hosts file");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Could not remove the legacy telemetry block entries: " + ex.Message);
            return false;
        }
    }

    public static async Task<bool> RemoveAsync(CancellationToken cancellationToken)
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::RemoveAsync";
        try
        {
            await MutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        try
        {
            if (!IsApplied())
            {
                return true;
            }
            if (!Voidstrap.Utility.Platform.IsWindows)
            {
                return await RemovePortableAsync(cancellationToken).ConfigureAwait(false);
            }
            if (ProcessElevation.IsAdministrator())
            {
                return Remove();
            }
            return await RunElevatedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The legacy telemetry block could not be cleared: " + ex.Message);
            return false;
        }
        finally
        {
            MutationGate.Release();
        }
    }

    public static void RunAtStartup()
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::RunAtStartup";
        if (!IsApplied())
        {
            return;
        }
        App.Logger?.WriteLine(LOG_IDENT, "A telemetry block from an older version is present, restoring the hosts file");
        bool removed = RemoveAsync(CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
        App.Logger?.WriteLine(
            LOG_IDENT,
            removed
                ? "Restored Roblox telemetry in the hosts file"
                : "The telemetry block could not be cleared yet, it is tried again on the next start"
        );
    }

    private static async Task<bool> RemovePortableAsync(CancellationToken cancellationToken)
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::RemovePortableAsync";
        App.Logger?.WriteLine(LOG_IDENT, "Asking for administrator approval to remove the telemetry block from the hosts file");
        Voidstrap.Platform.OperationResult result = OperatingSystem.IsMacOS()
            ? await Voidstrap.Platform.MacOS.MacOSHostsBlock.WriteAsync(Marker, new List<string>(), cancellationToken)
                .ConfigureAwait(false)
            : await Voidstrap.Platform.Linux.LinuxHostsBlock.WriteAsync(Marker, new List<string>(), cancellationToken)
                .ConfigureAwait(false);
        if (!result.Succeeded)
        {
            App.Logger?.WriteLine(LOG_IDENT, result.Failure?.Message ?? "The hosts file could not be changed");
            return false;
        }
        bool removed = !IsApplied();
        App.Logger?.WriteLine(
            LOG_IDENT,
            removed ? "Removed the legacy telemetry block entries" : "The legacy telemetry block entries are still present"
        );
        return removed;
    }

    private static async Task<bool> RunElevatedAsync(CancellationToken cancellationToken)
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::RunElevatedAsync";
        string? processPath = Paths.Process;
        if (string.IsNullOrEmpty(processPath))
        {
            return false;
        }
        try
        {
            using Process? process = Process.Start(
                new ProcessStartInfo
                {
                    FileName = processPath,
                    Arguments = "-telemetryblock off",
                    UseShellExecute = true,
                    Verb = "runas",
                }
            );
            if (process == null)
            {
                return false;
            }
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            while (IsApplied())
            {
                await Task.Delay(250, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            App.Logger?.WriteLine(LOG_IDENT, "Elevation was declined, the telemetry block stays until a later start");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The elevated cleanup failed: " + ex.Message);
            return false;
        }
        return !IsApplied();
    }

    private static void WriteHosts(IEnumerable<string> lines)
    {
        const string LOG_IDENT = "TelemetryBlockCleanup::WriteHosts";
        string hostsPath = HostsPath;
        string[] content = lines as string[] ?? lines.ToArray();
        FileAttributes? original = null;
        if (File.Exists(hostsPath))
        {
            FileAttributes attributes = File.GetAttributes(hostsPath);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                original = attributes;
                File.SetAttributes(hostsPath, attributes & ~FileAttributes.ReadOnly);
                App.Logger?.WriteLine(LOG_IDENT, "The hosts file was read only, cleared that for the change");
            }
        }
        try
        {
            try
            {
                File.WriteAllLines(hostsPath, content);
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The hosts file was busy, trying once more: " + ex.Message);
                File.WriteAllLines(hostsPath, content);
            }
        }
        finally
        {
            if (original is FileAttributes restore)
            {
                try
                {
                    File.SetAttributes(hostsPath, restore);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    App.Logger?.WriteLine(LOG_IDENT, "Could not restore the read only flag on the hosts file: " + ex.Message);
                }
            }
        }
    }

    private static void FlushDns()
    {
        try
        {
            using Process? process = Process.Start(
                new ProcessStartInfo(Voidstrap.Utility.PlatformShell.WindowsTool("ipconfig.exe"), "/flushdns")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                }
            );
            process?.WaitForExit(3000);
        }
        catch { }
    }
}
