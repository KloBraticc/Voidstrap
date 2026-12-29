using System.Numerics;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpEngine(ID3D11Device device, ID3D11DeviceContext context, IDXGIFactory2 factory, MousePath path) : IDisposable
    {
        private const int FramesPerSearch = 3;
        private const double LeastShift = 0.05;
        private const float WidestShift = 0.5f;
        private const int LayerSets = 3;

        private readonly FrameWarper _warper = new(device, context);
        private readonly LookTracker _tracker = new(path);
        private readonly CameraOrbit _orbit = new();
        private readonly LensTracker _lens = new();
        private readonly WarpLayers?[] _sets = new WarpLayers?[LayerSets];
        private WarpLayers? _drawn;
        private CameraHint _hint;
        private double _analysedMs;
        private int _untilSearch;
        private int _width;
        private int _height;

        public LookTracker Tracker => _tracker;

        public double Focal => _lens.Focal;

        public bool Ready => _tracker.Model.Ready;

        public bool Busy => _warper.Busy;

        public double AnalysedMs => _analysedMs;

        public WarpLayers? Layers { get; private set; }

        public void Resize(int width, int height, in WarpEffort effort)
        {
            _width = width;
            _height = height;
            _warper.Resize(width, height, effort);
            _lens.Resize(height);
            ReleaseLayers();
            for (int i = 0; i < LayerSets; i++)
                _sets[i] = new WarpLayers(factory, device, _warper.LayerWidth, _warper.LayerHeight);
            Restart();
        }

        public void Restart()
        {
            _warper.Reset();
            _orbit.Reset();
            _tracker.Restart(0);
            _untilSearch = 0;
            Layers = null;
        }

        public bool Push(ID3D11ShaderResourceView captured, int left, int top, double capturedMs, double nowMs)
        {
            WarpLayers? layers = Array.Find(_sets, set => set != Layers && set!.FreeMs <= nowMs);
            if (layers == null)
                return false;
            if (capturedMs - _analysedMs > LookTracker.LongestGapMs)
                Restart();
            _hint = _tracker.Expect(capturedMs, _orbit);
            bool search = _hint.Along == 0 || _untilSearch-- <= 0;
            if (search)
                _untilSearch = FramesPerSearch;
            _analysedMs = layers.FrameMs = capturedMs;
            _drawn = layers;
            if (!_warper.Push(captured, left, top, (float)Focal, _hint, search, _lens.Probe(_hint), layers))
                _tracker.Restart(capturedMs);
            return true;
        }

        public bool TryFinish(double nowMs)
        {
            if (!_warper.TryFinish((float)Focal, out CameraFit fit))
                return false;
            Layers = _drawn;
            double seconds = (_analysedMs - _tracker.FrameMs) / 1000;
            bool usable = fit.Sound && _tracker.FrameMs > 0 && seconds > 0;
            if (fit.Searched || !fit.Sound)
                _untilSearch = 0;
            _tracker.Add(_analysedMs, fit, _hint, nowMs);
            if (usable && !_tracker.Strange)
            {
                if (_hint.Along > 0)
                    _orbit.Add(fit.Turn, fit.Step, seconds);
                _lens.Add(fit, seconds * 1000);
            }
            return true;
        }

        public void Steer(in FramePlace shown, double nowMs, Span<Matrix4x4> world, Span<Matrix4x4> backdrop)
        {
            Turn(Aim(shown, nowMs), world);
            Turn(Aim(FramePlace.At(Layers!.FrameMs), nowMs), backdrop);
            _tracker.Note(shown, nowMs);
        }

        public Vector4 Between(double fromMs, double toMs) =>
            Ready && _tracker.FrameMs > 0 && fromMs >= _tracker.FrameMs - LookTracker.LongestGapMs ? new Vector4(Bounded(_tracker.Between(fromMs, toMs)), (float)Focal) : default;

        private Vector3 Aim(in FramePlace frame, double nowMs) => Ready ? Bounded(_tracker.Turn(_tracker.Ahead(frame, nowMs))) : Vector3.Zero;

        private Vector3 Bounded(Vector3 shift)
        {
            float size = shift.Length();
            return size * Focal < LeastShift ? Vector3.Zero : shift * Math.Min(1, WidestShift / size);
        }

        private void Turn(Vector3 shift, Span<Matrix4x4> strips)
        {
            float angle = shift.Length(), focal = (float)Focal, x = _width * 0.5f, y = _height * 0.5f;
            Quaternion turn = angle > 0 ? Quaternion.CreateFromAxisAngle(-shift / angle, angle) : Quaternion.Identity;
            Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(turn);
            Vector3 orbit = _orbit.Centre, step = orbit - Vector3.Transform(orbit, turn);
            var lens = new Matrix4x4(focal, 0, 0, 0, 0, focal, 0, 0, x, y, 1, 0, 0, 0, 0, 1);
            var ray = new Matrix4x4(1 / focal, 0, 0, 0, 0, 1 / focal, 0, 0, -x / focal, -y / focal, 1, 0, 0, 0, 0, 1);
            for (int i = 0; i < strips.Length; i++)
            {
                float top = (_height * i / (float)strips.Length - y) / focal, bottom = (_height * (i + 1) / (float)strips.Length - y) / focal;
                Vector3 plane = _warper.Profile.Plane(i, top, bottom);
                Matrix4x4 bent = rotation;
                (bent.M11, bent.M12, bent.M13) = (bent.M11 + plane.X * step.X, bent.M12 + plane.X * step.Y, bent.M13 + plane.X * step.Z);
                (bent.M21, bent.M22, bent.M23) = (bent.M21 + plane.Y * step.X, bent.M22 + plane.Y * step.Y, bent.M23 + plane.Y * step.Z);
                (bent.M31, bent.M32, bent.M33) = (bent.M31 + plane.Z * step.X, bent.M32 + plane.Z * step.Y, bent.M33 + plane.Z * step.Z);
                Matrix4x4 flat = ray * bent * lens;
                float share = 1 / flat.M33;
                strips[i] = new Matrix4x4(
                    flat.M11 * share, flat.M12 * share, 0, flat.M13 * share,
                    flat.M21 * share, flat.M22 * share, 0, flat.M23 * share,
                    0, 0, 1, 0,
                    flat.M31 * share, flat.M32 * share, 0, 1
                );
            }
        }

        public void Dispose()
        {
            ReleaseLayers();
            _warper.Dispose();
        }

        private void ReleaseLayers()
        {
            for (int i = 0; i < LayerSets; i++)
            {
                _sets[i]?.Dispose();
                _sets[i] = null;
            }
        }
    }
}
