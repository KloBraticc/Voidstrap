using System.Numerics;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpScreen : IDisposable
    {
        private readonly NativeObject _picture;
        private readonly NativeObject _worldPicture;
        private readonly NativeObject _frontPicture;
        private readonly Layer _base;
        private readonly Layer _world;
        private readonly Layer _front;
        private WarpOutput? _used;
        private int _margin;

        public WarpScreen(IntPtr window)
        {
            Compositor = new LayerCompositor(window);
            try
            {
                _picture = Compositor.CreatePicture();
                _worldPicture = Compositor.CreatePicture();
                _frontPicture = Compositor.CreatePicture();
                _base = Compositor.AddLayer(_picture);
                _world = Compositor.AddLayer(_worldPicture);
                _front = Compositor.AddLayer(_frontPicture);
                _world.Show(false);
                _front.Show(false);
                Use(null);
            }
            catch
            {
                Compositor.Dispose();
                throw;
            }
        }

        public LayerCompositor Compositor { get; }

        public void Resize(int width, int height, int margin)
        {
            _margin = margin;
            _base.Resize(width, height);
            _world.Resize(width + margin * 2, height + margin * 2);
            _front.Resize(width, height);
            _world.Turn(Matrix4x4.CreateTranslation(-margin, -margin, 0));
        }

        public void Show(bool visible) => Compositor.Show(visible);

        public void Fill(NativeObject? surface) => LayerCompositor.Fill(_picture, surface);

        public void Use(WarpOutput? output)
        {
            if (output == _used)
                return;
            _used = output;
            LayerCompositor.Fill(_worldPicture, output?.World.Surface(Compositor));
            LayerCompositor.Fill(_frontPicture, output?.Front.Surface(Compositor));
            _world.Show(output != null);
            _front.Show(output != null);
            _world.Turn(Matrix4x4.CreateTranslation(-_margin, -_margin, 0));
        }

        public void Turn(Matrix4x4 transform) => _world.Turn(Matrix4x4.CreateTranslation(-_margin, -_margin, 0) * transform);

        public void Dispose() => Compositor.Dispose();
    }
}
