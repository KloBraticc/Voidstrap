using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LookTracker(MousePath path)
    {
        private const double Pixel = 0.0013;
        public const double PixelSquare = Pixel * Pixel;
        public const double LongestGapMs = 250;
        private const double SettleMs = 8;
        private const double TrustMs = 60;
        private const double SteepestPitch = 1.396;
        private const double OutlierSpread = 16;
        private const double SlideDoubt = 0.3;
        private const double PaceMs = 4;
        private const double JudgeKeep = 0.85;
        private const double LeastPush = 6 * Pixel;
        private const double SeenFloor = 0.16 * PixelSquare;
        private const double GuessMs = 12;
        private const double UsualStep = 3;
        private const int Places = 16;

        private readonly LookModel _model = new(path);
        private readonly DepthLift _lift = new();
        private readonly double[] _placeTimes = new double[Places];
        private readonly LookAngles[] _places = new LookAngles[Places];
        private int _placed;
        private LookAngles _gap;
        private LookAngles _ease;
        private double _easeMs;
        private double _spreadYaw;
        private double _spreadBoth;
        private double _spreadPitch;
        private double _jitter = 4;
        private double _grain = Square(0.3 * Pixel);
        private LookAngles _pushed;
        private LookAngles _matched;
        private LookAngles _trust;
        private double _pitch;
        private double _pitchSpread = 0.05;
        private bool _yawJudged;
        private bool _pitchJudged;

        public LookModel Model => _model;

        public double FrameMs { get; private set; }

        private double JitterMs => Math.Sqrt(_jitter);

        public double Lens { get; set; } = 1;

        public double ImpliedLens => _model.Ready && Expected > 0 ? Math.Abs(_model.Gain.Yaw) / Expected : 0;

        public double Expected { get; set; }

        public void Restart(double capturedMs)
        {
            _model.Restart(capturedMs);
            _placed = 0;
            Put(capturedMs, default);
            _gap = _ease = default;
            _spreadYaw = _spreadPitch = Pixel * Pixel;
            _spreadBoth = 0;
            _pitchSpread = Math.Max(_pitchSpread, 0.05);
            _lift.Reset();
        }

        public CameraHint Expect(double capturedMs, CameraOrbit orbit)
        {
            double passed = capturedMs - FrameMs;
            if (FrameMs == 0 || passed > LongestGapMs || !_model.Ready)
                return new CameraHint(Vector3.Zero, 0, 0, Vector3.Zero, Vector3.Zero, UsualStep * Pixel / Lens);
            Vector3 drift = orbit.Drift * (float)(passed / 1000);
            LookAngles push = Bounded(Moved(FrameMs, capturedMs)) * _trust;
            double doubt = 1 - Math.Min(_trust.Yaw, _trust.Pitch), first = Pace(FrameMs), second = Pace(capturedMs);
            double slip = JitterMs * Math.Sqrt(first * first + second * second);
            return new CameraHint(
                Turn(push),
                (0.4 * Pixel + slip + push.Length * (0.03 + doubt * 2) + doubt * 20 * Pixel) / Lens,
                (0.4 * Pixel + push.Length * (0.05 + doubt) + doubt * 20 * Pixel) / Lens,
                orbit.Centre,
                drift,
                orbit.Known ? 1.5 * Pixel / Lens + 0.15 * drift.Length() : 0,
                _lift.Wanted
            );
        }

        public void Add(double capturedMs, in CameraFit fit, in CameraHint hint, double nowMs)
        {
            bool reliable = fit.Sound;
            _model.Expected = Expected * Lens;
            double passed = capturedMs - FrameMs;
            if (FrameMs == 0 || passed > LongestGapMs)
            {
                Restart(capturedMs);
                return;
            }
            LookAngles moved = Bounded(Moved(FrameMs, capturedMs));
            LookAngles seen = moved * _trust, alone = seen, doubt = moved * moved;
            double slide = SlideDoubt * Lens * fit.Step.Length(), square = Lens * Lens;
            if (reliable)
            {
                seen = Split(fit.Turn);
                alone = Flat(fit.Alone(hint, out double spreadX, out double spreadY));
                var spread = new LookAngles(spreadY * square + SeenFloor, spreadX * square + SeenFloor);
                _model.Add(capturedMs, alone, spread, slide, JitterMs);
                doubt = spread + new LookAngles(slide * slide, slide * slide);
            }
            Put(capturedMs, _places[_placed - 1] + seen);
            _pitch += seen.Pitch / Lens;
            LookAngles push = moved * _trust;
            if (reliable && _model.Ready)
                _lift.Add(fit, Turn(push), passed);
            if (reliable)
                Judge(moved, alone, doubt, passed);
            Follow(push, seen, doubt, passed, nowMs);
        }

        public LookAngles Ahead(double frameMs, double nowMs, double soonMs)
        {
            LookAngles rest = _gap + _ease * Math.Exp(-Math.Max(0, nowMs - _easeMs) / SettleMs);
            double quiet = nowMs - path.LastMs - _model.LagMs - 60, showsMs = nowMs + _model.LagMs;
            LookAngles moved = Moved(FrameMs, showsMs) + Moved(showsMs - GuessMs, showsMs) * (soonMs / GuessMs);
            return Bounded(moved) * _trust + rest * Math.Clamp(1 - quiet / 100, 0, 1) - Between(FrameMs, frameMs);
        }

        public LookAngles Between(double fromMs, double toMs) => Place(toMs) - Place(fromMs);

        public Vector3 Turn(LookAngles look)
        {
            var yaw = Quaternion.CreateFromAxisAngle(new Vector3(0, (float)Math.Cos(_pitch), (float)Math.Sin(_pitch)), (float)(look.Yaw / Lens));
            var pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)(-look.Pitch / Lens));
            Quaternion both = yaw * pitch;
            if (both.W < 0)
                both = -both;
            var axis = new Vector3(both.X, both.Y, both.Z);
            float size = axis.Length();
            return size < 1e-7f ? 2 * axis : axis * (2 * MathF.Atan2(size, both.W) / size);
        }

        private void Put(double capturedMs, LookAngles place)
        {
            FrameMs = capturedMs;
            if (_placed == Places)
            {
                Array.Copy(_placeTimes, 1, _placeTimes, 0, --_placed);
                Array.Copy(_places, 1, _places, 0, _placed);
            }
            _placeTimes[_placed] = capturedMs;
            _places[_placed++] = place;
        }

        private LookAngles Place(double timeMs)
        {
            int at = _placed - 1;
            while (at > 0 && _placeTimes[at] > timeMs)
                at--;
            LookAngles place = _places[at] + Bounded(Moved(_placeTimes[at], timeMs)) * _trust;
            if (at == _placed - 1)
                return place;
            double fromMs = _placeTimes[at], toMs = _placeTimes[at + 1];
            LookAngles missing = _places[at + 1] - _places[at] - Bounded(Moved(fromMs, toMs)) * _trust;
            return place + missing * Math.Clamp((timeMs - fromMs) / (toMs - fromMs), 0, 1);
        }

        private double Pace(double timeMs) => (Moved(timeMs - PaceMs, timeMs + PaceMs) * _trust).Length / (2 * PaceMs);

        private LookAngles Moved(double fromMs, double toMs) =>
            (path.At(toMs - _model.LagMs, _model.Pointer) - path.At(fromMs - _model.LagMs, _model.Pointer)) * _model.Gain;

        private LookAngles Bounded(LookAngles moved)
        {
            double limit = Math.Max(SteepestPitch, Math.Abs(_pitch));
            return moved with { Pitch = (Math.Clamp(_pitch + moved.Pitch / Lens, -limit, limit) - _pitch) * Lens };
        }

        private LookAngles Flat(Vector3 turn) => new LookAngles(turn.Y * Math.Cos(_pitch) + turn.Z * Math.Sin(_pitch), -turn.X) * Lens;

        private LookAngles Split(Vector3 turn)
        {
            double cos = Math.Cos(_pitch), sin = Math.Sin(_pitch);
            LookAngles look = Flat(turn);
            double lean = (turn.Z * cos - turn.Y * sin) * Lens - look.Yaw * look.Pitch / (2 * Lens);
            _pitchSpread += Square(0.02 * look.Pitch) + 1e-7;
            double gain = _pitchSpread * look.Yaw / (_pitchSpread * look.Yaw * look.Yaw + Square(2 * Pixel));
            _pitch = Math.Clamp(_pitch + Math.Clamp(gain * lean, -0.1, 0.1), -1.5, 1.5);
            _pitchSpread *= 1 - gain * look.Yaw;
            return look;
        }

        private void Judge(LookAngles moved, LookAngles seen, LookAngles spread, double passed)
        {
            var weight = new LookAngles(1 / (1 + spread.Yaw / PixelSquare), 1 / (1 + spread.Pitch / PixelSquare));
            _pushed = _pushed * JudgeKeep + weight * moved * moved;
            _matched = _matched * JudgeKeep + weight * moved * seen;
            double most = passed / TrustMs;
            double yaw = Wanted(_pushed.Yaw, _matched.Yaw, ref _yawJudged, _trust.Yaw, _trust.Pitch);
            double pitch = Wanted(_pushed.Pitch, _matched.Pitch, ref _pitchJudged, _trust.Pitch, _trust.Yaw);
            _trust = new LookAngles(
                _trust.Yaw + Math.Clamp(yaw - _trust.Yaw, -most, most),
                _trust.Pitch + Math.Clamp(pitch - _trust.Pitch, -most, most)
            );
        }

        private double Wanted(double pushed, double matched, ref bool judged, double current, double other)
        {
            if (!_model.Ready)
                return 0;
            if (pushed < Square(LeastPush))
                return judged ? current : other;
            judged = true;
            double x = Math.Clamp((matched / pushed - 0.35) / 0.35, 0, 1);
            return x * x * (3 - 2 * x);
        }

        private static double Bias(double pushed, double matched) => pushed < Square(LeastPush) ? 0 : Math.Clamp(matched / pushed - 1, -0.3, 0.3);

        private void Follow(LookAngles push, LookAngles seen, LookAngles doubt, double passed, double nowMs)
        {
            double size = push.Length, x = size > 0 ? push.Yaw / size : 0, y = size > 0 ? push.Pitch / size : 0;
            double pace = Pace(FrameMs), drift = Square(0.3 * Pixel) + Square(0.02 * size);
            double unsure = doubt.Yaw * x * x + doubt.Pitch * y * y, share = unsure / (unsure + _jitter * Square(pace) + PixelSquare);
            var bias = new LookAngles(Bias(_pushed.Yaw, _matched.Yaw), Bias(_pushed.Pitch, _matched.Pitch));
            LookAngles gap = _gap + push + push * bias * share - seen;
            _spreadYaw += drift + doubt.Yaw;
            _spreadPitch += drift + doubt.Pitch;
            if (size > 5 * Pixel && pace * passed > 3 * Pixel)
            {
                double late = Square(gap.Yaw * x + gap.Pitch * y) - (_spreadYaw * x * x + 2 * _spreadBoth * x * y + _spreadPitch * y * y);
                double aside = Square(gap.Pitch * x - gap.Yaw * y) - (_spreadYaw * y * y - 2 * _spreadBoth * x * y + _spreadPitch * x * x);
                _jitter += 0.05 * (Math.Clamp(late / Square(pace), 0.05, passed * passed / 4) - _jitter);
                _grain += 0.05 * (Math.Clamp(aside, Square(0.1 * Pixel), Square(2 * Pixel)) - _grain);
            }
            double across = _grain, along = _jitter * Square(pace);
            double noiseYaw = across + along * x * x, noiseBoth = along * x * y, noisePitch = across + along * y * y;
            double strange = Distance(gap, _spreadYaw + noiseYaw, _spreadBoth + noiseBoth, _spreadPitch + noisePitch) / OutlierSpread;
            if (strange > 1)
            {
                _spreadYaw += gap.Yaw * gap.Yaw * (strange - 1);
                _spreadBoth += gap.Yaw * gap.Pitch * (strange - 1);
                _spreadPitch += gap.Pitch * gap.Pitch * (strange - 1);
            }
            double sumYaw = _spreadYaw + noiseYaw, sumBoth = _spreadBoth + noiseBoth, sumPitch = _spreadPitch + noisePitch;
            double inverse = 1 / (sumYaw * sumPitch - sumBoth * sumBoth);
            double a = (_spreadYaw * sumPitch - _spreadBoth * sumBoth) * inverse, b = (_spreadBoth * sumYaw - _spreadYaw * sumBoth) * inverse;
            double c = (_spreadBoth * sumPitch - _spreadPitch * sumBoth) * inverse, d = (_spreadPitch * sumYaw - _spreadBoth * sumBoth) * inverse;
            var change = new LookAngles(a * gap.Yaw + b * gap.Pitch, c * gap.Yaw + d * gap.Pitch);
            (_spreadYaw, _spreadBoth, _spreadPitch) = (
                (1 - a) * _spreadYaw - b * _spreadBoth,
                (1 - a) * _spreadBoth - b * _spreadPitch,
                (1 - d) * _spreadPitch - c * _spreadBoth
            );
            _gap = gap - change;
            _ease = _ease * Math.Exp(-Math.Max(0, nowMs - _easeMs) / SettleMs) + change;
            _easeMs = nowMs;
        }

        private static double Distance(LookAngles v, double yaw, double both, double pitch) =>
            (v.Yaw * v.Yaw * pitch - 2 * v.Yaw * v.Pitch * both + v.Pitch * v.Pitch * yaw) / (yaw * pitch - both * both);

        private static double Square(double value) => value * value;
    }
}
