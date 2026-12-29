using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpPicture(OutputImage image, NativeObject surface) : IDisposable
    {
        public OutputImage Image => image;

        public NativeObject Surface => surface;

        public double FrameMs { get; set; }

        public double FreeMs { get; set; }

        public void Dispose()
        {
            surface.Dispose();
            image.Dispose();
        }
    }
}
