namespace Voidstrap.Utility;

internal static class WebViewLockRelease
{
    private const int MaximumLockFiles = 64;

    private const string WebViewProcessName = "msedgewebview2";

    internal static void CloseWebViewLocking(string directory)
    {
        const string LOG_IDENT = "WebViewLockRelease::CloseWebViewLocking";
        if (!Platform.IsWindows || !Directory.Exists(directory))
            return;
        string[] lockFiles;
        try
        {
            lockFiles = Directory.EnumerateFiles(directory, "lockfile", SearchOption.AllDirectories).Take(MaximumLockFiles).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (lockFiles.Length == 0)
            return;
        foreach (int processId in FileLockOwners.Find(lockFiles))
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                if (!string.Equals(process.ProcessName, WebViewProcessName, StringComparison.OrdinalIgnoreCase))
                    continue;
                App.Logger?.WriteLine(LOG_IDENT, "Closing the leftover web view process " + processId + " that still holds Voidstrap data");
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Could not close the web view process " + processId + ": " + ex.Message);
            }
        }
    }
}
