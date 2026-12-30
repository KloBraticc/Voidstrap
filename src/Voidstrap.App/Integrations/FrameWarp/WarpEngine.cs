using System.Numerics;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpEngine : IDisposable
    {
        public const int Kept = 4;

        private const int FramesPerSearch = 3;
        private const double LeastShift = 0.05;
        private const float WidestShift = 0.7f;
        private const double MostUnseen = 0.3;
        private const double Room = 0.8;
        private const double MostHeldMs = 120;
        private const double Giving = 0.4;
        private const double Catching = 0.15;
        private const double LongestPassMs = 20;
        private const double AgeMs = 150;
        private const double RushFrom = 0.25;
        private const double RushFull = 0.7;
        private const double RushMs = 40;
        private const double CalmMs = 200;
        private const double FastMs = 80;
        private const float MostRest = 0.25f;
        private const float WidestRoll = 0.5f;
        private const double PaceMs = 8;
        private const float UsualNear = 0.4f;
        private const double LongestRest = 0.3;
        private const double RestParallax = 1.5;
        private const double SeenTurn = 1.5;
        private const int LearningLooks = 6;
        private const double SameFrameMs = 0.01;
        private const double PoorCost = 1.5;
        private const double MomentPixels = 0.75;

        private readonly FrameWarper _warper;
        private readonly WarpPainter _painter;
        private readonly LookTracker _tracker;
        private readonly CameraOrbit _orbit = new();
        private readonly LensTracker _lens = new();
        private readonly WarpPicture[] _pictures = new WarpPicture[Kept];
        private readonly RenderImage?[] _images = new RenderImage?[Kept];
        private readonly ID3D11Device _device;
        private CameraHint _hint;
        private double _analysedMs;
        private double _heldMs;
        private double _heldAtMs;
        private double _rush;
        private double _paintedAtMs;
        private double _paintedMs;
        private double _pace;
        private double _age;
        private int _untilSearch;
        private int _newest;
        private int _known;
        private int _learned;
        private int _epoch;
        private int _width;
        private int _height;

        public WarpEngine(ID3D11Device device, ID3D11DeviceContext context, MousePath path)
        {
            _device = device;
            _warper = new FrameWarper(device, context);
            _painter = new WarpPainter(_warper.Gpu);
            _tracker = new LookTracker(path);
        }

        public LookTracker Tracker => _tracker;

        public double Focal => _lens.Focal;

        public bool Follows => _tracker.Model.Ready;

        public bool Ready => Follows && _learned >= LearningLooks;

        public bool Busy => _warper.Busy;

        public double AnalysedMs => _analysedMs;

        public RenderImage Next => _images[(_newest + 1) % Kept]!;

        public void Resize(int width, int height, in WarpEffort effort)
        {
            if (height != _height)
                _lens.Resize(height);
            _width = width;
            _height = height;
            _warper.Resize(width, height, effort);
            Release();
            for (int i = 0; i < Kept; i++)
            {
                _images[i] = new RenderImage(_device, width, height);
                _pictures[i] = new WarpPicture(_warper.CreateView(), null, 0, 0, width, height);
            }
            Restart();
        }

        public void Restart()
        {
            _warper.Reset();
            _orbit.Reset();
            _tracker.Restart(0);
            _untilSearch = 0;
            _known = _learned = 0;
            _heldMs = _rush = _paintedMs = _pace = _age = 0;
            _epoch++;
            for (int i = 0; i < _pictures.Length; i++)
            {
                _pictures[i] = _pictures[i] with { Image = null };
                _warper.Clear(_pictures[i].View);
            }
        }

        public bool Push(ID3D11ShaderResourceView source, double capturedMs)
        {
            if (Busy)
                return false;
            if (capturedMs - _analysedMs > LookTracker.LongestGapMs)
                Restart();
            LensGuess lens = _lens.Expect(capturedMs - _analysedMs);
            _hint = _tracker.Expect(capturedMs, _orbit) with { Zoom = lens.Zoom, ZoomDoubt = lens.ZoomDoubt };
            bool search = !Follows || _untilSearch-- <= 0;
            if (search)
                _untilSearch = FramesPerSearch;
            WarpView old = _pictures[_newest].View;
            _newest = (_newest + 1) % Kept;
            WarpView view = _pictures[_newest].View;
            _pictures[_newest] = new WarpPicture(view, _images[_newest]!.Read, 0, 0, _width, _height);
            (view.OldMs, view.FrameMs) = (_analysedMs, capturedMs);
            _analysedMs = capturedMs;
            if (!_warper.Push(_pictures[_newest] with { Image = source }, (float)lens.Focal, _hint, search, _lens.Probe(_hint), view, old))
            {
                _pictures[_newest] = _pictures[_newest] with { Image = null };
                _tracker.Restart(capturedMs);
                _known = 1;
                _epoch++;
            }
            return true;
        }

        public bool TryFinish(double nowMs)
        {
            if (!_warper.TryFinish(out CameraFit fit, out CameraGauge gauge, out LensProbe probe))
                return false;
            double seconds = (_analysedMs - _tracker.FrameMs) / 1000;
            bool usable = fit.Sound && _tracker.FrameMs > 0 && seconds > 0;
            if (fit.Searched || !fit.Sound || fit.Cost > PoorCost)
                _untilSearch = 0;
            int changes = _lens.Changes;
            if (usable)
                fit = _lens.Add(gauge, probe, fit, _hint, _tracker.Mouse(_analysedMs), seconds * 1000);
            else
                _lens.Skip();
            (_tracker.Scale, _tracker.Caution) = (_lens.Scale, _lens.Caution);
            if (_lens.Changes != changes)
                _tracker.Refocus();
            _tracker.Add(_analysedMs, fit, _hint, nowMs);
            WarpView view = _pictures[_newest].View;
            view.Focal = Focal;
            (view.Turn, view.Step) = usable ? (new Vector4(fit.Turn, fit.Zoom), fit.Step) : default;
            _known = usable ? Math.Min(_known + 1, Kept - 1) : 1;
            if (usable && fit.Turn.Length() * Focal > SeenTurn)
                _learned++;
            if (usable && !_tracker.Strange && _hint.Along > 0)
                _orbit.Add(fit.Turn, fit.Step, seconds);
            return true;
        }

        public bool TryPaint(in FramePlace shown, double nowMs, double leadMs, int margin, WarpOutput output, WarpOutput? last)
        {
            int at = Busy ? 1 : 0, most = at + _known;
            if (at >= most)
                return false;
            double wantedMs = Hurried(shown.TimeMs, _pictures[Before(at)].View.FrameMs, nowMs);
            while (at + 1 < most && _pictures[Before(at + 1)].View.FrameMs >= wantedMs - SameFrameMs)
                at++;
            WarpPicture now = _pictures[Before(at)], then = at + 1 < most ? _pictures[Before(at + 1)] : default;
            if (now.Image == null)
                return false;
            if (then.Image == null)
                then = default;
            double span = now.View.FrameMs - now.View.OldMs;
            float share = then.View == null || span <= 0 ? 1 : (float)Math.Clamp((wantedMs - now.View.OldMs) / span, 0, 1);
            Hold(now.View.FrameMs, nowMs);
            LookAngles aim = Aim(now.View.FrameMs, nowMs, leadMs);
            if (last != null && Knows(last) && last.FrameMs == now.View.FrameMs && last.Share == share && _tracker.Turn(aim - last.Aim).Length() * Focal < Math.Min(margin * LongestRest, RestParallax / Math.Max(_orbit.Centre.Length(), LeastShift)))
                return false;
            _painter.Paint(now, then, share, Bounded(_tracker.Turn(aim)), Vector3.Zero, _orbit.Centre, (float)now.View.Focal, _width, _height, margin, _warper.Cells, _warper.FlowPixels, output.World.Target, output.Front.Target, output.Back.Target);
            (output.FrameMs, output.Share, output.Aim, output.Epoch, output.Focal) = (now.View.FrameMs, share, aim, _epoch, now.View.Focal);
            return true;
        }

        public Vector4 Between(double fromMs, double toMs) =>
            Follows && _tracker.FrameMs > 0 && fromMs >= _tracker.FrameMs - LookTracker.LongestGapMs ? new Vector4(Bounded(_tracker.Between(fromMs, toMs)), (float)FocalAt(toMs)) : default;

        public bool Knows(WarpOutput output) => output.Epoch == _epoch;

        public Matrix4x4 Rest(WarpOutput output, double nowMs)
        {
            if (!Ready || !Knows(output))
                return Matrix4x4.Identity;
            Hold(output.FrameMs, nowMs);
            LookAngles lead = Led(output.FrameMs, nowMs);
            _tracker.Note(FramePlace.At(output.FrameMs), nowMs, lead);
            return Turned(output, lead);
        }

        public int Rest(WarpOutput output, double nowMs, double spanMs, Span<Matrix4x4> rests)
        {
            rests[0] = Rest(output, nowMs);
            if (rests.Length == 1 || !Ready || !Knows(output))
                return 1;
            double moved = _tracker.Turn(Led(output.FrameMs, nowMs) - Led(output.FrameMs, nowMs - spanMs)).Length() * Focal;
            int count = double.IsFinite(moved) ? (int)Math.Clamp(Math.Ceiling(moved / MomentPixels), 1, rests.Length) : 1;
            for (int i = 1; i < count; i++)
                rests[i] = Turned(output, Led(output.FrameMs, nowMs - spanMs * i / count));
            return count;
        }

        private Matrix4x4 Turned(WarpOutput output, LookAngles lead)
        {
            Vector3 shift = Bounded(_tracker.Turn(lead - output.Aim));
            shift *= Math.Min(1, MostRest / Math.Max(shift.Length(), MostRest));
            float angle = shift.Length(), focal = (float)output.Focal, x = _width * 0.5f, y = _height * 0.5f;
            Quaternion turn = angle > 0 ? Quaternion.CreateFromAxisAngle(-shift / angle, angle) : Quaternion.Identity;
            Matrix4x4 rotation = Matrix4x4.CreateFromQuaternion(turn);
            Vector3 orbit = _orbit.Centre, step = (orbit - Vector3.Transform(orbit, turn)) * UsualNear;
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

        private double FocalAt(double frameMs)
        {
            foreach (WarpPicture picture in _pictures)
            {
                if (picture.Image != null && Math.Abs(picture.View.FrameMs - frameMs) < SameFrameMs && picture.View.Focal > 0)
                    return picture.View.Focal;
            }
            return Focal;
        }

        private int Before(int steps) => (_newest - steps + Kept) % Kept;

        private LookAngles Aim(double frameMs, double nowMs, double leadMs)
        {
            if (!Ready)
                return default;
            LookAngles place = Led(frameMs, nowMs), aim = place + (place - Led(frameMs, nowMs - PaceMs)) * (leadMs / PaceMs);
            return aim * Math.Min(1, WidestShift / Math.Max(_tracker.Turn(aim).Length(), WidestShift));
        }

        private LookAngles Led(double frameMs, double nowMs)
        {
            LookAngles lead = _tracker.Ahead(FramePlace.At(frameMs), nowMs - _heldMs);
            double size = Size(lead);
            return size > 1 ? lead * (1 / size) : lead;
        }

        private double Size(LookAngles lead)
        {
            double size = (_tracker.Turn(lead) / new Vector3(Reach(_height), Reach(_width), WidestRoll)).Length();
            return double.IsFinite(size) ? size : 0;
        }

        private void Hold(double frameMs, double nowMs)
        {
            if (!Ready)
                return;
            var frame = FramePlace.At(frameMs);
            double passed = Math.Clamp(nowMs - _heldAtMs, 0, LongestPassMs), fade = Math.Exp(-passed / FastMs), age = nowMs - frameMs + _tracker.LagMs;
            LookAngles moved = _tracker.Ahead(frame, nowMs) - _tracker.Ahead(frame, nowMs - PaceMs);
            _heldAtMs = nowMs;
            _pace = Math.Max(Size(moved) / PaceMs, _pace * fade);
            _age = Math.Max(age, age + (_age - age) * Math.Exp(-passed / AgeMs));
            double wanted = _pace > 0 ? Math.Clamp(_age - Room / _pace, 0, MostHeldMs) : 0;
            _heldMs = wanted > _heldMs ? Math.Min(wanted, _heldMs + passed * Giving) : Math.Max(wanted, _heldMs - passed * Catching);
        }

        private double Hurried(double timeMs, double newestMs, double nowMs)
        {
            double passed = Math.Clamp(nowMs - _paintedAtMs, 0, CalmMs), pace = Ready ? Size(_tracker.Ahead(FramePlace.At(newestMs), nowMs) - _tracker.Ahead(FramePlace.At(newestMs), nowMs - newestMs + timeMs - PaceMs)) : 0;
            double wanted = Math.Clamp((pace - RushFrom) / (RushFull - RushFrom), 0, 1);
            _rush = wanted > _rush ? Math.Min(wanted, _rush + passed / RushMs) : Math.Max(wanted, _rush - passed / CalmMs);
            _paintedAtMs = nowMs;
            double hurried = Math.Max(timeMs + Math.Max(newestMs - timeMs, 0) * _rush, Math.Min(_paintedMs, newestMs));
            return _paintedMs = hurried;
        }

        private float Reach(double length)
        {
            double edge = length / (2 * Focal);
            return (float)(Math.Atan(edge) - Math.Atan(edge * (1 - 2 * MostUnseen)));
        }

        private Vector3 Bounded(Vector3 shift)
        {
            float size = shift.Length();
            return float.IsFinite(size) && size * Focal >= LeastShift ? shift * Math.Min(1, WidestShift / size) : Vector3.Zero;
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
                _images[i]?.Dispose();
                _images[i] = null;
                _pictures[i].View?.Dispose();
                _pictures[i] = default;
            }
        }
    }
}
