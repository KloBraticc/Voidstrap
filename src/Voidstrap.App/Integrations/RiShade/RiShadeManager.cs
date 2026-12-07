using System.Windows;

namespace Voidstrap.Integrations.RiShade
{
    public static class RiShadeManager
    {
        private const string LogIdent = "RiShade";
        private static bool _installed;

        public static void Install()
        {
            if (_installed)
                return;
            _installed = true;
            App.Logger.WriteLine(LogIdent, "Installed, enabled setting is " + App.Settings.Prop.RiShadeEnabled);
        }

        public static void SetEnabled(bool enabled)
        {
            if (enabled && !App.RiShadeAvailable)
            {
                App.Logger.WriteLine(LogIdent, "RiShade is not available in this version, keeping it off");
                return;
            }
            Install();
            if (enabled && !App.Settings.Prop.RiShadeEnabled)
            {
                MessageBoxResult result = Frontend.ShowMessageBox(
                    Voidstrap.Resources.Strings.Ui_RiShade_Linux_EnablePrompt,
                    MessageBoxImage.Information,
                    MessageBoxButton.YesNo,
                    MessageBoxResult.Yes
                );
                if (result != MessageBoxResult.Yes)
                    return;
            }

            if (!enabled)
                RiShadePanel.Close();

            App.Settings.Prop.RiShadeEnabled = enabled;
            App.Settings.SaveDeferred();
            App.Logger.WriteLine(LogIdent, enabled ? "Enabled by user" : "Disabled by user");
            Voidstrap.Integrations.Overlays.OverlayHub.Refresh();
            Voidstrap.UI.Elements.ContextMenu.MenuContainer.SyncRiShadeHotkey();
        }

        public static void Shutdown()
        {
            _installed = false;
        }
    }
}
