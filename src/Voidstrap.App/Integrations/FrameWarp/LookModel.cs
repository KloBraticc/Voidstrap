namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LookModel(MousePath path)
    {
        private const int Frames = 64;
        private const int Lags = 66;
        private const double LagStepMs = 2;
        private const double LagSpanMs = 15;
        private const double GainSpanMs = 80;
        private const double MemoryMs = 1500;
        private const double LeastTravel = 0.12;
        private const double PitchShare = 0.77;
        private const double ClearlyCloser = 0.15;
        private const double Evidence = 6;
        private const double WidestDoubtMs = 16;
        private const double SettleFrames = 30;

        private readonly Bank[] _banks = [new Bank(), new Bank()];
        private readonly double[] _times = new double[Frames];
        private readonly LookAngles[] _poses = new LookAngles[Frames];
        private readonly LookAngles[] _doubts = new LookAngles[Frames];
        private readonly double[] _slides = new double[Frames];
        private readonly GainAxis _yaw = new();
        private readonly GainAxis _pitch = new();
        private long _count;
        private LookAngles _seen;
        private double _travel;
        private double _frames;
        private int _settled;

        public double Expected { get; set; }

        public bool Pointer { get; private set; }

        public double LagMs { get; private set; }

        public LookAngles Gain { get; private set; }

        public bool Ready { get; private set; }

        public void Restart(double capturedMs)
        {
            _count = 1;
            _times[0] = capturedMs;
            _poses[0] = _doubts[0] = default;
            _slides[0] = 0;
        }

        public void Add(double capturedMs, LookAngles turn, LookAngles doubt, double slide, double jitterMs)
        {
            double passed = capturedMs - _times[(_count - 1) % Frames];
            long at = _count % Frames, before = (_count - 1) % Frames;
            _times[at] = capturedMs;
            _poses[at] = _poses[before] + turn;
            _doubts[at] = _doubts[before] + doubt;
            _slides[at] = _slides[before] + slide;
            _count++;
            double activity = Math.Min(1, turn.Length / passed / 0.00025);
            double keep = Math.Exp(-passed * activity / MemoryMs);
            long from = Before(capturedMs - LagSpanMs) % Frames;
            LookAngles seen = _poses[at] - _poses[from], weight = Weight(from, at);
            _seen = _seen * keep + weight * seen * seen;
            _travel = _travel * keep + turn.Length * Math.Min(1, Math.Max(weight.Yaw, weight.Pitch) * 4);
            _frames = _frames * keep + 1;
            for (int b = 0; b < _banks.Length; b++)
            {
                for (int i = 0; i < Lags; i++)
                {
                    double lag = i * LagStepMs;
                    _banks[b].Add(i, keep, path.At(capturedMs - lag, b == 1) - path.At(_times[from] - lag, b == 1), seen, weight);
                }
            }
            Choose();
            if (!Ready)
                return;
            from = Before(capturedMs - GainSpanMs) % Frames;
            seen = _poses[at] - _poses[from];
            LookAngles moved = path.At(capturedMs - LagMs, Pointer) - path.At(_times[from] - LagMs, Pointer);
            LookAngles slip = turn * (jitterMs / passed);
            doubt = _doubts[at] - _doubts[from] + slip * slip;
            slide = _slides[at] - _slides[from];
            _yaw.Add(moved.Yaw, seen.Yaw, doubt.Yaw, slide, passed, activity);
            _pitch.Add(moved.Pitch, seen.Pitch, doubt.Pitch, slide, passed, activity);
            LookAngles wanted = new(
                _yaw.Settled(Expected, _pitch, 1 / PitchShare),
                _pitch.Settled(Expected * PitchShare, _yaw, PitchShare)
            );
            Gain = Gain == default ? wanted : Gain + (wanted - Gain) * 0.3;
        }

        private LookAngles Weight(long from, long at)
        {
            LookAngles doubt = _doubts[at] - _doubts[from];
            return new LookAngles(1 / (1 + doubt.Yaw / LookTracker.PixelSquare), 1 / (1 + doubt.Pitch / LookTracker.PixelSquare));
        }

        private long Before(double timeMs)
        {
            long oldest = Math.Max(0, _count - Frames), at = _count - 2;
            while (at > oldest && _times[at % Frames] > timeMs)
                at--;
            return at;
        }

        private void Choose()
        {
            double total = _seen.Yaw + _seen.Pitch;
            if (total <= 0 || _travel < LeastTravel)
                return;
            int bank = Pointer ? 1 : 0;
            (int best, double score) = _banks[bank].Best();
            (int otherBest, double otherScore) = _banks[bank ^ 1].Best();
            double margin = total * 0.01;
            if (otherScore > score + margin || otherScore > score - margin && Miss(bank ^ 1, otherBest) + ClearlyCloser < Miss(bank, best))
            {
                Pointer = !Pointer;
                (best, score) = (otherBest, otherScore);
                bank ^= 1;
                ResetGain();
            }
            double lag = (best + _banks[bank].Lean(best)) * LagStepMs;
            if (!Ready)
                _settled = 0;
            LagMs += (lag - LagMs) * Math.Max(0.1, 1 - _settled++ / SettleFrames);
            Ready = score > total * (Ready ? 0.6 : 0.85) && (Ready || _banks[bank].Span(score - Evidence * (total - score) / _frames) * LagStepMs < WidestDoubtMs);
        }

        private double Miss(int bank, int lag)
        {
            double gain = _banks[bank].Gain(lag);
            return Expected > 0 && gain > 0 ? Math.Abs(Math.Log(gain / Expected)) : 0;
        }

        private void ResetGain()
        {
            _yaw.Clear();
            _pitch.Clear();
        }

        private sealed class GainAxis
        {
            private const double LongMs = 6000;
            private const double RecentMs = 400;
            private const double ShortMs = 80;
            private const double StrangeMs = 120;
            private const double Surprise = 0.2;
            private const double Exactness = 0.05;
            private const double Wander = 0.03;
            private const double Certain = 4;

            private Sums _long;
            private Sums _recent;
            private Sums _short;
            private double _strangeMs;

            public double Value => _long.Push > 0 ? _long.Match / _long.Push : 0;

            public double Info => _long.Push;

            public void Clear()
            {
                _long = _recent = _short = default;
                _strangeMs = 0;
            }

            public void Add(double push, double turn, double doubt, double slide, double passed, double activity)
            {
                double lived = passed * activity, weight = passed / GainSpanMs / Math.Max(doubt, 1e-12);
                double most = Square(push / Math.Max(slide, 1e-9));
                _short.Add(push, turn, weight, lived / ShortMs, most);
                double value = Value;
                bool strange = value != 0 && _short.Push > 0 && Math.Abs(_short.Match / _short.Push - value) > Math.Max(Surprise * Math.Abs(value), 4 / Math.Sqrt(_short.Push));
                _strangeMs = strange ? _strangeMs + lived : 0;
                if (_strangeMs > StrangeMs)
                {
                    _long = _recent = _short;
                    _strangeMs = 0;
                }
                else if (!strange)
                {
                    _long.Add(push, turn, weight, lived / LongMs, most);
                    _recent.Add(push, turn, weight, lived / RecentMs, most);
                }
            }

            public double Settled(double expected, GainAxis other, double share)
            {
                double value = Value, info = Info, sign = value * Math.Sqrt(info) < -Certain ? -1 : 1;
                if (other.Info > 0)
                {
                    double size = Math.Abs(other.Value) * share, pull = 1 / (Square(share) / other.Info + Square(Exactness * size));
                    value = (value * info + sign * size * pull) / (info + pull);
                    info += pull;
                }
                if (expected > 0 && Math.Abs(value * sign - expected) < Math.Max(Exactness * expected, 3 / Math.Sqrt(Math.Max(info, 1e-12))))
                    value = sign * expected;
                double hold = 1 / Square(Math.Max(Wander * Math.Abs(value), 1e-9));
                return (_recent.Match + value * hold) / (_recent.Push + hold);
            }

            private static double Square(double value) => value * value;
        }

        private struct Sums
        {
            public double Push;
            public double Match;

            public void Add(double push, double turn, double weight, double age, double most)
            {
                double keep = Math.Exp(-age), evidence = weight * push * push;
                Push *= keep;
                Match *= keep;
                double part = evidence > 0 ? Math.Clamp((most - Push) / evidence, 0, 1) : 0;
                Push += part * evidence;
                Match += part * weight * push * turn;
            }
        }

        private sealed class Bank
        {
            private readonly LookAngles[] _push = new LookAngles[Lags];
            private readonly LookAngles[] _match = new LookAngles[Lags];

            public void Add(int lag, double keep, LookAngles push, LookAngles turn, LookAngles weight)
            {
                _push[lag] = _push[lag] * keep + weight * push * push;
                _match[lag] = _match[lag] * keep + weight * push * turn;
            }

            public (int Lag, double Score) Best()
            {
                int best = 0;
                double most = -1;
                for (int i = 0; i < Lags; i++)
                {
                    double score = Score(i);
                    if (score <= most)
                        continue;
                    most = score;
                    best = i;
                }
                return (best, most);
            }

            public int Span(double least)
            {
                int first = 0, last = Lags - 1;
                while (first < last && Score(first) < least)
                    first++;
                while (last > first && Score(last) < least)
                    last--;
                return last - first;
            }

            public double Lean(int lag)
            {
                if (lag == 0 || lag == Lags - 1)
                    return 0;
                double before = Score(lag - 1), middle = Score(lag), after = Score(lag + 1);
                double bend = before - 2 * middle + after;
                return bend < 0 ? Math.Clamp(0.5 * (before - after) / bend, -0.5, 0.5) : 0;
            }

            public double Gain(int lag)
            {
                double push = _push[lag].Yaw + _push[lag].Pitch;
                return push > 0 ? Math.Abs(_match[lag].Yaw + _match[lag].Pitch) / push : 0;
            }

            private double Score(int lag) => Part(_push[lag].Yaw, _match[lag].Yaw) + Part(_push[lag].Pitch, _match[lag].Pitch);

            private static double Part(double push, double match) => push > 0 ? match * match / push : 0;
        }
    }
}
