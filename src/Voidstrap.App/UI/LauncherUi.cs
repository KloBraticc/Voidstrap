using System.Windows;
using Voidstrap.Integrations.GameClient;
using Voidstrap.UI.Elements.Settings;

namespace Voidstrap.UI;

internal static class LauncherUi
{
    private static bool _reopenRequested;
    private static bool _startupViewUsed;

    public static bool UsesGameClient => App.Settings.Prop.LauncherUiMode == LauncherUiMode.GameClient;

    public static Window? CreateMenuWindow()
    {
        const string LOG_IDENT = "LauncherUi::CreateMenuWindow";
        string? startupView = _startupViewUsed ? null : App.LaunchSettings.MenuFlag.Data;
        _startupViewUsed = true;
        if (UsesGameClient && string.IsNullOrEmpty(startupView))
        {
            App.Logger.WriteLine(LOG_IDENT, "Starting the Game Client");
            if (GameClientLauncher.TryLaunch())
                return null;
        }
        App.Logger.WriteLine(LOG_IDENT, "Creating the native settings window");
        MainWindow window = new(Voidstrap.Utility.SavedAccounts.IsRobloxRunning());
        window.RequestStartupView(startupView);
        return window;
    }

    public static bool IsMenuWindow(Window window) => window is MainWindow;

    public static bool ReopenPending => _reopenRequested;

    public static bool ConsumeReopenRequest()
    {
        bool reopen = _reopenRequested;
        _reopenRequested = false;
        return reopen;
    }

    public static void SwitchTo(LauncherUiMode mode)
    {
        const string LOG_IDENT = "LauncherUi::SwitchTo";
        App.State.Prop.LauncherUiChoiceShown = true;
        App.State.SaveDeferred();
        if (App.Settings.Prop.LauncherUiMode == mode && mode == LauncherUiMode.Native)
            return;
        App.Settings.Prop.LauncherUiMode = mode;
        App.Settings.Save();
        Window? current = Application.Current?.Windows.OfType<Window>().FirstOrDefault(IsMenuWindow);
        if (current == null || mode == LauncherUiMode.Native)
        {
            App.Logger.WriteLine(LOG_IDENT, "Saved the launcher style " + mode);
            return;
        }
        App.Logger.WriteLine(LOG_IDENT, "Switching the menu window to " + mode);
        _reopenRequested = true;
        current.Dispatcher.BeginInvoke(new System.Action(current.Close));
    }
}
