using Voidstrap.Integrations.Overlays;
using Voidstrap.Integrations.RiShade;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpFeed : IDisposable
    {
        public const int Buffers = 7;
        private const int Copies = 3;

        private readonly ID3D11Device _device;
        private readonly IDXGIFactory2 _factory;
        private readonly WarpScreen _screen;
        private readonly GpuMark _mark;
        private readonly List<OutputImage> _copies = [];
        private CaptureDevice? _capture;
        private OutputImage? _shownCopy;
        private OutputImage? _drawing;
        private OutputImage? _drawn;

        public WarpFeed(ID3D11Device device, IDXGIFactory2 factory, WarpScreen screen)
        {
            _device = device;
            _factory = factory;
            _screen = screen;
            _mark = new GpuMark(device);
            _capture = CaptureDevice.TryCreate(device);
        }

        public ID3D11Device Source => _capture?.Device ?? _device;

        public CapturedFrame? Newest { get; private set; }

        public double ShownMs { get; private set; }

        public WaitHandle? Drawing => _drawing != null ? _mark.Reached : null;

        public void Add(CapturedFrame frame)
        {
            Newest?.Dispose();
            Newest = frame;
        }

        public ID3D11Texture2D? Read(CapturedFrame frame)
        {
            const string LOG_IDENT = "WarpFeed::Read";
            if (_capture == null)
                return frame.Open();
            try
            {
                return _capture.Read(frame, Buffers);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The frames of Roblox cannot be shared, Frame Warp captures them on the device it draws with from now on: " + ex.Message);
                Reset();
                _capture.Dispose();
                _capture = null;
                return null;
            }
        }

        public void Keep(CapturedFrame frame) => _capture?.Keep(frame);

        public bool ShowCopy(double freeMs)
        {
            if (_mark.TryTake())
            {
                _drawn = _drawing;
                _drawing = null;
            }
            if (_drawn == null)
                return ShownMs > 0;
            Leave(freeMs);
            _shownCopy = _drawn;
            _drawn = null;
            ShownMs = _shownCopy.Place.TimeMs;
            _screen.Fill(_shownCopy.Surface(_screen.Compositor));
            return true;
        }

        public OutputImage? BeginCopy(int width, int height, double nowMs)
        {
            if (_mark.Waiting || Newest == null || Newest.CapturedMs <= Math.Max(ShownMs, _drawn?.Place.TimeMs ?? 0))
                return null;
            OutputImage? free = _copies.Find(copy => copy != _shownCopy && copy != _drawn && copy.FreeMs <= nowMs);
            if (free == null && _copies.Count < Copies)
                _copies.Add(free = new OutputImage(_factory, _device, width, height, 2));
            return free;
        }

        public void SendCopy(OutputImage copy)
        {
            copy.Chain.Present(0, PresentFlags.None);
            _mark.Send();
            copy.Place = FramePlace.At(Newest!.CapturedMs);
            _drawing = copy;
        }

        public void Rest(double freeMs)
        {
            Leave(freeMs);
            _drawing = _drawn = null;
            ShownMs = 0;
        }

        public void Retire() => _capture?.Free();

        public void Reset()
        {
            _screen.Fill(null);
            Leave(0);
            Newest?.Dispose();
            Newest = null;
            _drawing = _drawn = null;
            ShownMs = 0;
            foreach (OutputImage copy in _copies)
                copy.Dispose();
            _copies.Clear();
            _capture?.Clear();
        }

        public void Dispose()
        {
            Reset();
            _capture?.Dispose();
            _mark.Dispose();
        }

        private void Leave(double freeMs)
        {
            _shownCopy?.FreeMs = freeMs;
            _shownCopy = null;
        }
    }
}
