using System.Numerics;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpScreen : IDisposable
    {
        private const int Pictures = 3;

        private readonly IDCompositionVisual _root;
        private readonly IDCompositionVisual _world;
        private readonly IDCompositionVisual _front;
        private readonly IDCompositionMatrixTransform3D _turn;
        private readonly IDCompositionEffectGroup _effect;
        private readonly WarpPicture[] _pictures = new WarpPicture[Pictures];
        private Matrix4x4 _matrix;

        public WarpScreen(IDXGIFactory2 factory, ID3D11Device device, IDCompositionDevice composition, IDCompositionVisual root, int width, int height)
        {
            _root = root;
            _world = composition.CreateVisual();
            _front = composition.CreateVisual();
            composition.CreateMatrixTransform3D(out _turn).CheckError();
            composition.CreateEffectGroup(out _effect).CheckError();
            _effect.SetTransform3D(_turn);
            _world.SetEffect(_effect);
            _world.SetBitmapInterpolationMode(BitmapInterpolationMode.Linear);
            _world.SetBorderMode(BorderMode.Hard);
            _root.AddVisual(_world, true, null);
            _root.AddVisual(_front, true, _world);
            int worldWidth = width + FrameWarper.Guard(width) * 2, worldHeight = height + FrameWarper.Guard(height) * 2;
            for (int i = 0; i < Pictures; i++)
            {
                var world = new OutputImage(factory, device, worldWidth, worldHeight, 2);
                _pictures[i] = new WarpPicture(world, new OutputImage(factory, device, width, height, 2, AlphaMode.Premultiplied));
            }
        }

        public WarpPicture? Shown { get; private set; }

        public WarpPicture? Finished { get; set; }

        public WarpPicture? Free(double nowMs) => Array.Find(_pictures, picture => picture != Shown && picture != Finished && picture.LeftMs < nowMs);

        public bool Turn(in Matrix4x4 matrix)
        {
            if (matrix == _matrix)
                return false;
            _matrix = matrix;
            _turn.SetMatrix(ref _matrix);
            return true;
        }

        public void Show(WarpPicture picture, double leftMs)
        {
            if (Shown != null)
                Shown.LeftMs = leftMs;
            Shown = picture;
            Finished = null;
            _world.SetContent(picture.World.Chain);
            _front.SetContent(picture.Front.Chain);
        }

        public void Hide(double leftMs)
        {
            if (Shown == null)
                return;
            Shown.LeftMs = leftMs;
            Shown = Finished = null;
            _world.SetContent(null!);
            _front.SetContent(null!);
        }

        public void Dispose()
        {
            _root.RemoveAllVisuals();
            _world.Dispose();
            _front.Dispose();
            _effect.Dispose();
            _turn.Dispose();
            foreach (WarpPicture picture in _pictures)
                picture?.Dispose();
        }
    }
}
