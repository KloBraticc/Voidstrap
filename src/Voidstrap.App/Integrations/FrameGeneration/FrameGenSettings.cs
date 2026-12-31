namespace Voidstrap.Integrations.FrameGeneration
{
    public static class FrameGenSettings
    {
        public static bool Enabled => App.Settings.Prop.FrameGenModeIndex > 0;

        public static bool Unlimited => Enabled && App.Settings.Prop.FrameGenUnlimited;

        public static int ModeIndex => Unlimited ? 2 : Enabled ? 1 : 0;
    }
}
