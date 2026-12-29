namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct WarpEffort(int WorkPixels, int LayerPixels, double GapMs)
    {
        public const int SharedMemoryStep = 3;
        public const int LightestStep = 5;

        public static readonly WarpEffort[] Steps =
        [
            new(129600, 518400, 12),
            new(129600, 518400, 24),
            new(57600, 518400, 24),
            new(57600, 230400, 30),
            new(32400, 230400, 40),
            new(32400, 129600, 60),
            new(32400, 129600, 120),
        ];

        public bool SameDetail(in WarpEffort other) => WorkPixels == other.WorkPixels && LayerPixels == other.LayerPixels;
    }
}
