using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe partial class DirectSurfaces : IDisposable
    {
        private static readonly Guid FactoryId = new("8FB37B58-1D74-4F64-A49C-1F97A80A2EC0");

        private readonly Dictionary<IntPtr, DirectSurface> _surfaces = [];
        private readonly LayerCompositor _compositor;
        private readonly NativeObject _manager;
        private Interop.RECT _area;

        [LibraryImport("dcomp.dll")]
        private static partial int CreatePresentationFactory(IntPtr device, in Guid interfaceId, out IntPtr factory);

        private DirectSurfaces(LayerCompositor compositor, NativeObject manager)
        {
            _compositor = compositor;
            _manager = manager;
        }

        public static DirectSurfaces? TryCreate(ID3D11Device device, LayerCompositor compositor)
        {
            const string LOG_IDENT = "DirectSurfaces::TryCreate";
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                return null;
            try
            {
                Marshal.ThrowExceptionForHR(CreatePresentationFactory(device.NativePointer, in FactoryId, out IntPtr address));
                using var factory = new NativeObject(address);
                bool supported = ((delegate* unmanaged[Stdcall]<IntPtr, byte>)factory[3])(address) != 0;
                return supported ? new DirectSurfaces(compositor, factory.Get(5)) : null;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Windows cannot show the frames of Roblox directly: " + ex.Message);
                return null;
            }
        }

        public NativeObject Show(IntPtr texture, in Interop.RECT area, int most)
        {
            bool known = _surfaces.TryGetValue(texture, out DirectSurface? surface);
            if (!area.Equals(_area) || !known && _surfaces.Count >= most)
            {
                Clear();
                known = false;
            }
            if (!known)
                _surfaces.Add(texture, surface = new DirectSurface(_manager, _compositor, texture, _area = area));
            return surface!.Picture!;
        }

        public void Clear()
        {
            foreach (DirectSurface surface in _surfaces.Values)
                surface.Dispose();
            _surfaces.Clear();
        }

        public void Dispose()
        {
            Clear();
            _manager.Dispose();
        }
    }
}
