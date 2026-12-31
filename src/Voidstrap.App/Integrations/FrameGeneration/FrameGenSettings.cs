namespace Voidstrap.Integrations.FrameGeneration
{
    public static class FrameGenSettings
    {
        private const int MostTimes = 4;

        private static readonly int[] _targets = [0, 2, 3, 4, 60, 90, 120, 144, 165, 180, 240];

        public static bool Enabled => App.Settings.Prop.FrameGenModeIndex > 0;

        public static bool Unlimited => Enabled && App.Settings.Prop.FrameGenUnlimited;

        public static int ModeIndex => Unlimited ? 2 : Enabled ? 1 : 0;

        public static int TargetIndex
        {
            get => Math.Max(0, Array.IndexOf(_targets, App.Settings.Prop.FrameGenTarget));
            set => App.Settings.Prop.FrameGenTarget = _targets[Math.Clamp(value, 0, _targets.Length - 1)];
        }

        public static double PictureMs(double robloxMs, double refreshMs)
        {
            int target = App.Settings.Prop.FrameGenTarget;
            double wantedMs = target <= 0 ? refreshMs : target <= MostTimes ? robloxMs / target : 1000.0 / target;
            return Math.Max(refreshMs, wantedMs);
        }
    }
}
