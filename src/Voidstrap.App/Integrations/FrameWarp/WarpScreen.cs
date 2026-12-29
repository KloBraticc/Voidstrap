using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpScreen : IDisposable
    {
        private const int Overlap = 1;

        private readonly NativeObject _picture;
        private readonly NativeObject _filling;
        private readonly NativeObject _backdrop;
        private readonly NativeObject _worldMask;
        private readonly NativeObject _frontMask;
        private readonly Layer _base;
        private readonly Layer _fill;
        private readonly Layer[] _backs = new Layer[DepthProfile.Strips];
        private readonly Layer[] _worlds = new Layer[DepthProfile.Strips];
        private readonly Layer _front;
        private Matrix4x4 _inset;
        private Matrix4x4 _fillInset;
        private int _width;
        private int _height;
        private WarpLayers? _layers;

        public WarpScreen(IntPtr window)
        {
            Compositor = new LayerCompositor(window);
            try
            {
                _picture = Compositor.CreatePicture();
                _filling = Compositor.CreatePicture();
                _backdrop = Compositor.CreatePicture();
                _worldMask = Compositor.CreatePicture();
                _frontMask = Compositor.CreatePicture();
                _base = Compositor.AddLayer(_picture);
                _fill = Compositor.AddLayer(_filling);
                NativeObject world = Compositor.CreateMasked(_picture, _worldMask);
                for (int i = 0; i < DepthProfile.Strips; i++)
                    _backs[i] = Compositor.AddLayer(_backdrop);
                for (int i = 0; i < DepthProfile.Strips; i++)
                    _worlds[i] = Compositor.AddLayer(world);
                _front = Compositor.AddLayer(Compositor.CreateMasked(_picture, _frontMask));
                Use(null, 0);
            }
            catch
            {
                Compositor.Dispose();
                throw;
            }
        }

        public LayerCompositor Compositor { get; }

        public void Resize(int width, int height)
        {
            int guardX = FrameWarper.Guard(width), guardY = FrameWarper.Guard(height), fillX = FrameFill.Guard(width), fillY = FrameFill.Guard(height);
            (_width, _height) = (width, height);
            _inset = Matrix4x4.CreateTranslation(-guardX, -guardY, 0);
            _fillInset = Matrix4x4.CreateTranslation(-fillX, -fillY, 0);
            _base.Resize(width, height);
            _fill.Resize(width + fillX * 2, height + fillY * 2);
            _front.Resize(width, height);
            for (int i = 0; i < DepthProfile.Strips; i++)
            {
                bool first = i == 0, last = i == DepthProfile.Strips - 1;
                int top = height * i / DepthProfile.Strips, below = height - height * (i + 1) / DepthProfile.Strips;
                _worlds[i].Resize(width, height);
                using (NativeObject clip = Compositor.CreateClip(top, last ? 0 : below - Overlap))
                    _worlds[i].Crop(clip);
                _backs[i].Resize(width + guardX * 2, height + guardY * 2);
                using (NativeObject clip = Compositor.CreateClip(first ? 0 : top + guardY, last ? 0 : below + guardY - Overlap))
                    _backs[i].Crop(clip);
            }
        }

        public void Show(bool visible) => Compositor.Show(visible);

        public void Fill(NativeObject? surface) => LayerCompositor.Fill(_picture, surface);

        public void Use(WarpLayers? layers, double freeMs)
        {
            _layers?.FreeMs = freeMs;
            layers?.FreeMs = double.PositiveInfinity;
            _layers = layers;
            LayerCompositor.Fill(_filling, layers?.Fill.Surface(Compositor));
            LayerCompositor.Fill(_backdrop, layers?.Backdrop.Surface(Compositor));
            LayerCompositor.Fill(_worldMask, layers?.World.Surface(Compositor));
            LayerCompositor.Fill(_frontMask, layers?.Front.Surface(Compositor));
            _fill.Show(layers != null);
            _front.Show(layers != null);
            foreach (Layer layer in _backs)
                layer.Show(layers != null);
            foreach (Layer layer in _worlds)
                layer.Show(layers != null);
        }

        public void Turn(ReadOnlySpan<Matrix4x4> world, ReadOnlySpan<Matrix4x4> backdrop)
        {
            _fill.Turn(_fillInset * FrameFill.Cover(backdrop, _width, _height));
            for (int i = 0; i < DepthProfile.Strips; i++)
            {
                _worlds[i].Turn(world[i]);
                _backs[i].Turn(_inset * backdrop[i]);
            }
        }

        public void Dispose() => Compositor.Dispose();
    }
}
