using System.Runtime.InteropServices;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe partial class DirectSurface : IDisposable
    {
        private const uint AllAccess = 3;
        private const int IgnoreAlpha = 3;

        private readonly IntPtr _texture;
        private readonly IntPtr _handle;
        private readonly NativeObject? _buffer;
        private readonly NativeObject? _surface;

        [LibraryImport("dcomp.dll")]
        private static partial int DCompositionCreateSurfaceHandle(uint access, IntPtr security, out IntPtr handle);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseHandle(IntPtr handle);

        public DirectSurface(NativeObject manager, LayerCompositor compositor, IntPtr texture, Interop.RECT area)
        {
            _texture = texture;
            Marshal.AddRef(texture);
            try
            {
                Marshal.ThrowExceptionForHR(DCompositionCreateSurfaceHandle(AllAccess, IntPtr.Zero, out _handle));
                _buffer = manager.Get(3, texture);
                _surface = manager.Get(4, _handle);
                _surface.Set(6, IgnoreAlpha);
                _surface.Set(7, (IntPtr)(&area));
                _surface.Set(4, _buffer.Address);
                manager.Call(9);
                Picture = compositor.CreateSurface(_handle);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public NativeObject? Picture { get; }

        public void Dispose()
        {
            Picture?.Dispose();
            _surface?.Dispose();
            _buffer?.Dispose();
            if (_handle != IntPtr.Zero)
                CloseHandle(_handle);
            Marshal.Release(_texture);
        }
    }
}
