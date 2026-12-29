using System.Runtime.InteropServices;
using Interop = Voidstrap.Integrations.AntiAliasing.AntiAliasingInterop;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed unsafe partial class LayerCompositor : IDisposable
    {
        private const string ClassName = "Windows.UI.Composition.Compositor";
        private const int OwnThread = 2;
        private const int LinearSampling = 1;
        private const int FillStretch = 1;
        private const int HardEdges = 2;
        private const int Completed = 1;
        private const long LongestShutdownMs = 500;

        private static readonly Guid CompositorId = new("B403CA50-7F8C-4E83-985F-CC45060036D8");
        private static readonly Guid MaskCompositorId = new("735081DC-5E24-45DA-A38F-E32CC349A9A0");
        private static readonly Guid WindowInteropId = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
        private static readonly Guid SurfaceInteropId = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
        private static readonly Guid TargetId = new("A1BEA8BA-D726-4663-8129-6B5E7927FFA6");
        private static readonly Guid VisualId = new("117E202D-A859-4C89-873B-C2AA566788E3");
        private static readonly Guid BrushId = new("AB0D7608-30C0-40E9-B568-B60A6BD1FB46");
        private static readonly Guid ClipId = new("1CCD2A52-CFC7-4ACE-9983-146BB8EB6A3C");
        private static readonly Guid AsyncInfoId = new("00000036-0000-0000-C000-000000000046");

        private readonly List<IDisposable> _owned = [];
        private readonly NativeObject _queue;
        private readonly NativeObject _compositor;
        private readonly NativeObject _maskCompositor;
        private readonly NativeObject _surfaceInterop;
        private readonly NativeObject _layers;
        private readonly Layer _root;

        [StructLayout(LayoutKind.Sequential)]
        private struct QueueOptions
        {
            public int Size;
            public int Thread;
            public int Apartment;
        }

        [LibraryImport("CoreMessaging.dll")]
        private static partial int CreateDispatcherQueueController(QueueOptions options, out IntPtr controller);

        [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int WindowsCreateString(string text, int length, out IntPtr result);

        [LibraryImport("combase.dll")]
        private static partial int WindowsDeleteString(IntPtr text);

        [LibraryImport("combase.dll")]
        private static partial int RoActivateInstance(IntPtr className, out IntPtr instance);

        public LayerCompositor(IntPtr window)
        {
            var options = new QueueOptions { Size = sizeof(QueueOptions), Thread = OwnThread };
            Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out IntPtr queue));
            _queue = new NativeObject(queue);
            try
            {
                using (NativeObject instance = Activate())
                    _compositor = Own(instance.As(CompositorId));
                _maskCompositor = Own(_compositor.As(MaskCompositorId));
                _surfaceInterop = Own(_compositor.As(SurfaceInteropId));
                using NativeObject container = _compositor.Get(9);
                _layers = Own(container.Get(6));
                _root = Own(new Layer(container.As(VisualId)));
                Attach(window);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Show(bool visible) => _root.Show(visible);

        public Layer AddLayer(NativeObject brush)
        {
            using NativeObject sprite = _compositor.Get(22), paint = brush.As(BrushId);
            sprite.Set(7, paint.Address);
            NativeObject visual = sprite.As(VisualId);
            var layer = Own(new Layer(visual));
            visual.Set(11, HardEdges);
            _layers.Set(9, visual.Address);
            return layer;
        }

        public NativeObject CreatePicture()
        {
            NativeObject brush = Own(_compositor.Get(23));
            brush.Set(7, LinearSampling);
            brush.Set(11, FillStretch);
            return brush;
        }

        public NativeObject CreateMasked(NativeObject picture, NativeObject mask)
        {
            using NativeObject source = picture.As(BrushId), shape = mask.As(BrushId);
            NativeObject brush = Own(_maskCompositor.Get(13));
            brush.Set(7, shape.Address);
            brush.Set(9, source.Address);
            return brush;
        }

        public NativeObject CreateSurface(IntPtr handle) => _surfaceInterop.Get(3, handle);

        public NativeObject CreateChainSurface(IntPtr chain) => _surfaceInterop.Get(4, chain);

        public NativeObject CreateClip(float top, float bottom)
        {
            IntPtr result;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, float, float, float, float, IntPtr*, int>)_compositor[16];
            Marshal.ThrowExceptionForHR(create(_compositor.Address, 0, top, 0, bottom, &result));
            using var clip = new NativeObject(result);
            return clip.As(ClipId);
        }

        public static void Fill(NativeObject picture, NativeObject? surface) => picture.Set(13, surface?.Address ?? IntPtr.Zero);

        public static void Commit()
        {
            while (Interop.PeekMessageW(out Interop.MSG message, IntPtr.Zero, 0, 0, Interop.PM_REMOVE))
            {
                Interop.TranslateMessage(ref message);
                Interop.DispatchMessageW(ref message);
            }
        }

        public void Dispose()
        {
            for (int i = _owned.Count - 1; i >= 0; i--)
                _owned[i].Dispose();
            _owned.Clear();
            using (NativeObject shutdown = _queue.Get(7), progress = shutdown.As(AsyncInfoId))
            {
                long started = Environment.TickCount64;
                while (progress.GetNumber(7) != Completed && Environment.TickCount64 - started < LongestShutdownMs)
                    Commit();
            }
            _queue.Dispose();
        }

        private void Attach(IntPtr window)
        {
            using NativeObject interop = _compositor.As(WindowInteropId);
            IntPtr result;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)interop[3];
            Marshal.ThrowExceptionForHR(create(interop.Address, window, 0, &result));
            using var created = new NativeObject(result);
            Own(created.As(TargetId)).Set(7, _root.Address);
        }

        private static NativeObject Activate()
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(ClassName, ClassName.Length, out IntPtr name));
            try
            {
                Marshal.ThrowExceptionForHR(RoActivateInstance(name, out IntPtr instance));
                return new NativeObject(instance);
            }
            finally
            {
                _ = WindowsDeleteString(name);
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
