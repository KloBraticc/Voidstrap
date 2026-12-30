using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpOutput : IDisposable
    {
        private readonly GpuMark _mark;

        public WarpOutput(IDXGIFactory2 factory, ID3D11Device device, int width, int height, int margin)
        {
            World = new OutputImage(factory, device, width + margin * 2, height + margin * 2, 2, AlphaMode.Premultiplied);
            Front = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
            var around = Backdrop.Around(width, height);
            Back = new OutputImage(factory, device, around.PixelWidth, around.PixelHeight, 2, AlphaMode.Premultiplied);
            _mark = new GpuMark(device);
        }

        public OutputImage World { get; }

        public OutputImage Front { get; }

        public OutputImage Back { get; }

        public double FrameMs { get; set; }

        public float Share { get; set; }

        public LookAngles Aim { get; set; }

        public double Focal { get; set; }

        public int Epoch { get; set; }

        public double PaintedAtMs { get; set; }

        public double SlotMs { get; set; }

        public double SourceMs { get; set; }

        public double FreeMs { get; set; }

        public bool Fresh { get; set; }

        public bool Finished => !_mark.Waiting;

        public bool TryFinish() => _mark.TryTake();

        public void Submit()
        {
            World.Chain.Present(0, PresentFlags.None);
            Front.Chain.Present(0, PresentFlags.None);
            Back.Chain.Present(0, PresentFlags.None);
            _mark.Send();
            Fresh = true;
        }

        public void Dispose()
        {
            _mark.Dispose();
            Back.Dispose();
            Front.Dispose();
            World.Dispose();
        }
    }
}
