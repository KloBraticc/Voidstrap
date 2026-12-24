namespace Voidstrap.Integrations.FrameGeneration
{
    public static class FrameGenSettings
    {
        public static bool Enabled => App.Settings.Prop.FrameGenModeIndex > 0;
    }
}
