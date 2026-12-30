using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LookTracker
    {
        public const double Pixel = 0.0013;
        public const double PixelSquare = Pixel * Pixel;
        public const double LongestGapMs = 250;
        private const double SettleMs = 8;
        private const double SteepestPitch = 1.396;
        private const double NearSteepest = 0.15;
        private const double SlideDoubt = 0.5;
        private const double PaceMs = 4;
        private const double SeenFloor = 0.16 * PixelSquare;
        private const double MostSpread = 1;
        private const double UsualStep = 3;
        private const double SureTrust = 0.9;
        private const double Followed = 0.5;
        private const double UsualSlipMs = 12;
        private const double TightSlipMs = 5;
        private const double TightMiss = 0.08;
        private const double TightClear = 0.9;
        private const double TightVague = 1.7;
        private const double SettledMs = 700;
        private const double FastTurn = 6 * Pixel;
        private const double FairCost = 1;
        private const double PoorCost = 1.6;
        private const double NearLimit = 1.1;
        private const double Stopped = 0.35;
        private const double LeastStop = 0.02;
        private const double HintSlipMs = 5;
        private const double HintShare = 0.1;
        private const double HintFirm = 0.15;
        private const double HintFast = 0.03;
        private const double SeenSlipMs = 4;
        private const double SeenPixels = 3 * Pixel;
        private const double MostShiftMs = 5;
        private const double GuessDoubt = 0.6;
        private const double UsualOff = 0.06;
        private const double OddShare = 4;
        private const double WalkPace = 0.0004;
        private const double UsualMiss = 0.1;
        private const double UnprovenMiss = 0.5;
        private const double ClearCost = 1;
        private const double VagueCost = 3;
        private const int Places = 16;
        private const int Rounds = 3;

        private readonly MousePath _path;
        private readonly FrameDelay _delay = new();
        private readonly LookModel _model;
        private readonly GapFilter _filter;
        private readonly LookTrust _trust = new();
        private readonly DepthLift _lift = new();
        private readonly CameraSway _sway = new();
        private readonly CameraUp _up = new();
        private readonly double[] _placeTimes = new double[Places];
        private readonly LookAngles[] _places = new LookAngles[Places];
        private int _placed;
        private double _readMs;
        private LookAngles _gap;
        private LookAngles _ease;
        private double _easeMs;
        private double _settledMs;

        public LookTracker(MousePath path)
        {
            _path = path;
            _model = new LookModel(path, _delay);
            _filter = new GapFilter(_delay);
        }

        public LookModel Model => _model;

        public WarpAccuracy Accuracy { get; } = new();

        public double FrameMs { get; private set; }

        public double LagMs => FrameMs - _readMs;

        public double Expected { set => _model.Expected = value; }

        public double Scale { set => _model.Scale = value; }

        public double Caution { get; set; } = 1;

        public void Refocus()
        {
            Zooms++;
            _gap = default;
            _filter.Steady();
            _trust.Begin();
        }

        public bool Strange { get; private set; }

        public int Zooms { get; private set; }

        public int DelayChanges { get; private set; }

        public double OwnMovement(double spanMs)
        {
            LookAngles sway = _sway.Usual(spanMs);
            return Math.Sqrt(sway.Yaw + sway.Pitch);
        }

        public void Saw(double capturedMs) => _delay.Saw(capturedMs);

        public void Restart(double capturedMs)
        {
            _model.Restart(capturedMs);
            _readMs = _delay.ReadMs(capturedMs);
            _placed = 0;
            Put(capturedMs, default);
            _gap = _ease = default;
            Accuracy.Restart();
            _up.Restart();
            _filter.Restart();
            _lift.Reset();
        }

        public CameraHint Expect(double capturedMs, CameraOrbit orbit)
        {
            double passed = capturedMs - FrameMs;
            if (FrameMs == 0 || passed > LongestGapMs)
                return new CameraHint(Vector3.Zero, 0, 0, Vector3.Zero, Vector3.Zero, UsualStep * Pixel);
            if (!_model.Ready)
                return Guess(Bounded(_model.Usual(FrameMs, capturedMs)), passed);
            Vector3 drift = orbit.Drift * (float)(passed / 1000);
            double readMs = _delay.ReadMs(capturedMs);
            LookAngles push = Bounded(Moved(_readMs, readMs)) * _trust.Value, sway = _sway.Usual(passed);
            LookAngles miss = _trust.Miss;
            double own = 0.4 * Pixel + 2 * Math.Sqrt(sway.Yaw + sway.Pitch), doubt = 1 - _trust.Least, slip = _filter.Slip(Speed(_readMs).Length, Speed(readMs).Length);
            double odd = Math.Max(0, Math.Max(Math.Abs(miss.Yaw), Math.Abs(miss.Pitch)) - UsualOff) * OddShare;
            if (_filter.Tight)
                (slip, odd) = (Math.Min(slip, HintSlipMs * Math.Max(Speed(_readMs).Length, Speed(readMs).Length)), Math.Min(odd, HintShare));
            double firm = _filter.Tight ? 1 - (1 - HintFirm) * Math.Min(1, push.Length / HintFast) : 1;
            return new CameraHint(
                Turn(push),
                (own + slip + push.Length * (0.03 + doubt * 2 + odd) + doubt * 20 * Pixel) * firm,
                (own + push.Length * (0.05 + doubt) + doubt * 20 * Pixel) * firm,
                orbit.Centre,
                drift,
                orbit.Known ? 1.5 * Pixel + 0.15 * drift.Length() : 0,
                _lift.Wanted,
                (0.4 * Pixel + slip + push.Length * (0.03 + doubt * 2 + odd) + doubt * 20 * Pixel) * firm,
                (0.4 * Pixel + push.Length * (0.05 + doubt) + doubt * 20 * Pixel) * firm
            );
        }

        public MouseTurn Mouse(double capturedMs)
        {
            double fromMs = _delay.UsualReadMs(FrameMs), toMs = _delay.UsualReadMs(capturedMs);
            LookAngles sway = _sway.Usual(capturedMs - FrameMs), each = _model.Each, push = Counted(fromMs, toMs) * each;
            double blocked = Math.Abs(_up.Pitch + push.Pitch) > SteepestPitch - NearSteepest ? 1 : 0;
            return new MouseTurn(
                _model.Ready && each != default,
                Turn(Bounded(push)),
                Turn(Pace(fromMs) * each),
                Turn(Pace(toMs) * each),
                _filter.JitterMs,
                Math.Max(_filter.DoubtMs, _model.LagDoubtMs),
                sway.Pitch + blocked,
                sway.Yaw
            );
        }

        private LookAngles Pace(double timeMs) => Counted(timeMs - PaceMs, timeMs + PaceMs) * (1 / (2 * PaceMs));

        private CameraHint Guess(LookAngles push, double passed)
        {
            double doubt = _model.Expected > 0 ? UsualStep * Pixel + push.Length * Math.Max(GuessDoubt, UsualSlipMs / passed) : 0;
            return new CameraHint(Turn(push), doubt, doubt, CameraOrbit.Usual, Vector3.Zero, UsualStep * Pixel + push.Length * GuessDoubt + WalkPace * passed, 0, doubt, doubt);
        }

        public void Add(double capturedMs, in CameraFit fit, in CameraHint hint, double nowMs)
        {
            Vector3 own = fit.Alone(hint, out double spreadX, out double spreadY);
            bool reliable = fit.Sound && own.LengthSquared() < 1;
            Strange = false;
            double passed = capturedMs - FrameMs;
            if (FrameMs == 0 || passed > LongestGapMs)
            {
                Restart(capturedMs);
                return;
            }
            _settledMs = _model.Proven && _model.Usual() && _trust.Least > SureTrust ? _settledMs + passed : 0;
            _filter.Tight = _settledMs > SettledMs;
            double readMs = _delay.ReadMs(capturedMs);
            LookAngles moved = Bounded(Moved(_readMs, readMs));
            LookAngles seen = moved * _trust.Value, push = seen, alone = seen, doubt = moved * moved, strange = default;
            double slide = Math.Min(SlideDoubt * fit.Step.Length(), MostSpread);
            if (reliable)
            {
                seen = Flat(fit.Turn);
                alone = Flat(own);
                var spread = new LookAngles(Math.Min(spreadY, MostSpread) + SeenFloor, Math.Min(spreadX, MostSpread) + SeenFloor);
                LookAngles miss = alone - push;
                double belief = Belief(miss, push, fit.Cost, readMs, passed);
                spread += miss * miss * (1 - belief);
                Strange = belief < 0.5;
                bool ready = _model.Ready;
                LookChange change = _model.Add(capturedMs, alone, spread, slide, _filter.JitterMs, _sway.Usual(1), _trust.Least > Followed);
                if (change != LookChange.None)
                {
                    _delay.Begin(_model.LagMs);
                    _gap = default;
                    if (change == LookChange.Zoom)
                    {
                        Zooms++;
                        _filter.Steady();
                    }
                    else
                    {
                        DelayChanges++;
                        _filter.LoosenDelay();
                        _sway.Expect(_model.Sway);
                    }
                    if (!ready)
                        _trust.Start();
                    else if (change == LookChange.Zoom)
                        _trust.Begin();
                    _readMs = _delay.ReadMs(FrameMs);
                    readMs = _delay.ReadMs(capturedMs);
                    push = Bounded(Moved(_readMs, readMs)) * _trust.Value;
                }
                doubt = spread + new LookAngles(slide * slide, slide * slide);
                strange = (seen - push) * (belief - 1);
                seen += strange;
                if (!Strange && _model.Ready)
                    _lift.Add(fit, Turn(push), passed);
            }
            if (_filter.Tight)
                seen = push + Within(seen - push, SeenSlipMs * Math.Max(Speed(readMs).Length, push.Length / passed) + SeenPixels + 2 * Math.Sqrt(_sway.Usual(passed).Yaw + _sway.Usual(passed).Pitch));
            double beforeMs = _readMs;
            Follow(push, seen, doubt, strange, capturedMs, readMs, nowMs);
            if (reliable)
                _trust.Judge(Bounded(Moved(beforeMs, _readMs)), alone, doubt + _sway.Usual(passed), passed, _model.Ready);
            _trust.Pass(passed);
            Vector3 shown = reliable && !Strange ? fit.Turn : Turn(seen);
            if (_filter.Tight)
            {
                Vector3 pushed = Turn(push);
                double fair = Math.Clamp((PoorCost - fit.Cost) / (PoorCost - FairCost), 0, 1), whole = Moved(beforeMs, _readMs).Pitch * _trust.Value.Pitch, limited = Math.Abs(whole - push.Pitch) / LeastStop;
                double heard = reliable ? fair * Math.Max(1 / (1 + Square(push.Length / FastTurn)), Math.Min(1, limited) * Stopped) : 0;
                _up.Steady = true;
                _up.Lean(shown, fair > 0 ? 2 * _model.MousePace * passed : 0, passed, Pixel);
                bool stopped = fair > 0 && Math.Abs(whole) > LeastStop && Math.Abs(_up.Pitch) > NearLimit && Math.Sign(whole) == Math.Sign(_up.Pitch) && Flat(fit.Turn).Pitch / whole < Stopped;
                shown = pushed + (shown - pushed) * (float)heard;
                _up.Follow(shown, 0, passed, Pixel);
                if (stopped)
                    _up.Pin(Math.Sign(whole) * SteepestPitch);
            }
            else
            {
                _up.Steady = false;
                _up.Follow(shown, 2 * _model.MousePace * passed, passed, Pixel);
            }
            Put(capturedMs, _places[_placed - 1] + seen);
            if (reliable && !Strange && _model.Ready)
                Accuracy.Seen(_readMs, _places[_placed - 1]);
        }

        public LookAngles Ahead(in FramePlace frame, double nowMs) => At(nowMs) - Place(frame);

        public Vector3 Between(double fromMs, double toMs) => Turn(Place(toMs) - Place(fromMs));

        public void Note(in FramePlace frame, double nowMs, LookAngles lead)
        {
            LookAngles place = Place(frame) + lead;
            Accuracy.Aimed(nowMs, place, (At(nowMs) - Place(frame)).Length);
        }

        private LookAngles At(double nowMs)
        {
            LookAngles rest = _gap + _ease * Math.Exp(-Math.Max(0, nowMs - _easeMs) / SettleMs);
            double quiet = nowMs - _path.LastMs - LagMs - 60, knownMs = Math.Max(_readMs, nowMs - _path.LateMs);
            return _places[_placed - 1] + Bounded(Moved(_readMs, knownMs)) * _trust.Value * Caution + rest * Math.Clamp(1 - quiet / 100, 0, 1);
        }

        public Vector3 Turn(LookAngles look) => _up.Turn(look);

        private double Belief(LookAngles miss, LookAngles push, double cost, double readMs, double passed)
        {
            if (_trust.Least < SureTrust || !_model.Ready)
                return 1;
            LookAngles sway = _sway.Usual(passed);
            bool tight = _filter.Tight;
            double pace = Math.Max(Speed(readMs).Length, push.Length / passed), slip = Math.Max(tight ? TightSlipMs : UsualSlipMs, _filter.DoubtMs) * pace;
            double usual = sway.Yaw + sway.Pitch + Square(slip) + Square((tight ? TightMiss : _model.Proven ? UsualMiss : UnprovenMiss) * push.Length) + PixelSquare;
            double clear = tight ? TightClear : ClearCost, vague = tight ? TightVague : VagueCost;
            return usual / (usual + Square(miss.Length) * Math.Clamp((cost - clear) / (vague - clear), 0, 1));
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

        private LookAngles Place(in FramePlace frame)
        {
            LookAngles from = Place(frame.FromMs);
            return frame.Share == 0 ? from : from + (Place(frame.ToMs) - from) * frame.Share;
        }

        private LookAngles Place(double timeMs)
        {
            int at = _placed - 1;
            while (at > 0 && _placeTimes[at] > timeMs)
                at--;
            LookAngles place = _places[at] + Pushed(_placeTimes[at], timeMs);
            if (at == _placed - 1)
                return place;
            double fromMs = _placeTimes[at], toMs = _placeTimes[at + 1];
            LookAngles missing = _places[at + 1] - _places[at] - Pushed(fromMs, toMs);
            return place + missing * Math.Clamp((timeMs - fromMs) / (toMs - fromMs), 0, 1);
        }

        private LookAngles Pushed(double fromMs, double toMs) => fromMs == toMs ? default : Bounded(Moved(_delay.ReadMs(fromMs), _delay.ReadMs(toMs))) * _trust.Value;

        private LookAngles Speed(double timeMs) => Moved(timeMs - PaceMs, timeMs + PaceMs) * _trust.Value * (1 / (2 * PaceMs));

        private LookAngles Moved(double fromMs, double toMs) => Counted(fromMs, toMs) * _model.Gain;

        private LookAngles Counted(double fromMs, double toMs) => _path.At(toMs, _model.Pointer) - _path.At(fromMs, _model.Pointer);

        private LookAngles Bounded(LookAngles moved)
        {
            double pitch = _up.Pitch, limit = Math.Max(SteepestPitch, Math.Abs(pitch));
            return moved with { Pitch = Math.Clamp(pitch + moved.Pitch, -limit, limit) - pitch };
        }

        private LookAngles Flat(Vector3 turn) => _up.Flat(turn, Pixel);

        private void Follow(LookAngles push, LookAngles seen, LookAngles doubt, LookAngles strange, double capturedMs, double readMs, double nowMs)
        {
            double size = push.Length, x = size > 0 ? push.Yaw / size : 0, y = size > 0 ? push.Pitch / size : 0, passed = capturedMs - FrameMs;
            double trust = _trust.Least, drift = Square(0.3 * Pixel) + Square(0.02 * size) + Square((1 - trust) * seen.Length);
            bool sure = trust > SureTrust;
            LookAngles speed = sure ? Speed(readMs) : default;
            double unsure = doubt.Yaw * x * x + doubt.Pitch * y * y, share = unsure / (unsure + Square(_filter.JitterMs * speed.Length) + PixelSquare);
            LookAngles gap = _gap + push + push * _trust.Miss * share - seen, shift = default;
            _sway.Add(gap + strange, speed, sure ? speed.Length : _model.MousePace, doubt.Yaw + doubt.Pitch + drift, passed);
            LookAngles sway = _sway.Usual(passed);
            if (sure)
                _up.Level(seen.Yaw, push.Pitch - seen.Pitch, doubt.Pitch + sway.Pitch + Square(_filter.JitterMs * speed.Pitch) + Square(2 * Pixel));
            _filter.Pass(passed, trust, doubt + sway + new LookAngles(drift, drift));
            _filter.Learn(gap, speed, capturedMs, readMs, passed, sway, _sway.Burst(passed));
            double latest = readMs - capturedMs + FrameDelay.LeastMs, earliest = readMs - Math.Max(_readMs, capturedMs - FrameDelay.MostMs);
            double later = 0, wanted = 0;
            for (int round = 0; sure && round < Rounds; round++)
            {
                wanted = _filter.Later(gap - shift + speed * later, speed);
                if (_filter.Tight)
                    wanted = Math.Clamp(wanted, -MostShiftMs, MostShiftMs);
                later = Math.Max(latest, Math.Min(wanted, earliest));
                shift = Bounded(Moved(readMs - later, readMs)) * _trust.Value;
                speed = Speed(readMs - later);
            }
            gap -= shift;
            LookAngles change = _filter.Settle(gap, speed, later, later != wanted);
            _gap = gap - change;
            _readMs = readMs - later;
            _delay.Settle(capturedMs, _readMs, later);
            LookAngles usual = doubt + new LookAngles(drift, drift) + speed * speed * Square(_filter.DoubtMs);
            _ease = _ease * Math.Exp(-Math.Max(0, nowMs - _easeMs) / SettleMs) + new LookAngles(Eased(change.Yaw, usual.Yaw, sway.Yaw), Eased(change.Pitch, usual.Pitch, sway.Pitch)) * trust;
            _easeMs = nowMs;
        }

        private static double Eased(double change, double usual, double sway) => change * usual / Math.Max(usual + sway, change * change);

        private static LookAngles Within(LookAngles off, double most) => off * Math.Min(1, most / Math.Max(off.Length, 1e-9));

        private static double Square(double value) => value * value;
    }
}
