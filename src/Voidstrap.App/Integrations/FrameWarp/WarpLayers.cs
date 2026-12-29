using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpLayers : IDisposable
    {
        public WarpLayers(IDXGIFactory2 factory, ID3D11Device device, int width, int height)
        {
            int wide = width + FrameWarper.Guard(width) * 2, tall = height + FrameWarper.Guard(height) * 2;
            Fill = new OutputImage(factory, device, FrameFill.Size(width), FrameFill.Size(height), 2);
            Backdrop = new OutputImage(factory, device, wide, tall, 2, AlphaMode.Premultiplied);
            World = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
            Front = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
        }

        public OutputImage Fill { get; }

        public OutputImage Backdrop { get; }

        public OutputImage World { get; }

        public OutputImage Front { get; }

        public double FrameMs { get; set; }

        public double FreeMs { get; set; }

        public void Present()
        {
            Fill.Chain.Present(0, PresentFlags.None);
            Backdrop.Chain.Present(0, PresentFlags.None);
            World.Chain.Present(0, PresentFlags.None);
            Front.Chain.Present(0, PresentFlags.None);
        }

        public void Dispose()
        {
            Fill.Dispose();
            Backdrop.Dispose();
            World.Dispose();
            Front.Dispose();
        }
    }
}
