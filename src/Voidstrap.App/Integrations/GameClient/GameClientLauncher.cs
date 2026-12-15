using System.IO.Compression;
using System.Windows;

namespace Voidstrap.Integrations.GameClient;

internal static class GameClientLauncher
{
    private static string ExecutableName => OperatingSystem.IsWindows() ? App.GameClientAppName + ".exe" : App.GameClientAppName;

    private static string InstallDirectory => Path.Combine(Paths.LocalAppData, "Voidstrap", "GameClient", App.GameClientRelease);

    private static string AssetName => (OperatingSystem.IsWindows() ? "VoidstrapClient-win-x64" : "VoidstrapClient-linux-x64") + ".zip";

    public static string ExecutablePath
    {
        get
        {
            string local = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, ExecutableName);
            return IsComplete(local) ? local : Path.Combine(InstallDirectory, ExecutableName);
        }
    }

    private static bool IsComplete(string executable) =>
        File.Exists(executable)
        && (!OperatingSystem.IsWindows() || File.Exists(Path.Combine(Path.GetDirectoryName(executable) ?? "", App.GameClientTextDataName)));

    private static async Task<bool> InstallAsync(CancellationToken token)
    {
        const string LOG_IDENT = "GameClientLauncher::InstallAsync";
        string staging = InstallDirectory + ".download";
        string archive = staging + ".zip";
        try
        {
            if (Directory.Exists(staging))
                Directory.Delete(staging, true);
            string url = App.GameClientDownloadBase + App.GameClientRelease + "/" + AssetName;
            App.Logger.WriteLine(LOG_IDENT, "Downloading the Game Client from " + url);
            using (HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
                await using FileStream file = File.Create(archive);
                await response.Content.CopyToAsync(file, token);
            }
            ZipFile.ExtractToDirectory(archive, staging);
            if (!IsComplete(Path.Combine(staging, ExecutableName)))
            {
                App.Logger.WriteLine(LOG_IDENT, "The downloaded Game Client archive is incomplete");
                return false;
            }
            if (!OperatingSystem.IsWindows())
                Voidstrap.Utility.InstallRecord.MakeExecutable(Path.Combine(staging, ExecutableName));
            if (Directory.Exists(InstallDirectory))
                Directory.Delete(InstallDirectory, true);
            Directory.Move(staging, InstallDirectory);
            string parent = Path.GetDirectoryName(InstallDirectory)!;
            foreach (string old in Directory.GetDirectories(parent))
                if (!string.Equals(old, InstallDirectory, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(old, true);
            App.Logger.WriteLine(LOG_IDENT, "Installed the Game Client");
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or TaskCanceledException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(archive))
                    File.Delete(archive);
                if (Directory.Exists(staging))
                    Directory.Delete(staging, true);
            }
            catch (IOException) { }
        }
    }

    public static void ApplyRequestedAccountSwitch()
    {
        const string LOG_IDENT = "GameClientLauncher::ApplyRequestedAccountSwitch";
        LaunchFlag flag = App.LaunchSettings.SwitchAccountFlag;
        if (!flag.Active || !long.TryParse(flag.Data, NumberStyles.None, CultureInfo.InvariantCulture, out long userId) || userId <= 0)
            return;
        try
        {
            List<SavedAccount> accounts = Task.Run(() => SavedAccounts.LoadAsync()).GetAwaiter().GetResult();
            SavedAccount? target = accounts.Find(account => account.UserId == userId && !account.Expired);
            if (target == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "The requested account is not saved");
                return;
            }
            Task.Run(() => SavedAccounts.SwitchAsync(target)).GetAwaiter().GetResult();
            App.Logger.WriteLine(LOG_IDENT, "Switched the Roblox account for the Game Client");
        }
        catch (InvalidOperationException ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(ex.Message, MessageBoxImage.Warning);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            Frontend.ShowMessageBox(Strings.Accounts_Status_Failed, MessageBoxImage.Warning);
        }
    }

    public static bool TryLaunch()
    {
        const string LOG_IDENT = "GameClientLauncher::TryLaunch";
        string executable = ExecutablePath;
        if (!IsComplete(executable))
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
            if (!Task.Run(() => InstallAsync(timeout.Token)).GetAwaiter().GetResult())
            {
                App.Logger.WriteLine(LOG_IDENT, "The Game Client could not be installed, opening the native window");
                return false;
            }
            executable = ExecutablePath;
        }
        string? bridge;
        try
        {
            bridge = Task.Run(() => GameClientBridge.WriteAsync(CancellationToken.None)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            bridge = null;
        }
        if (bridge == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "The bridge file could not be written, opening the native window");
            return false;
        }
        try
        {
            ProcessStartInfo startInfo = new(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
            };
            startInfo.ArgumentList.Add("--bridge");
            startInfo.ArgumentList.Add(bridge);
            using Process? process = Process.Start(startInfo);
            if (process == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "The Game Client did not start, opening the native window");
                return false;
            }
            App.Logger.WriteLine(LOG_IDENT, "Started the Game Client");
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return false;
        }
    }
}
