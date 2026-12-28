using System.Numerics;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpPicture(OutputImage world, OutputImage front) : IDisposable
    {
        public OutputImage World => world;

        public OutputImage Front => front;

        public double FrameMs { get; set; }

        public Vector3 Shift { get; set; }

        public double StartedMs { get; set; }

        public double LeftMs { get; set; }

        public void Dispose()
        {
            world.Dispose();
            front.Dispose();
        }
    }
}
