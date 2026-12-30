using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensTracker
    {
        private const double Usual = 0.714;
        private const double Shortest = 0.27;
        private const double Longest = 3;
        private const double Typical = 0.6;
        private const double FirstDoubt = 0.35;
        private const double SkipDoubt = 0.05;
        private const double JumpDoubt = 0.5;
        private const double ScaleDoubt = 0.8;
        private const double PaceKeep = 0.5;
        private const double PaceFade = 0.2;
        private const double LeastSlack = 0.004;
        private const double ZoomSlack = 0.02;
        private const double SlackMs = 16;
        private const double MostSlack = 0.08;
        private const double UsualScale = 0.05;
        private const double Lucky = 3;
        private const double LeastLucky = 0.5;
        private const double Alike = 0.5;
        private const double JumpProof = 4;
        private const double ScaleProof = 14;
        private const double ZoomedProof = 10;
        private const double PatientLook = 0.7;
        private const double ReturnProof = 2.5;
        private const double LoseProof = 6;
        private const double BlindMs = 500;
        private const double BlindCost = 2;
        private const double Unlikely = 4;
        private const double AimedZoom = 0.15;
        private const double AimedMs = 400;
        private const double NoZoom = 0.01;
        private const double Homesick = 0.01;
        private const double AwayMs = 1000;
        private const double Turning = 0.003;
        private const double Quiet = 0.0006;
        private const double TrendMs = 60;
        private const double SeenZoom = 4;
        private const double MostZoom = 0.7;
        private const double LeastRescale = 0.22;
        private const double LongestZoomMs = 900;
        private const double StepBias = 0.25;
        private const double Absorbed = 0.7;
        private const double UsualLurch = 0.025;
        private const int MostLooks = 1000;
        private const double AimedProof = 3;
        private const double LeastAimed = 0.12;
        private const double AimedDoubt = 0.35;
        private const double Contested = 1;
        private const double ProbeTurn = 0.006;
        private const double ProbeMs = 400;
        private const double ProbeCost = 1.2;
        private const float ProbeShare = 0.25f;
        private const double AskedMs = 500;
        private const double MostAsked = 6;
        private const double CostPace = 0.3;
        private const double UnprovenMs = 1500;
        private const double ProbedOff = 0.12;
        private const double ProbedDoubt = 0.1;
        private const double UnprovenDoubt = 0.3;
        private const double CalmTurn = 0.04;
        private const double CalmCost = 1.2;
        private const double CalmFall = 0.4;

        private readonly LensFilter _current = new();
        private readonly LensFilter _jump = new();
        private readonly LensFilter _rescale = new();
        private readonly LensFilter _loose = new();
        private readonly LensFilter _return = new();
        private readonly LensFilter _home = new();
        private readonly LensFilter _aimed = new();
        private readonly LensMemory _memory = new();
        private double _height;
        private double _guess;
        private double _pace;
        private double _slack;
        private double _blind;
        private double _trend;
        private double _zoomed;
        private double _awayMs;
        private double _cost;
        private double _unprovenMs = UnprovenMs;
        private double _movedMs;
        private double _asked;
        private bool _settled;
        private int _side;
        private int _looks;

        public double Focal { get; private set; }

        public double Scale => Math.Exp(_current.Scale);

        public int Changes { get; private set; }

        public double Caution => _memory.Caution;

        public void Resize(int height)
        {
            if (_height == height)
                return;
            _height = height;
            Focal = Usual * height;
            _current.Begin(Math.Log(Focal), FirstDoubt * FirstDoubt);
            _memory.Begin(Math.Log(Shortest * height), _current.Focal);
            Rest();
        }

        public LensGuess Expect(double passedMs)
        {
            double change = Math.Clamp(_pace * passedMs, -0.2, 0.2);
            _guess = Bounded(_current.Focal + change);
            _slack = Math.Clamp((LeastSlack + ZoomSlack * _zoomed) * Math.Sqrt(passedMs / SlackMs) + Math.Abs(change), LeastSlack, MostSlack);
            return new LensGuess(Math.Exp(_guess), Math.Exp(_current.Focal - _guess) - 1, _slack);
        }

        public void Skip()
        {
            _current.Blur(SkipDoubt * SkipDoubt);
            Rest();
        }

        public float Probe(in CameraHint hint)
        {
            bool turning = hint.Along > 0 && hint.Turn.X * hint.Turn.X + hint.Turn.Y * hint.Turn.Y > ProbeTurn * ProbeTurn;
            return turning && (_unprovenMs > ProbeMs || _cost > ProbeCost) ? ProbeShare : 0;
        }

        public CameraFit Add(in CameraGauge fine, in LensProbe probe, in CameraFit fit, in CameraHint hint, in MouseTurn mouse, double passedMs)
        {
            if (!fine.Sound)
            {
                Skip();
                return fit;
            }
            bool pushed = mouse.Known && mouse.Push.Length() > Turning;
            _cost += (fine.Cost - _cost) * CostPace;
            _blind = fine.Fresh || fine.Cost > BlindCost ? 1 : _blind * Math.Exp(-passedMs / BlindMs);
            _zoomed = Math.Min(1, _zoomed * Math.Exp(-passedMs / AimedMs) + Math.Max(0, Math.Abs(fine.Mean.Z) - NoZoom) / AimedZoom);
            _home.Score += pushed ? passedMs * Homesick * Math.Exp(-_awayMs / AwayMs) : 0;
            _awayMs += passedMs;
            LensLook look = Look(fine, probe, fit, hint, mouse, passedMs);
            double usual = _current.Follow(look), most = Math.Clamp(Lucky * passedMs / SlackMs, LeastLucky, Lucky), alike = Alike * Math.Min(1, passedMs / SlackMs), worth = 0;
            alike *= Math.Clamp((CalmCost - fine.Cost) / CalmFall, 0, 1) / (1 + Math.Pow(Math.Max(mouse.Push.Length(), Math.Abs(fine.Mean.X) + Math.Abs(fine.Mean.Y)) / CalmTurn, 2));
            LensFilter? better = null;
            Compare(_jump, JumpProof + Unlikely * (1 - _blind));
            Compare(_loose, LoseProof);
            Compare(_rescale, Math.Abs(_rescale.Scale - _current.Scale) < LeastRescale ? double.MaxValue : ScaleProof + Unlikely * _blind * (1 - _zoomed) - ZoomedProof * _zoomed);
            Compare(_return, ReturnProof);
            Compare(_home, ReturnProof);
            Compare(_aimed, AimedProof);
            if (better != null)
            {
                Changes++;
                if (better != _jump)
                    _awayMs = 0;
                _current.Copy(better);
                if (better == _aimed)
                    _current.Free(AimedDoubt * AimedDoubt);
            }
            Renew(better != null);
            _current.Bound(Math.Log(Shortest * _height), Math.Log(Longest * _height));
            Focal = Math.Exp(_current.Focal);
            if (pushed && !_current.Loose && _aimed.Score <= Contested && _rescale.Score <= Contested)
                _memory.Learn(_current.Focal, _current.Scale, passedMs);
            _memory.Judge(_current.Focal, _current.Scale);
            _pace = _pace * PaceFade * PaceKeep + _current.Change / passedMs * (1 - PaceKeep);
            return fine.Settled(fit, _current.Focal - _guess, _current.Doubt);

            void Compare(LensFilter other, double proof)
            {
                if (!other.Alive)
                    return;
                other.Score = Math.Max(other.Score, 0) + Math.Clamp((other.Follow(look) - usual) * alike, -most, other == _rescale || other == _aimed || other == _loose ? Math.Min(most, PatientLook + most * _zoomed) : most);
                if (other.Score - proof <= worth)
                    return;
                worth = other.Score - proof;
                better = other;
            }
        }

        private LensLook Look(in CameraGauge fine, in LensProbe probe, in CameraFit fit, in CameraHint hint, in MouseTurn mouse, double passedMs)
        {
            CameraGauge gauge = fine;
            _looks = Math.Min(_looks + 1, MostLooks);
            _unprovenMs += passedMs;
            _asked *= Math.Exp(-passedMs / AskedMs);
            double green = 1 / Math.Pow(_looks, 3);
            if (probe.Sound)
            {
                double wider = probe.Find(out double doubt);
                bool proven = Math.Abs(wider) < ProbedOff && doubt < 2 * ProbedOff;
                _asked = _settled ? Math.Min(_asked + 1, MostAsked) : 1;
                _settled |= proven;
                doubt *= Math.Sqrt(_asked);
                gauge = proven ? fine : fine.Probed(wider, doubt);
                _unprovenMs = proven ? 0 : Math.Max(_unprovenMs, UnprovenMs);
                if (Math.Abs(wider) > 2 * doubt)
                    _current.Blur(wider * wider * ProbedDoubt);
            }
            else if (_unprovenMs >= UnprovenMs)
                green += UnprovenDoubt * UnprovenDoubt;
            double slide = _guess - _current.Focal, zoom = gauge.Mean.Z, slipped = -zoom - slide, keep = Math.Exp(-passedMs / TrendMs), step = fit.Step.Z, lurch = hint.Along > 0 ? step - (hint.Drift + Vector3.Cross(hint.Orbit, fit.Turn)).Z : 0;
            double hidden = Absorbed * Absorbed * Math.Max(0, lurch * lurch - UsualLurch * UsualLurch), bias = StepBias * StepBias * step * step + hidden;
            double noise = gauge.SpreadY.W * gauge.Strain + LensFilter.ZoomError * LensFilter.ZoomError;
            _trend = _trend * keep - zoom * (1 - keep);
            bool moving = slipped * slipped > SeenZoom * (noise + bias) || _trend * _trend > SeenZoom * (noise * (1 - keep) / (1 + keep) + bias);
            _movedMs = !moving ? Math.Max(0, _movedMs - passedMs * 2) : _side == Math.Sign(zoom) ? passedMs : _movedMs + passedMs;
            _side = moving ? Math.Sign(-zoom) : _side;
            moving &= _movedMs < LongestZoomMs;
            double opened = Quiet * Quiet * passedMs / SlackMs + slide * slide / 4 + hidden + (moving ? Math.Min(slipped * slipped, MostZoom * MostZoom) : 0);
            return new LensLook(gauge, mouse, _guess, Math.Log(Typical * _height), slide, opened, bias, green, passedMs);
        }

        private void Rest()
        {
            _pace = _trend = _movedMs = _asked = 0;
            _blind = 1;
            _looks = 0;
            _settled = false;
            _unprovenMs = UnprovenMs;
            Renew(true);
        }

        private void Renew(bool all)
        {
            bool away = Math.Abs(_current.Scale) > UsualScale;
            if (Reborn(_jump, all))
                _jump.Blur(JumpDoubt * JumpDoubt);
            if (Reborn(_rescale, all))
            {
                _rescale.Loose = false;
                _rescale.Free(ScaleDoubt * ScaleDoubt);
            }
            if (Reborn(_loose, all))
                (_loose.Alive, _loose.Loose) = (!_current.Loose, true);
            if (Reborn(_return, all))
            {
                (_return.Alive, _return.Loose) = (_current.Loose || away, false);
                _return.Fix(0, false);
            }
            if (Reborn(_aimed, all))
            {
                double scale = _memory.Scale(_current.Focal, _current.Scale);
                (_aimed.Alive, _aimed.Loose) = (!_current.Loose && Math.Abs(scale - _current.Scale) > LeastAimed, false);
                _aimed.Fix(scale, false);
            }
            if (Reborn(_home, all))
            {
                (_home.Alive, _home.Loose) = (away, false);
                _home.Fix(0, true);
            }
        }

        private bool Reborn(LensFilter filter, bool all)
        {
            if (!all && filter.Alive && filter.Score > 0)
                return false;
            filter.Copy(_current);
            return true;
        }

        private double Bounded(double focal) => Math.Clamp(focal, Math.Log(Shortest * _height), Math.Log(Longest * _height));
    }
}
