using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameWarp
{
    public static class FrameWarpManager
    {
        public static void SetEnabled(bool enabled)
        {
            const string LOG_IDENT = "FrameWarpManager::SetEnabled";
            App.Settings.Prop.FrameWarpEnabled = enabled;
            if (FrameWarpSettings.Enabled)
            {
                App.Settings.Prop.FrameGenModeIndex = 0;
                WarpPreparation.Start();
            }
            App.Settings.SaveDeferred();
            App.Logger.WriteLine(LOG_IDENT, enabled ? "Frame Warp turned on" : "Frame Warp turned off");
            OverlayHub.Refresh();
        }
    }
}
