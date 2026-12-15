using System.Windows;

namespace Voidstrap.Integrations.GameClient;

internal static class GameClientLauncher
{
    public static string ExecutablePath =>
        Path.Combine(
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? App.GameClientAppName + ".exe" : App.GameClientAppName
        );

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
        if (!File.Exists(executable))
        {
            App.Logger.WriteLine(LOG_IDENT, "The Game Client executable is missing at " + executable + ", opening the native window");
            return false;
        }
        if (OperatingSystem.IsWindows() && !File.Exists(Path.Combine(Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory, App.GameClientTextDataName)))
        {
            App.Logger.WriteLine(LOG_IDENT, "The Game Client text data is missing next to " + executable + ", opening the native window");
            return false;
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
