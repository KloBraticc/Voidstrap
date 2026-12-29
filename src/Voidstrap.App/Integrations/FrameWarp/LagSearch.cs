namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LagSearch(double memoryMs)
    {
        public const int Lags = 66;
        public const double StepMs = 2;
        public const double LeastMs = -50;
        private const double SampleMs = 100;
        private const double SampleLooks = 3;
        private const double Floor = 0.25 * LookTracker.PixelSquare;
        private const double Closest = 0.9995;
        private const double Strange = 6;
        private const double Doubt = 2.5;
        private const double UsualMs = 4;
        private const double UsualSpreadMs = 20;

        private readonly LookAngles[] _push = new LookAngles[Lags];
        private readonly LookAngles[] _match = new LookAngles[Lags];
        private readonly double[] _evidence = new double[Lags];
        private LookAngles _seen;
        private double _frames;
        private double _samples;

        public int Best { get; private set; }

        public double Evidence => _evidence[Best];

        public double Samples => _samples;

        public double OffsetMs => LeastMs + (Best + Lean()) * StepMs;

        public LookAngles Gain => new(Slope(_push[Best].Yaw, _match[Best].Yaw), Slope(_push[Best].Pitch, _match[Best].Pitch));

        public LookAngles Unexplained => _seen * (new LookAngles(1 - Share(_push[Best].Yaw, _match[Best].Yaw, _seen.Yaw), 1 - Share(_push[Best].Pitch, _match[Best].Pitch, _seen.Pitch)) * (1 / Math.Max(_frames, 1)));

        public LookAngles Info => new(Known(_push[Best].Yaw, _match[Best].Yaw, _seen.Yaw), Known(_push[Best].Pitch, _match[Best].Pitch, _seen.Pitch));

        public double DoubtMs
        {
            get
            {
                int first = 0, last = Lags - 1;
                double least = Evidence - Doubt;
                while (first < Best && _evidence[first] < least)
                    first++;
                while (last > Best && _evidence[last] < least)
                    last--;
                return (last - first) * StepMs;
            }
        }

        public void Clear()
        {
            Array.Clear(_push);
            Array.Clear(_match);
            Array.Clear(_evidence);
            _seen = default;
            _frames = _samples = 0;
        }

        public void Add(ReadOnlySpan<LookAngles> push, LookAngles seen, LookAngles weight, double busyMs, double activity, double passed)
        {
            double keep = Math.Exp(-busyMs / memoryMs);
            LookAngles missed = seen - Gain * push[Best];
            weight = new LookAngles(weight.Yaw * Likely(missed.Yaw, _push[Best].Yaw, _match[Best].Yaw, _seen.Yaw), weight.Pitch * Likely(missed.Pitch, _push[Best].Pitch, _match[Best].Pitch, _seen.Pitch)) * activity;
            _seen = _seen * keep + weight * seen * seen;
            _frames = _frames * keep + activity;
            _samples = _samples * keep + busyMs / Math.Max(SampleMs, passed * SampleLooks);
            int best = 0;
            for (int i = 0; i < Lags; i++)
            {
                LookAngles pushed = _push[i] = _push[i] * keep + weight * push[i] * push[i], matched = _match[i] = _match[i] * keep + weight * push[i] * seen;
                _evidence[i] = -0.5 * _samples * (Math.Log(1 - Share(pushed.Yaw, matched.Yaw, _seen.Yaw)) + Math.Log(1 - Share(pushed.Pitch, matched.Pitch, _seen.Pitch))) - Unusual(i);
                if (_evidence[i] > _evidence[best])
                    best = i;
            }
            Best = best;
        }

        private double Share(double push, double match, double seen) => push > 0 ? Math.Min(match * match / (push * (seen + _frames * Floor)), Closest) : 0;

        private double Known(double push, double match, double seen) => push > 0 ? push * _samples / ((seen + _frames * Floor) * (1 - Share(push, match, seen))) : 0;

        private double Likely(double missed, double push, double match, double seen) =>
            _samples < 3 ? 1 : 1 / (1 + missed * missed * _frames / (Strange * (seen + _frames * Floor) * (1 - Share(push, match, seen))));

        private double Lean()
        {
            if (Best == 0 || Best == Lags - 1)
                return 0;
            double before = _evidence[Best - 1], after = _evidence[Best + 1], bend = before - 2 * _evidence[Best] + after;
            return bend < 0 ? Math.Clamp(0.5 * (before - after) / bend, -0.5, 0.5) : 0;
        }

        private static double Unusual(int lag)
        {
            double off = (LeastMs + lag * StepMs - UsualMs) / UsualSpreadMs;
            return off * off / 2;
        }

        private static double Slope(double push, double match) => push > 0 ? match / push : 0;
    }
}
