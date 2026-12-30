namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class ZoomLevel(double scale, bool usual)
    {
        public GainAxis Yaw { get; } = new();

        public GainAxis Pitch { get; } = new();

        public double Scale => scale;

        public bool Usual => usual;

        public double KnownMs { get; set; }
    }
}
