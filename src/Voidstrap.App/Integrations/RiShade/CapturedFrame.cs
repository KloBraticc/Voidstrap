using System.Runtime.InteropServices;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.RiShade
{
    internal sealed unsafe class CapturedFrame : IDisposable
    {
        private static readonly Guid ClosableId = new("30D5A829-7FA4-4026-83BB-D75BAE4EA99E");

        private readonly IntPtr _frame;
        private int _users = 1;

        public CapturedFrame(IntPtr frame, IntPtr texture, int width, int height, double capturedMs)
        {
            _frame = frame;
            Texture = texture;
            Width = width;
            Height = height;
            CapturedMs = capturedMs;
        }

        public IntPtr Texture { get; }

        public int Width { get; }

        public int Height { get; }

        public double CapturedMs { get; }

        public ID3D11Texture2D Open()
        {
            Marshal.AddRef(Texture);
            return new ID3D11Texture2D(Texture);
        }

        public CapturedFrame Share()
        {
            _users++;
            return this;
        }

        public void Dispose()
        {
            if (--_users != 0)
                return;
            Marshal.Release(Texture);
            if (Marshal.QueryInterface(_frame, in ClosableId, out IntPtr closable) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)closable)[6])(closable);
                Marshal.Release(closable);
            }
            Marshal.Release(_frame);
        }
    }
}
