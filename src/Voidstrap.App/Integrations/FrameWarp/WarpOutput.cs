using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpOutput : IDisposable
    {
        private readonly GpuMark _mark;
        private bool _waiting;

        public WarpOutput(IDXGIFactory2 factory, ID3D11Device device, int width, int height, int margin)
        {
            World = new OutputImage(factory, device, width + margin * 2, height + margin * 2, 2, AlphaMode.Premultiplied);
            Front = new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied);
            _mark = new GpuMark(device);
        }

        public OutputImage World { get; }

        public OutputImage Front { get; }

        public double TargetMs { get; set; }

        public double PaintedAtMs { get; set; }

        public double SourceMs { get; set; }

        public double FreeMs { get; set; }

        public bool HasPicture { get; private set; }

        public bool Poll()
        {
            if (!_waiting)
                return true;
            if (!_mark.TryTake())
                return false;
            _waiting = false;
            return true;
        }

        public void Submit()
        {
            World.Chain.Present(0, PresentFlags.None);
            Front.Chain.Present(0, PresentFlags.None);
            _mark.Send();
            _waiting = true;
            HasPicture = true;
        }

        public void Dispose()
        {
            _mark.Dispose();
            Front.Dispose();
            World.Dispose();
        }
    }
}
