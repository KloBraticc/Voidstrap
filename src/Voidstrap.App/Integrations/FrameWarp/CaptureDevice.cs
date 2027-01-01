using Microsoft.Win32.SafeHandles;
using Voidstrap.Integrations.RiShade;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using SharedResourceFlags = Vortice.DXGI.SharedResourceFlags;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class CaptureDevice : IDisposable
    {
        private readonly Dictionary<IntPtr, (ID3D11Texture2D Captured, ID3D11Texture2D Shared)> _pictures = [];
        private readonly Queue<(CapturedFrame Frame, ulong Order)> _kept = new();
        private readonly List<IDisposable> _owned = [];
        private readonly ID3D11Device1 _reader;
        private readonly ID3D11DeviceContext4 _writing;
        private readonly ID3D11DeviceContext4 _reading;
        private readonly ID3D11Fence _written;
        private readonly ID3D11Fence _awaited;
        private readonly ID3D11Fence _read;
        private ulong _order;

        private CaptureDevice(ID3D11Device reader)
        {
            try
            {
                using (var dxgiDevice = reader.QueryInterface<IDXGIDevice>())
                using (IDXGIAdapter adapter = dxgiDevice.GetAdapter())
                {
                    D3D11
                        .D3D11CreateDevice(adapter, DriverType.Unknown, reader.CreationFlags, [reader.FeatureLevel], out ID3D11Device device, out ID3D11DeviceContext context)
                        .CheckError();
                    Device = Own(device);
                    _writing = Own(Own(context).QueryInterface<ID3D11DeviceContext4>());
                }
                using (var multithread = Device.QueryInterface<ID3D11Multithread>())
                    multithread.SetMultithreadProtected(true);
                _reader = Own(reader.QueryInterface<ID3D11Device1>());
                _reading = Own(reader.ImmediateContext.QueryInterface<ID3D11DeviceContext4>());
                using var writer5 = Device.QueryInterface<ID3D11Device5>();
                using var reader5 = reader.QueryInterface<ID3D11Device5>();
                _written = Own(writer5.CreateFence<ID3D11Fence>(0, FenceFlags.Shared));
                using var handle = new SafeFileHandle(_written.CreateSharedHandle(null, null!), true);
                _awaited = Own(reader5.OpenSharedFence<ID3D11Fence>(handle.DangerousGetHandle()));
                _read = Own(reader5.CreateFence<ID3D11Fence>(0, FenceFlags.None));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public ID3D11Device Device { get; }

        public static CaptureDevice? TryCreate(ID3D11Device reader)
        {
            const string LOG_IDENT = "CaptureDevice::TryCreate";
            try
            {
                return new CaptureDevice(reader);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Frame Warp captures Roblox on the device it draws with: " + ex.Message);
                return null;
            }
        }

        public ID3D11Texture2D Read(CapturedFrame frame, int most)
        {
            Free();
            if (!_pictures.TryGetValue(frame.Texture, out (ID3D11Texture2D Captured, ID3D11Texture2D Shared) picture))
            {
                if (_pictures.Count >= most)
                    Clear();
                _pictures.Add(frame.Texture, picture = Share(frame.Open()));
            }
            _writing.Signal(_written, ++_order);
            _writing.Flush();
            _reading.Wait(_awaited, _order);
            return picture.Shared.QueryInterface<ID3D11Texture2D>();
        }

        public void Keep(CapturedFrame frame)
        {
            _reading.Signal(_read, ++_order);
            _kept.Enqueue((frame.Share(), _order));
        }

        public void Free() => Free(_read.CompletedValue);

        public void Clear()
        {
            Free(ulong.MaxValue);
            foreach ((ID3D11Texture2D captured, ID3D11Texture2D shared) in _pictures.Values)
            {
                shared.Dispose();
                captured.Dispose();
            }
            _pictures.Clear();
        }

        public void Dispose()
        {
            Clear();
            for (int i = _owned.Count - 1; i >= 0; i--)
                _owned[i].Dispose();
            _owned.Clear();
        }

        private void Free(ulong order)
        {
            while (_kept.TryPeek(out (CapturedFrame Frame, ulong Order) oldest) && oldest.Order <= order)
                _kept.Dequeue().Frame.Dispose();
        }

        private (ID3D11Texture2D Captured, ID3D11Texture2D Shared) Share(ID3D11Texture2D captured)
        {
            try
            {
                using var resource = captured.QueryInterface<IDXGIResource1>();
                using var handle = new SafeFileHandle(resource.CreateSharedHandle(null, SharedResourceFlags.Read, null), true);
                return (captured, _reader.OpenSharedResource1<ID3D11Texture2D>(handle.DangerousGetHandle()));
            }
            catch
            {
                captured.Dispose();
                throw;
            }
        }

        private T Own<T>(T resource)
            where T : IDisposable
        {
            _owned.Add(resource);
            return resource;
        }
    }
}
