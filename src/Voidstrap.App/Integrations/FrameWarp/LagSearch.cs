namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LagSearch(double memoryMs)
    {
        public const int Lags = 90;
        private const double SampleMs = 100;
        private const double SampleLooks = 3;
        private const double Floor = 0.25 * LookTracker.PixelSquare;
        private const double Closest = 0.9995;
        private const double Strange = 6;
        private const double Doubt = 2.5;
        private const double UsualMs = 12;
        private const double UsualFrames = 0.1;
        private const double NearMs = 5;
        private const double Spread = 0.5;
        private const double KnownWeight = 4;
        private const double Hunch = 5 * LookTracker.Pixel;
        private const double Unusual = 0.5;
        private const double MostUnusual = 3;

        private static readonly double[] s_lags = CreateLags();

        private readonly LookAngles[] _push = new LookAngles[Lags];
        private readonly LookAngles[] _match = new LookAngles[Lags];
        private readonly double[] _evidence = new double[Lags];
        private readonly double[] _known = new double[Lags];
        private LookAngles _seen;
        private double _frames;
        private double _samples;
        private double _usualMs = UsualMs;
        private int _best;
        private int _bestKnown;
        private LookAngles _hunch;
        private LookAngles _usual;

        public double Evidence => _evidence[_best];

        public double Samples => _samples;

        public double LagMs => Lean(_evidence, _best);

        public double DoubtMs => Width();

        public double KnownLagMs => Lean(_known, _bestKnown);

        public double KnownEvidence => _known[_bestKnown];

        public LookAngles KnownGain => new(Lean(_push[_bestKnown].Yaw, _match[_bestKnown].Yaw, _hunch.Yaw, _usual.Yaw), Lean(_push[_bestKnown].Pitch, _match[_bestKnown].Pitch, _hunch.Pitch, _usual.Pitch));

        public LookAngles Gain => new(Slope(_push[_best].Yaw, _match[_best].Yaw), Slope(_push[_best].Pitch, _match[_best].Pitch));

        public LookAngles Unexplained => _seen * (new LookAngles(1 - Share(_push[_best].Yaw, _match[_best].Yaw, _seen.Yaw), 1 - Share(_push[_best].Pitch, _match[_best].Pitch, _seen.Pitch)) * (1 / Math.Max(_frames, 1)));

        public LookAngles Info => new(Known(_push[_best].Yaw, _match[_best].Yaw, _seen.Yaw), Known(_push[_best].Pitch, _match[_best].Pitch, _seen.Pitch));

        public static double At(int i) => s_lags[i];

        public static double Usual(double intervalMs) => UsualMs + intervalMs * UsualFrames;

        public double KnownAt(double lagMs)
        {
            int after = 1;
            while (after < Lags - 1 && s_lags[after] < lagMs)
                after++;
            double share = Math.Clamp((lagMs - s_lags[after - 1]) / (s_lags[after] - s_lags[after - 1]), 0, 1);
            return _known[after - 1] + (_known[after] - _known[after - 1]) * share;
        }

        public void Clear()
        {
            Array.Clear(_push);
            Array.Clear(_match);
            Array.Clear(_evidence);
            Array.Clear(_known);
            _seen = default;
            _frames = _samples = 0;
        }

        public void Add(ReadOnlySpan<LookAngles> push, LookAngles seen, LookAngles weight, LookAngles usual, double busyMs, double activity, double passed)
        {
            double keep = Math.Exp(-busyMs / memoryMs);
            LookAngles missed = seen - Gain * push[_best];
            weight = new LookAngles(weight.Yaw * Likely(missed.Yaw, _push[_best].Yaw, _match[_best].Yaw, _seen.Yaw), weight.Pitch * Likely(missed.Pitch, _push[_best].Pitch, _match[_best].Pitch, _seen.Pitch)) * activity;
            _seen = _seen * keep + weight * seen * seen;
            _frames = _frames * keep + activity;
            _samples = _samples * keep + busyMs / Math.Max(SampleMs, passed * SampleLooks);
            _usualMs += (Usual(passed) - _usualMs) * (1 - keep);
            _usual = usual;
            _hunch = usual.Yaw > 0 ? new LookAngles(Hunch * Hunch / (usual.Yaw * usual.Yaw), Hunch * Hunch / (usual.Pitch * usual.Pitch)) : default;
            int best = 0, known = 0;
            for (int i = 0; i < Lags; i++)
            {
                LookAngles pushed = _push[i] = _push[i] * keep + weight * push[i] * push[i], matched = _match[i] = _match[i] * keep + weight * push[i] * seen;
                double unusual = Unlikely(s_lags[i]);
                _evidence[i] = -0.5 * _samples * (Math.Log(1 - Share(pushed.Yaw, matched.Yaw, _seen.Yaw)) + Math.Log(1 - Share(pushed.Pitch, matched.Pitch, _seen.Pitch))) - unusual;
                _known[i] = usual.Yaw > 0
                    ? KnownWeight * _samples * (Followed(pushed.Yaw, matched.Yaw, _seen.Yaw, _hunch.Yaw, usual.Yaw) + Followed(pushed.Pitch, matched.Pitch, _seen.Pitch, _hunch.Pitch, usual.Pitch)) - unusual - Odd(pushed, matched, usual)
                    : 0;
                if (_evidence[i] > _evidence[best])
                    best = i;
                if (_known[i] > _known[known])
                    known = i;
            }
            _best = best;
            _bestKnown = known;
        }

        private double Share(double push, double match, double seen) => push > 0 ? Math.Min(match * match / (push * (seen + _frames * Floor)), Closest) : 0;

        private double Followed(double push, double match, double seen, double hunch, double usual)
        {
            double gain = Lean(push, match, hunch, usual);
            return -0.5 * Math.Log(1 - Math.Min(gain * (2 * match - gain * push) / (seen + _frames * Floor), Closest));
        }

        private double Odd(LookAngles push, LookAngles match, LookAngles usual)
        {
            double pushed = push.Yaw * usual.Yaw * usual.Yaw + push.Pitch * usual.Pitch * usual.Pitch, along = match.Yaw * usual.Yaw + match.Pitch * usual.Pitch;
            double odd = Math.Log(Math.Max((along + Hunch * Hunch) / (pushed + Hunch * Hunch), 1e-3)) / Unusual;
            return Math.Min(odd * odd / 2, MostUnusual);
        }

        private static double Lean(double push, double match, double hunch, double usual) => hunch > 0 ? (match + hunch * usual) / (push + hunch) : 0;

        private double Known(double push, double match, double seen) => push > 0 ? push * _samples / ((seen + _frames * Floor) * (1 - Share(push, match, seen))) : 0;

        private double Likely(double missed, double push, double match, double seen) =>
            _samples < 3 ? 1 : 1 / (1 + missed * missed * _frames / (Strange * (seen + _frames * Floor) * (1 - Share(push, match, seen))));

        private double Unlikely(double lagMs)
        {
            double off = Math.Log((lagMs + NearMs) / (_usualMs + NearMs)) / Spread;
            return off * off / 2;
        }

        private static double Lean(double[] evidence, int best)
        {
            if (best == 0 || best == Lags - 1)
                return s_lags[best];
            double before = s_lags[best - 1], at = s_lags[best], after = s_lags[best + 1];
            double rise = (evidence[best] - evidence[best - 1]) / (at - before), fall = (evidence[best + 1] - evidence[best]) / (after - at), bend = (fall - rise) / (after - before);
            return bend < 0 ? Math.Clamp((before + at) / 2 - rise / (2 * bend), (before + at) / 2, (at + after) / 2) : at;
        }

        private double Width()
        {
            int first = 0, last = Lags - 1;
            double least = Evidence - Doubt;
            while (first < _best && _evidence[first] < least)
                first++;
            while (last > _best && _evidence[last] < least)
                last--;
            return s_lags[last] - s_lags[first];
        }

        private static double[] CreateLags()
        {
            double[] lags = new double[Lags];
            for (int i = 1; i < Lags; i++)
                lags[i] = lags[i - 1] + (i < 32 ? 2 : i < 52 ? 4 : i < 72 ? 6 : 8);
            return lags;
        }

        private static double Slope(double push, double match) => push > 0 ? match / push : 0;
    }
}
