using System.Numerics;
using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameGeneration
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionParams
    {
        public Vector4 Work;
        public Vector4 Level;
        public Vector4 Grid;
        public Vector4 Args;
        public Moments Moments;
    }
}
