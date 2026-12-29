using System.Numerics;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpEngine : IDisposable
    {
        public const int Kept = 4;

        private const int FramesPerSearch = 3;
        private const double LeastShift = 0.05;
        private const float WidestShift = 0.7f;

        private readonly FrameWarper _warper;
        private readonly WarpPainter _painter;
        private readonly LookTracker _tracker;
        private readonly CameraOrbit _orbit = new();
        private readonly LensTracker _lens = new();
        private readonly WarpPicture[] _pictures = new WarpPicture[Kept];
        private CameraHint _hint;
        private double _analysedMs;
        private int _untilSearch;
        private int _newest;
        private int _known;
        private int _width;
        private int _height;

        public WarpEngine(ID3D11Device device, ID3D11DeviceContext context, MousePath path)
        {
            _warper = new FrameWarper(device, context);
            _painter = new WarpPainter(_warper.Gpu);
            _tracker = new LookTracker(path);
        }

        public LookTracker Tracker => _tracker;

        public double Focal => _lens.Focal;

        public bool Ready => _tracker.Model.Ready;

        public bool Busy => _warper.Busy;

        public double AnalysedMs => _analysedMs;

        public int Known => _known;

        public void Resize(int width, int height, in WarpEffort effort)
        {
            _width = width;
            _height = height;
            _warper.Resize(width, height, effort);
            _lens.Resize(height);
            Release();
            for (int i = 0; i < Kept; i++)
                _pictures[i] = new WarpPicture(_warper.CreateView(), null!, 0, 0, width, height);
            Restart();
        }

        public void Restart()
        {
            _warper.Reset();
            _orbit.Reset();
            _tracker.Restart(0);
            _untilSearch = 0;
            _known = 0;
            for (int i = 0; i < _pictures.Length; i++)
            {
                WarpPicture picture = _pictures[i];
                picture.Image?.Dispose();
                _pictures[i] = picture with { Image = null };
                _warper.Clear(picture.View);
            }
        }

        public bool Push(ID3D11ShaderResourceView captured, int left, int top, int width, int height, double capturedMs)
        {
            if (Busy)
                return false;
            if (capturedMs - _analysedMs > LookTracker.LongestGapMs)
                Restart();
            _hint = _tracker.Expect(capturedMs, _orbit);
            bool search = !Ready || _untilSearch-- <= 0;
            if (search)
                _untilSearch = FramesPerSearch;
            WarpView old = _pictures[_newest].View;
            _newest = (_newest + 1) % Kept;
            WarpView view = _pictures[_newest].View;
            _pictures[_newest].Image?.Dispose();
            WarpPicture picture = new(view, captured.QueryInterface<ID3D11ShaderResourceView>(), left, top, width, height);
            _pictures[_newest] = picture;
            (view.OldMs, view.FrameMs) = (_analysedMs, capturedMs);
            _analysedMs = capturedMs;
            if (!_warper.Push(picture, (float)Focal, _hint, search, _lens.Probe(_hint), view, old))
            {
                picture.Image?.Dispose();
                _pictures[_newest] = picture with { Image = null };
                _tracker.Restart(capturedMs);
                _known = 1;
            }
            return true;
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
            WarpView view = _pictures[_newest].View;
            (view.Turn, view.Step) = usable ? (new Vector4(fit.Turn, fit.Zoom), fit.Step) : default;
            _known = usable ? Math.Min(_known + 1, Kept - 1) : 1;
            if (usable && !_tracker.Strange)
            {
                if (_hint.Along > 0)
                    _orbit.Add(fit.Turn, fit.Step, seconds);
                _lens.Add(fit, seconds * 1000);
            }
            return true;
        }

        public bool TryPaint(in FramePlace shown, double nowMs, int margin, ID3D11RenderTargetView world, ID3D11RenderTargetView front)
        {
            int at = Busy ? 1 : 0, most = at + _known;
            while (at < most && _pictures[Before(at)].View.FrameMs > shown.ToMs + 0.01)
                at++;
            if (at >= most)
                return false;
            WarpPicture now = _pictures[Before(at)], then = at + 1 < most ? _pictures[Before(at + 1)] : default;
            if (now.Image == null)
                return false;
            double span = now.View.FrameMs - now.View.OldMs;
            float share = then.View == null || span <= 0 ? 1 : (float)Math.Clamp((shown.TimeMs - now.View.OldMs) / span, 0, 1);
            Vector3 shift = Aim(FramePlace.At(now.View.FrameMs), nowMs);
            _painter.Paint(now, then, share, shift, _orbit.Centre, (float)Focal, _width, _height, margin, _warper.Cells, world, front);
            _tracker.Note(shown, nowMs);
            return true;
        }

        public Vector4 Between(double fromMs, double toMs) =>
            Ready && _tracker.FrameMs > 0 && fromMs >= _tracker.FrameMs - LookTracker.LongestGapMs ? new Vector4(Bounded(_tracker.Between(fromMs, toMs)), (float)Focal) : default;

        public Matrix4x4 Rest(double fromMs, double toMs)
        {
            if (!Ready || _tracker.FrameMs <= 0 || fromMs < _tracker.FrameMs - LookTracker.LongestGapMs || toMs <= fromMs)
                return Matrix4x4.Identity;
            Vector3 shift = Bounded(_tracker.Between(fromMs, toMs));
            float angle = shift.Length(), focal = (float)Focal, x = _width * 0.5f, y = _height * 0.5f;
            Quaternion turn = angle > 0 ? Quaternion.CreateFromAxisAngle(-shift / angle, angle) : Quaternion.Identity;
            Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(turn);
            Vector3 orbit = _orbit.Centre, step = orbit - Vector3.Transform(orbit, turn);
            var lens = new Matrix4x4(focal, 0, 0, 0, 0, focal, 0, 0, x, y, 1, 0, 0, 0, 0, 1);
            var ray = new Matrix4x4(1 / focal, 0, 0, 0, 0, 1 / focal, 0, 0, -x / focal, -y / focal, 1, 0, 0, 0, 0, 1);
            Matrix4x4 bent = rotation;
            (bent.M31, bent.M32, bent.M33) = (bent.M31 + step.X, bent.M32 + step.Y, bent.M33 + step.Z);
            Matrix4x4 flat = ray * bent * lens;
            float share = 1 / flat.M33;
            return new Matrix4x4(
                flat.M11 * share, flat.M12 * share, 0, flat.M13 * share,
                flat.M21 * share, flat.M22 * share, 0, flat.M23 * share,
                0, 0, 1, 0,
                flat.M31 * share, flat.M32 * share, 0, 1
            );
        }

        private int Before(int steps) => (_newest - steps + Kept) % Kept;

        private Vector3 Aim(in FramePlace frame, double nowMs) => Ready ? Bounded(_tracker.Turn(_tracker.Ahead(frame, nowMs))) : Vector3.Zero;

        private Vector3 Bounded(Vector3 shift)
        {
            float size = shift.Length();
            return size * Focal < LeastShift ? Vector3.Zero : shift * Math.Min(1, WidestShift / size);
        }

        public void Dispose()
        {
            Release();
            _painter.Dispose();
            _warper.Dispose();
        }

        private void Release()
        {
            for (int i = 0; i < Kept; i++)
            {
                _pictures[i].Image?.Dispose();
                _pictures[i].View?.Dispose();
                _pictures[i] = default;
            }
        }
    }
}
