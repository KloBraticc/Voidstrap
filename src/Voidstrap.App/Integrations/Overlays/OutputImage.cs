using Voidstrap.Integrations.FrameWarp;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed class OutputImage : IDisposable
    {
        private NativeObject? _surface;

        public OutputImage(IDXGIFactory2 factory, ID3D11Device device, int width, int height, int buffers, AlphaMode alpha = AlphaMode.Ignore)
        {
            Chain = factory.CreateSwapChainForComposition(
                device,
                new SwapChainDescription1
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = (uint)buffers,
                    Scaling = Scaling.Stretch,
                    SwapEffect = SwapEffect.FlipDiscard,
                    AlphaMode = alpha,
                },
                null
            );
            using ID3D11Texture2D backBuffer = Chain.GetBuffer<ID3D11Texture2D>(0);
            Target = device.CreateRenderTargetView(backBuffer);
        }

        public IDXGISwapChain1 Chain { get; }

        public ID3D11RenderTargetView Target { get; }

        public double SlotMs { get; set; }

        public long Batch { get; set; }

        public int Moments { get; set; } = 1;

        public FramePlace Place { get; set; }

        public double FreeMs { get; set; }

        public NativeObject Surface(LayerCompositor compositor) => _surface ??= compositor.CreateChainSurface(Chain.NativePointer);

        public void Dispose()
        {
            _surface?.Dispose();
            Target.Dispose();
            Chain.Dispose();
        }
    }
}
