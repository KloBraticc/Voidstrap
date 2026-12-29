using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpLayers : IDisposable
    {
        private readonly List<NativeObject> _pictures = [];

        public WarpLayers(IDXGIFactory2 factory, ID3D11Device device, int width, int height)
        {
            int wide = width + FrameWarper.Guard(width) * 2, tall = height + FrameWarper.Guard(height) * 2;
            Backdrop = new OutputImage(factory, device, wide, tall, 2, AlphaMode.Premultiplied);
            World = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
            Front = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
        }

        public OutputImage Backdrop { get; }

        public OutputImage World { get; }

        public OutputImage Front { get; }

        public double FrameMs { get; set; }

        public double FreeMs { get; set; }

        public IReadOnlyList<NativeObject> Pictures(LayerCompositor compositor)
        {
            if (_pictures.Count == 0)
            {
                foreach (OutputImage image in (ReadOnlySpan<OutputImage>)[Backdrop, World, Front])
                    _pictures.Add(compositor.CreateChainSurface(image.Chain.NativePointer));
            }
            return _pictures;
        }

        public void Present()
        {
            Backdrop.Chain.Present(0, PresentFlags.None);
            World.Chain.Present(0, PresentFlags.None);
            Front.Chain.Present(0, PresentFlags.None);
        }

        public void Dispose()
        {
            foreach (NativeObject picture in _pictures)
                picture.Dispose();
            Backdrop.Dispose();
            World.Dispose();
            Front.Dispose();
        }
    }
}
