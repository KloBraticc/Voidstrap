namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct WarpEffort(int WorkPixels, int LayerPixels, double GapMs)
    {
        public const int SharedMemoryStep = 3;
        public const int LightestStep = 6;

        public static readonly WarpEffort[] Steps =
        [
            new(129600, 518400, 12),
            new(129600, 518400, 20),
            new(129600, 230400, 20),
            new(57600, 230400, 20),
            new(57600, 129600, 20),
            new(32400, 129600, 24),
            new(32400, 57600, 33),
        ];

        public bool SameDetail(in WarpEffort other) => WorkPixels == other.WorkPixels && LayerPixels == other.LayerPixels;
    }
}
