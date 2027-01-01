using System.ComponentModel;

namespace Voidstrap.Integrations;

public static class OrcHostsCleanup
{
    private const string Marker = "# VOIDSTRAP-ORC";

    private static readonly SemaphoreSlim MutationGate = new(1, 1);

    private static string HostsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    public static bool IsApplied()
    {
        try
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
                return false;
            string hostsPath = HostsPath;
            if (!File.Exists(hostsPath))
                return false;
            return File.ReadAllLines(hostsPath).Any(line => line.Contains(Marker, StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    public static bool Remove()
    {
        const string LOG_IDENT = "OrcHostsCleanup::Remove";
        try
        {
            if (!Voidstrap.Utility.Platform.IsWindows)
                return true;
            string hostsPath = HostsPath;
            if (!File.Exists(hostsPath))
                return true;
            string[] all = File.ReadAllLines(hostsPath);
            string[] kept = all.Where(line => !line.Contains(Marker, StringComparison.Ordinal)).ToArray();
            if (kept.Length == all.Length)
                return true;
            Voidstrap.Core.AssetProxy.HostsFileWriter.WriteAllLines(hostsPath, kept);
            FlushDns();
            App.Logger?.WriteLine(LOG_IDENT, "Removed the legacy classic client redirect from the hosts file");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Could not remove the legacy classic client redirect: " + ex.Message);
            return false;
        }
    }

    public static void RemoveWithElevation()
    {
        RemoveAsync(CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
    }

    public static void RunAtStartup()
    {
        const string LOG_IDENT = "OrcHostsCleanup::RunAtStartup";
        if (!IsApplied())
            return;
        App.Logger?.WriteLine(
            LOG_IDENT,
            "A classic client redirect from an older version is present, restoring the hosts file"
        );
        bool removed = RemoveAsync(CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();
        App.Logger?.Write(
            removed ? LogSeverity.Info : LogSeverity.Warning,
            LOG_IDENT,
            removed
                ? "Restored normal Roblox name resolution"
                : "The redirect could not be cleared yet, it is tried again on the next start"
        );
    }

    private static async Task<bool> RemoveAsync(CancellationToken cancellationToken)
    {
        const string LOG_IDENT = "OrcHostsCleanup::RemoveAsync";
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
                return true;
            if (ProcessElevation.IsAdministrator())
                return Remove();
            return await RunElevatedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The legacy classic client redirect could not be cleared: " + ex.Message);
            return false;
        }
        finally
        {
            MutationGate.Release();
        }
    }

    private static async Task<bool> RunElevatedAsync(CancellationToken cancellationToken)
    {
        const string LOG_IDENT = "OrcHostsCleanup::RunElevatedAsync";
        string? processPath = Paths.Process;
        if (string.IsNullOrEmpty(processPath))
            return false;
        try
        {
            using Process? process = Process.Start(
                new ProcessStartInfo
                {
                    FileName = processPath,
                    Arguments = "-orccleanup",
                    UseShellExecute = true,
                    Verb = "runas",
                }
            );
            if (process == null)
                return false;
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            while (IsApplied())
                await Task.Delay(250, timeout.Token).ConfigureAwait(false);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Elevation was declined, the classic client redirect stays until a later start");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The elevated cleanup failed: " + ex.Message);
            return false;
        }
        return !IsApplied();
    }

    private static void FlushDns()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
            return;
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
