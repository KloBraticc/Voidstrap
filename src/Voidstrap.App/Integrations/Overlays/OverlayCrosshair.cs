namespace Voidstrap.Integrations.Overlays
{
    internal static class OverlayCrosshair
    {
        internal const float RuntimeScale = 0.75f;

        public static bool IsEnabled() => OverlayHub.InGame && App.Settings.Prop.Crosshair;
    }
}
