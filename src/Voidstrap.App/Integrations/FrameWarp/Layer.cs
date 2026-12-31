using System.Numerics;
using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe class Layer(NativeObject visual) : IDisposable
    {
        public IntPtr Address => visual.Address;

        public void Show(bool visible) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)visual[19])(Address, visible ? (byte)1 : (byte)0));

        public void Fade(float opacity) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, float, int>)visual[23])(Address, opacity));

        public void Resize(int width, int height) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Vector2, int>)visual[36])(Address, new Vector2(width, height)));

        public void Turn(in Matrix4x4 matrix) =>
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Matrix4x4, int>)visual[38])(Address, matrix));

        public void Dispose() => visual.Dispose();
    }
}
