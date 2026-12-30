using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class GpuMark(ID3D11Device device) : IDisposable
    {
        private readonly IDXGIDevice2 _device = device.QueryInterface<IDXGIDevice2>();
        private readonly ManualResetEvent _reached = new(false);

        public bool Waiting { get; private set; }

        public WaitHandle Reached => _reached;

        public void Send()
        {
            _device.EnqueueSetEvent(_reached.SafeWaitHandle.DangerousGetHandle());
            Waiting = true;
        }

        public bool TryTake()
        {
            if (!Waiting || !_reached.WaitOne(0))
                return false;
            _reached.Reset();
            Waiting = false;
            return true;
        }

        public void Dispose()
        {
            _device.Dispose();
            _reached.Dispose();
        }
    }
}
