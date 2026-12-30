namespace Voidstrap.Integrations.FrameWarp
{
    public static class FrameWarpSettings
    {
        public static bool Enabled => Voidstrap.Utility.Platform.IsWindows && App.Settings.Prop.FrameWarpEnabled;
    }
}
