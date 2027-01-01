using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Voidstrap.Integrations.AntiAliasing;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using ApiInformation = Windows.Foundation.Metadata.ApiInformation;

namespace Voidstrap.Integrations.RiShade
{
    internal sealed unsafe partial class RiShadeWgc : IDisposable
    {
        private const string LOG_IDENT = "RiShade";
        private const long SizeMismatchGraceMs = 500;
        private const int BorderAccessWaitMs = 500;
        public const int UsualBuffers = 3;
        private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
        private static readonly Guid CaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        private static readonly bool SupportsMinUpdateInterval =
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval");

        [LibraryImport("d3d11.dll")]
        private static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        private static int _borderAccessAsked;

        private readonly AutoResetEvent _frameReady = new(false);
        private readonly int _buffers;
        private IDirect3DDevice? _winrtDevice;
        private GraphicsCaptureItem? _item;
        private Direct3D11CaptureFramePool? _framePool;
        private GraphicsCaptureSession? _session;
        private int _width;
        private int _height;
        private volatile bool _closed;
        private int _disposed;
        private long _lastCaptured;
        private long _sizeMismatchSince;

        private RiShadeWgc(int buffers)
        {
            _buffers = buffers;
        }

        public bool IsClosed => _closed;

        public WaitHandle FrameReady => _frameReady;

        public static RiShadeWgc? TryCreate(ID3D11Device device, IntPtr targetHwnd, int buffers = UsualBuffers)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                return null;
            var wgc = new RiShadeWgc(buffers);
            try
            {
                if (wgc.Initialize(device, targetHwnd))
                    return wgc;
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Window capture unavailable, falling back to monitor capture: " + ex.Message);
            }
            wgc.Dispose();
            return null;
        }

        [SupportedOSPlatform("windows10.0.19041.0")]
        private bool Initialize(ID3D11Device device, IntPtr targetHwnd)
        {
            if (!GraphicsCaptureSession.IsSupported())
                return false;

            using (var dxgiDevice = device.QueryInterface<IDXGIDevice>())
            {
                int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable);
                if (hr < 0)
                    return false;
                _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                Marshal.Release(inspectable);
            }

            IntPtr itemAbi;
            using (IObjectReference factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem"))
                itemAbi = QueryAndCall(factory.ThisPtr, CaptureItemInteropIid, targetHwnd, GraphicsCaptureItemIid);
            _item = GraphicsCaptureItem.FromAbi(itemAbi);
            Marshal.Release(itemAbi);
            if (_item == null)
                return false;

            _item.Closed += Item_Closed;
            _width = Math.Max(16, _item.Size.Width);
            _height = Math.Max(16, _item.Size.Height);
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                _buffers,
                new SizeInt32 { Width = _width, Height = _height }
            );
            _framePool.FrameArrived += FramePool_FrameArrived;
            _session = _framePool.CreateCaptureSession(_item);
            RequestEveryFrame();
            try
            {
                _session.IsCursorCaptureEnabled = false;
            }
            catch { }
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            {
                AskToCaptureWithoutBorder();
                try
                {
                    _session.IsBorderRequired = false;
                }
                catch { }
            }
            _session.StartCapture();
            App.Logger.WriteLine(LOG_IDENT, $"Window capture active at {_width}x{_height}, visible to recording software");
            return true;
        }

        private static void AskToCaptureWithoutBorder()
        {
            if (Interlocked.Exchange(ref _borderAccessAsked, 1) != 0)
                return;
            try
            {
                GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless).AsTask().Wait(BorderAccessWaitMs);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Windows did not answer the request to capture without a border: " + ex.Message);
            }
        }

        private void RequestEveryFrame()
        {
            if (!SupportsMinUpdateInterval || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
                return;
            try
            {
                _session!.MinUpdateInterval = TimeSpan.FromMilliseconds(1);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "Window capture stays at the default frame rate: " + ex.Message);
            }
        }

        private void Item_Closed(GraphicsCaptureItem sender, object args)
        {
            _closed = true;
            Signal();
        }

        private void FramePool_FrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            Signal();
        }

        private void Signal()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            try
            {
                _frameReady.Set();
            }
            catch (ObjectDisposedException) { }
        }

        public CapturedFrame? TakeFrame()
        {
            while (!_closed && NextFrame() is IntPtr next && next != IntPtr.Zero)
            {
                CapturedFrame frame = Describe(next, out long captured);
                if (captured <= _lastCaptured)
                {
                    frame.Dispose();
                    continue;
                }
                _lastCaptured = captured;
                if (frame.Width == _width && frame.Height == _height)
                    return frame;
                _width = Math.Max(16, frame.Width);
                _height = Math.Max(16, frame.Height);
                frame.Dispose();
                RecreatePool();
                return null;
            }
            return null;
        }

        public bool Fits(CapturedFrame frame, int width, int height, in AntiAliasingInterop.RECT margins)
        {
            bool mismatched =
                Math.Abs(frame.Width - margins.Left - width - margins.Right) > 2
                || Math.Abs(frame.Height - margins.Top - height - margins.Bottom) > 2;
            long now = Environment.TickCount64;
            if (!mismatched)
                _sizeMismatchSince = 0;
            else if (_sizeMismatchSince == 0)
                _sizeMismatchSince = now;
            return !mismatched || now - _sizeMismatchSince >= SizeMismatchGraceMs;
        }

        private IntPtr NextFrame()
        {
            IntPtr pool = ((IWinRTObject)_framePool!).NativeObject.ThisPtr;
            IntPtr frame;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)pool)[7])(pool, &frame));
            return frame;
        }

        private static CapturedFrame Describe(IntPtr frame, out long captured)
        {
            IntPtr surface;
            long time;
            SizeInt32 size;
            IntPtr* methods = *(IntPtr**)frame;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)methods[6])(frame, &surface));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)methods[7])(frame, &time));
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)methods[8])(frame, &size));
            captured = time;
            try
            {
                IntPtr texture = QueryAndCall(surface, DxgiInterfaceAccessIid, null, Texture2DIid);
                return new CapturedFrame(frame, texture, size.Width, size.Height, time / 10000.0);
            }
            finally
            {
                Marshal.Release(surface);
            }
        }

        private void RecreatePool()
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                _framePool!.Recreate(
                    _winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    _buffers,
                    new SizeInt32 { Width = _width, Height = _height }
                );
        }

        private static IntPtr QueryAndCall(IntPtr unknown, Guid interfaceId, IntPtr? handle, Guid resultId)
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in interfaceId, out IntPtr instance));
            try
            {
                IntPtr* vtable = *(IntPtr**)instance;
                IntPtr result;
                int hr = handle is not IntPtr window
                    ? ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[3])(instance, &resultId, &result)
                    : ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[3])(instance, window, &resultId, &result);
                Marshal.ThrowExceptionForHR(hr);
                return result;
            }
            finally
            {
                Marshal.Release(instance);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _closed = true;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                try
                {
                    if (_item != null)
                        _item.Closed -= Item_Closed;
                }
                catch { }
                try
                {
                    if (_framePool != null)
                        _framePool.FrameArrived -= FramePool_FrameArrived;
                }
                catch { }
                try
                {
                    _session?.Dispose();
                }
                catch { }
                try
                {
                    _framePool?.Dispose();
                }
                catch { }
            }
            try
            {
                _winrtDevice?.Dispose();
            }
            catch { }
            _session = null;
            _framePool = null;
            _item = null;
            _winrtDevice = null;
            _frameReady.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
