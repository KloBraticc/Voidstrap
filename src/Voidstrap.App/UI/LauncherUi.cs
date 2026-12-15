using System.Windows;
using Voidstrap.UI.Elements.GameClient;

namespace Voidstrap.UI;

internal static class LauncherUi
{
    private static bool _reopenRequested;

    public static bool UsesGameClient => App.Settings.Prop.LauncherUiMode == LauncherUiMode.GameClient;

    public static Window CreateMenuWindow()
    {
        const string LOG_IDENT = "LauncherUi::CreateMenuWindow";
        if (UsesGameClient)
        {
            App.Logger.WriteLine(LOG_IDENT, "Creating the Game Client window");
            return new GameClientWindow();
        }
        App.Logger.WriteLine(LOG_IDENT, "Creating the native settings window");
        Voidstrap.UI.Elements.Settings.MainWindow window = new(Voidstrap.Utility.SavedAccounts.IsRobloxRunning());
        window.RequestStartupView(App.LaunchSettings.MenuFlag.Data);
        return window;
    }

    public static bool IsMenuWindow(Window window) =>
        window is Voidstrap.UI.Elements.Settings.MainWindow or GameClientWindow;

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
        if (App.Settings.Prop.LauncherUiMode == mode && Application.Current?.Windows.OfType<Window>().Any(IsMatchingWindow) == true)
            return;
        App.Settings.Prop.LauncherUiMode = mode;
        App.Settings.Save();
        Window? current = Application.Current?.Windows.OfType<Window>().FirstOrDefault(IsMenuWindow);
        if (current == null)
        {
            App.Logger.WriteLine(LOG_IDENT, "Saved the launcher style " + mode + " with no menu window open");
            return;
        }
        App.Logger.WriteLine(LOG_IDENT, "Switching the menu window to " + mode);
        _reopenRequested = true;
        current.Dispatcher.BeginInvoke(new System.Action(current.Close));
    }

    private static bool IsMatchingWindow(Window window) =>
        UsesGameClient ? window is GameClientWindow : window is Voidstrap.UI.Elements.Settings.MainWindow;
}
