using System.Numerics;
using Voidstrap.Integrations.Overlays;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpScreen : IDisposable
    {
        private readonly NativeObject _picture;
        private readonly NativeObject _worldPicture;
        private readonly NativeObject _frontPicture;
        private readonly NativeObject _backPicture;
        private readonly Layer _base;
        private readonly Layer _under;
        private readonly Layer _back;
        private readonly Layer _front;
        private readonly List<Layer> _worlds = [];
        private WarpOutput? _used;
        private int _width;
        private int _height;
        private int _margin;
        private int _shown;
        private Backdrop _around;

        public WarpScreen(IntPtr window)
        {
            Compositor = new LayerCompositor(window);
            try
            {
                _picture = Compositor.CreatePicture();
                _worldPicture = Compositor.CreatePicture();
                _frontPicture = Compositor.CreatePicture();
                _backPicture = Compositor.CreatePicture();
                _base = Compositor.AddLayer(_picture);
                _under = Compositor.AddLayer(_backPicture);
                _back = Compositor.AddLayer(_backPicture);
                _under.Show(false);
                _back.Show(false);
                _front = Compositor.AddLayer(_frontPicture);
                AddWorld();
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
            (_width, _height, _margin) = (width, height, margin);
            _base.Resize(width, height);
            _around = Backdrop.Around(width, height);
            _back.Resize(width + _around.MarginX * 2, height + _around.MarginY * 2);
            _under.Resize(width + _around.MarginX * 2, height + _around.MarginY * 2);
            _under.Turn(Matrix4x4.CreateTranslation(-_around.MarginX, -_around.MarginY, 0));
            _front.Resize(width, height);
            foreach (Layer world in _worlds)
                Fit(world);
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
            LayerCompositor.Fill(_backPicture, output?.Back.Surface(Compositor));
            _back.Show(output != null);
            _under.Show(output != null);
            _front.Show(output != null);
            ShowWorlds(output != null ? 1 : 0);
            _worlds[0].Turn(Matrix4x4.CreateTranslation(-_margin, -_margin, 0));
        }

        public void Turn(ReadOnlySpan<Matrix4x4> transforms)
        {
            while (_worlds.Count < transforms.Length)
                AddWorld();
            Matrix4x4 place = Matrix4x4.CreateTranslation(-_margin, -_margin, 0);
            _back.Turn(Matrix4x4.CreateTranslation(-_around.MarginX, -_around.MarginY, 0) * transforms[0]);
            for (int i = 0; i < transforms.Length; i++)
                _worlds[i].Turn(place * transforms[i]);
            ShowWorlds(transforms.Length);
        }

        private void ShowWorlds(int count)
        {
            for (int i = Math.Min(count, _shown); i < Math.Max(count, _shown); i++)
                _worlds[i].Show(i < count);
            _shown = count;
        }

        private void AddWorld()
        {
            Layer world = Compositor.AddLayer(_worldPicture, _front);
            world.Show(false);
            world.Fade(1f / (_worlds.Count + 1));
            _worlds.Add(world);
            Fit(world);
        }

        private void Fit(Layer world)
        {
            world.Resize(_width + _margin * 2, _height + _margin * 2);
            world.Turn(Matrix4x4.CreateTranslation(-_margin, -_margin, 0));
        }

        public void Dispose() => Compositor.Dispose();
    }
}
