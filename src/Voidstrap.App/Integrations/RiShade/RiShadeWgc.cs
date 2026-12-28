using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Voidstrap.Integrations.AntiAliasing;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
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
        private const int BufferCount = 3;
        private const long SizeMismatchGraceMs = 500;
        private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid Texture2DIid = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
        private static readonly Guid CaptureItemInteropIid = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        private static readonly Guid DxgiInterfaceAccessIid = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        private static readonly Guid ClosableIid = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");
        private static readonly bool SupportsMinUpdateInterval =
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100)
            && ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval");

        [LibraryImport("d3d11.dll")]
        private static partial int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

        private readonly AutoResetEvent _frameReady = new(false);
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
        private IntPtr _held;
        private IntPtr _read;

        public bool IsClosed => _closed;

        public bool HoldsFrame => _held != IntPtr.Zero;

        public WaitHandle FrameReady => _frameReady;

        public static RiShadeWgc? TryCreate(ID3D11Device device, IntPtr targetHwnd)
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                return null;
            var wgc = new RiShadeWgc();
            try
            {
                if (wgc.Initialize(device, targetHwnd))
                    return wgc;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Window capture unavailable, falling back to monitor capture: " + ex.Message);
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
                BufferCount,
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
                App.Logger.WriteLine(LOG_IDENT, "Window capture stays at the default frame rate: " + ex.Message);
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

        public bool TryCopyFrame(
            ID3D11DeviceContext context,
            ID3D11Texture2D? destination,
            int width,
            int height,
            in AntiAliasingInterop.RECT margins,
            out double capturedMs
        )
        {
            if (!TryHoldFrame(out capturedMs))
                return false;
            bool copied = destination == null || ReadFrame(context, destination, width, height, margins);
            ReleaseFrames();
            return copied;
        }

        public bool TryHoldFrame(out double capturedMs)
        {
            capturedMs = 0;
            while (!_closed && TakeFrame() is IntPtr frame && frame != IntPtr.Zero)
            {
                IntPtr unwanted = frame;
                try
                {
                    long captured;
                    SizeInt32 size;
                    IntPtr* methods = *(IntPtr**)frame;
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)methods[7])(frame, &captured));
                    Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, SizeInt32*, int>)methods[8])(frame, &size));
                    if (captured <= _lastCaptured)
                        continue;
                    _lastCaptured = captured;
                    if (size.Width != _width || size.Height != _height)
                    {
                        ResizePool(size);
                        return false;
                    }
                    (unwanted, _held) = (_held, frame);
                    capturedMs = captured / 10000.0;
                    return true;
                }
                finally
                {
                    CloseFrame(unwanted);
                }
            }
            return false;
        }

        public bool ReadFrame(ID3D11DeviceContext context, ID3D11Texture2D destination, int width, int height, in AntiAliasingInterop.RECT margins)
        {
            FinishReading();
            (_read, _held) = (_held, IntPtr.Zero);
            return CopySurface(_read, context, destination, width, height, margins);
        }

        public void FinishReading()
        {
            CloseFrame(_read);
            _read = IntPtr.Zero;
        }

        private void ReleaseFrames()
        {
            FinishReading();
            CloseFrame(_held);
            _held = IntPtr.Zero;
        }

        private IntPtr TakeFrame()
        {
            IntPtr pool = ((IWinRTObject)_framePool!).NativeObject.ThisPtr;
            IntPtr frame;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)pool)[7])(pool, &frame));
            return frame;
        }

        private static void CloseFrame(IntPtr frame)
        {
            if (frame == IntPtr.Zero)
                return;
            if (Marshal.QueryInterface(frame, in ClosableIid, out IntPtr closable) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)closable)[6])(closable);
                Marshal.Release(closable);
            }
            Marshal.Release(frame);
        }

        private void ResizePool(SizeInt32 size)
        {
            _width = Math.Max(16, size.Width);
            _height = Math.Max(16, size.Height);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                _framePool!.Recreate(
                    _winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    BufferCount,
                    new SizeInt32 { Width = _width, Height = _height }
                );
        }

        private bool CopySurface(
            IntPtr frame,
            ID3D11DeviceContext context,
            ID3D11Texture2D destination,
            int width,
            int height,
            in AntiAliasingInterop.RECT margins
        )
        {
            bool mismatched =
                Math.Abs(_width - margins.Left - width - margins.Right) > 2
                || Math.Abs(_height - margins.Top - height - margins.Bottom) > 2;
            long now = Environment.TickCount64;
            if (!mismatched)
                _sizeMismatchSince = 0;
            else if (_sizeMismatchSince == 0)
                _sizeMismatchSince = now;
            if (mismatched && now - _sizeMismatchSince < SizeMismatchGraceMs)
                return false;

            IntPtr surface;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)frame)[6])(frame, &surface));
            try
            {
                using var texture = new ID3D11Texture2D(QueryAndCall(surface, DxgiInterfaceAccessIid, null, Texture2DIid));
                int right = Math.Min(margins.Left + width, _width), bottom = Math.Min(margins.Top + height, _height);
                var box = new Box(margins.Left, margins.Top, 0, right, bottom, 1);
                context.CopySubresourceRegion(destination, 0, 0, 0, 0, texture, 0, box);
            }
            finally
            {
                Marshal.Release(surface);
            }
            return true;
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
            ReleaseFrames();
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
