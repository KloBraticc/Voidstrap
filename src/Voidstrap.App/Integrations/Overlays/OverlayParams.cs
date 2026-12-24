using System.Numerics;
using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Overlays
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct OverlayParams
    {
        public Vector4 Dims;
        public Vector4 SrcRect;
        public Vector4 Interp;
        public Vector4 Extra;
        public Vector4 Extra2;
    }
}
