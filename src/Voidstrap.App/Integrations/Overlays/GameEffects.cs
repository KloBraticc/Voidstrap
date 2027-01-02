using System.Runtime.InteropServices;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class GameEffects : IDisposable
    {
        private const string Library = "voidfx";
        private const int TextCapacity = 256;
        private const int AutomaticDetail = -1;

        [StructLayout(LayoutKind.Sequential)]
        private struct Request
        {
            public IntPtr Source;
            public IntPtr Target;
            public int Left;
            public int Top;
            public int Width;
            public int Height;
            public int Smoothing;
            public int Blur;
            public double TimeMs;
        }

        private IntPtr _engine;

        public GameEffects(ID3D11Device device, ID3D11DeviceContext context)
        {
            _engine = Open(device.NativePointer, context.NativePointer, AutomaticDetail);
            if (_engine == IntPtr.Zero)
                throw new InvalidOperationException("The effects could not start: " + Read(Detail));
        }

        public int Smoothing { get; set; }

        public int Blur { get; set; }

        public string About => Read((text, size) => Describe(_engine, text, size));

        public void Draw(ID3D11Texture2D source, ID3D11RenderTargetView target, int left, int top, int width, int height, double timeMs)
        {
            var request = new Request
            {
                Source = source.NativePointer,
                Target = target.NativePointer,
                Left = left,
                Top = top,
                Width = width,
                Height = height,
                Smoothing = Smoothing,
                Blur = Blur,
                TimeMs = timeMs,
            };
            if (Draw(_engine, in request) == 0)
                throw new InvalidOperationException("The effects could not draw: " + Read(Detail));
        }

        public void Dispose()
        {
            Close(_engine);
            _engine = IntPtr.Zero;
        }

        private static string Read(Action<byte[], int> fill)
        {
            byte[] text = new byte[TextCapacity];
            fill(text, text.Length);
            return Encoding.UTF8.GetString(text, 0, Math.Max(0, Array.IndexOf(text, (byte)0)));
        }

        [LibraryImport(Library, EntryPoint = "voidfx_open")]
        private static partial IntPtr Open(IntPtr device, IntPtr context, int detail);

        [LibraryImport(Library, EntryPoint = "voidfx_close")]
        private static partial void Close(IntPtr engine);

        [LibraryImport(Library, EntryPoint = "voidfx_draw")]
        private static partial int Draw(IntPtr engine, in Request request);

        [LibraryImport(Library, EntryPoint = "voidfx_about")]
        private static partial void Describe(IntPtr engine, [Out] byte[] text, int capacity);

        [LibraryImport(Library, EntryPoint = "voidfx_detail")]
        private static partial void Detail([Out] byte[] text, int capacity);
    }
}
