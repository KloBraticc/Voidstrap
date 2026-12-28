using System.Numerics;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpEngine(ID3D11Device device, ID3D11DeviceContext context, MousePath path) : IDisposable
    {
        private const int FramesPerSearch = 3;
        private const double LeastShift = 0.05;
        private const double MostParallax = 4;
        private const float WidestShift = 0.5f;

        private readonly FrameWarper _warper = new(device, context);
        private readonly LookTracker _tracker = new(path);
        private readonly CameraOrbit _orbit = new();
        private readonly LensTracker _lens = new();
        private CameraHint _hint;
        private double _analysedMs;
        private int _untilSearch;
        private int _width;
        private int _height;

        public LookTracker Tracker => _tracker;

        public double Focal => _lens.Focal;

        public bool Ready => _tracker.Model.Ready;

        public bool Busy => _warper.Busy;

        public void Resize(int width, int height, int workPixels)
        {
            _width = width;
            _height = height;
            _warper.Resize(width, height, workPixels);
            _lens.Resize(height);
            Restart();
        }

        public void Restart()
        {
            _warper.Reset();
            _orbit.Reset();
            _tracker.Restart(0);
            _untilSearch = 0;
        }

        public void Push(ID3D11ShaderResourceView? previous, ID3D11ShaderResourceView current, double capturedMs)
        {
            if (capturedMs - _analysedMs > LookTracker.LongestGapMs)
            {
                Restart();
                previous = null;
            }
            _tracker.Lens = _lens.Scale;
            _hint = previous == null ? default : _tracker.Expect(capturedMs, _orbit);
            bool search = _hint.Along == 0 || _untilSearch-- <= 0;
            if (search)
                _untilSearch = FramesPerSearch;
            _analysedMs = capturedMs;
            if (!_warper.Push(previous, current, (float)Focal, _hint, search, _lens.Probe(_hint)))
                _tracker.Restart(capturedMs);
        }

        public bool TryFinish(double nowMs)
        {
            if (!_warper.TryFinish(out CameraFit fit))
                return false;
            double seconds = (_analysedMs - _tracker.FrameMs) / 1000;
            bool usable = fit.Sound && _tracker.FrameMs > 0 && seconds > 0;
            if (fit.Searched || !fit.Sound)
                _untilSearch = 0;
            _tracker.Add(_analysedMs, fit, _hint, nowMs);
            if (usable)
            {
                _orbit.Add(fit.Turn, fit.Step, seconds);
                _lens.Add(fit, _tracker.ImpliedLens);
                _tracker.Lens = _lens.Scale;
            }
            return true;
        }

        public Vector3 Aim(double frameMs, double nowMs, double soonMs = 0)
        {
            Vector3 shift = Ready ? _tracker.Turn(_tracker.Ahead(frameMs, nowMs, soonMs)) : Vector3.Zero;
            float size = shift.Length();
            return size * Focal < LeastShift ? Vector3.Zero : shift * Math.Min(1, WidestShift / size);
        }

        public void Render(ID3D11ShaderResourceView frame, WarpPicture picture)
        {
            var newer = picture.FrameMs > _analysedMs ? new Vector4(_tracker.Turn(_tracker.Between(_analysedMs, picture.FrameMs)), 1) : default;
            _warper.Render(frame, (float)Focal, picture.Shift, _orbit.Centre, newer, picture);
        }

        public bool Strays(Vector3 drawn, Vector3 wanted)
        {
            double gap = (wanted - drawn).Length() * Focal;
            return gap * Math.Min(1, _orbit.Centre.Length()) > MostParallax || gap > FrameWarper.Guard(_height) / 2;
        }

        public Matrix4x4 Steer(Vector3 drawn, Vector3 wanted)
        {
            Matrix4x4 turn = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(Rotation(wanted)) * Rotation(drawn));
            float focal = (float)Focal, near = 1 / focal, x = _width * 0.5f, y = _height * 0.5f;
            var ray = new Matrix4x4(near, 0, 0, 0, 0, near, 0, 0, 0, 0, 0, 0, -(FrameWarper.Guard(_width) + x) * near, -(FrameWarper.Guard(_height) + y) * near, 1, 0);
            var lens = new Matrix4x4(focal, 0, 0, 0, 0, focal, 0, 0, x, y, 0, 1, 0, 0, 0, 0);
            return ray * turn * lens with { M33 = 1 };
        }

        public void Dispose() => _warper.Dispose();

        private static Quaternion Rotation(Vector3 turn)
        {
            float angle = turn.Length();
            return angle > 0 ? Quaternion.CreateFromAxisAngle(turn / angle, angle) : Quaternion.Identity;
        }
    }
}
