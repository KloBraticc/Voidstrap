namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameDelay
    {
        public const double LeastMs = 3;
        public const double MostMs = 400;
        private const int Frames = 256;
        private const int Depths = 4;
        private const double UsualIntervalMs = 1000.0 / 60;
        private const double Queued = 0.1;
        private const double Memory = 0.998;
        private const double ClearlyBetter = 0.7;
        private const double LeastEvidence = 30;
        private const double MostMissMs = 20;
        private const int Averaged = 7;
        private const double LongInterval = 3;
        private const double IntervalPace = 0.1;

        private readonly double[] _captured = new double[Frames];
        private readonly double[] _read = new double[Frames];
        private readonly double[] _offsets = new double[Depths];
        private readonly double[] _misses = new double[Depths];
        private long _count;
        private int _depth;
        private double _intervalMs = UsualIntervalMs;

        public FrameDelay() => Array.Fill(_offsets, LagSearch.Usual(UsualIntervalMs));

        public void Saw(double capturedMs)
        {
            if (_count > 0)
            {
                double interval = capturedMs - _captured[(_count - 1) % Frames];
                if (interval <= 0)
                    return;
                _intervalMs += (Math.Min(interval, LongInterval * _intervalMs) - _intervalMs) * IntervalPace;
            }
            long at = _count++ % Frames;
            _captured[at] = capturedMs;
            _read[at] = double.NaN;
        }

        public double UsualReadMs(double capturedMs) => Start(Find(capturedMs), _depth) - _offsets[_depth];

        public double ReadMs(double capturedMs)
        {
            long at = Find(capturedMs);
            double read = _read[at % Frames];
            return double.IsNaN(read) ? Math.Min(Start(at, _depth) - _offsets[_depth], _captured[at % Frames] - LeastMs) : read;
        }

        public void Begin(double lagMs)
        {
            long newest = _count - 1, first = Math.Max(Oldest, newest - Averaged);
            Array.Fill(_read, double.NaN);
            Array.Clear(_misses);
            _depth = 0;
            for (int i = 0; i < Depths; i++)
            {
                double earlier = 0;
                for (long at = first; at <= newest; at++)
                    earlier += Start(at, 0) - Start(at, i);
                earlier /= newest - first + 1;
                _offsets[i] = lagMs - earlier;
                if (i > 0 && _offsets[i] > -Queued * earlier / i)
                    _depth = i;
            }
        }

        public void Settle(double capturedMs, double readMs, double laterMs)
        {
            _read[Find(capturedMs) % Frames] = readMs;
            _offsets[_depth] += laterMs;
        }

        public void Compare(double capturedMs, double readMs, double weight, double share, double usualMs)
        {
            long at = Find(capturedMs);
            for (int i = 0; i < Depths; i++)
            {
                double miss = Start(at, i) - _offsets[i] - readMs, strange = Math.Clamp(Math.Abs(miss) - usualMs, 0, MostMissMs);
                _misses[i] = _misses[i] * Memory + weight * strange * strange;
                if (i != _depth)
                    _offsets[i] += miss * share;
            }
            int best = _depth;
            for (int i = 0; i < Depths; i++)
            {
                if (_misses[i] < _misses[best])
                    best = i;
            }
            if (_misses[best] + LeastEvidence < _misses[_depth] * ClearlyBetter)
                _depth = best;
        }

        private long Oldest => Math.Max(0, _count - Frames);

        private double Start(long at, int depth)
        {
            double start = _captured[at % Frames];
            for (; depth > 0; depth--, at--)
                start -= at > Oldest ? Math.Min(_captured[at % Frames] - _captured[(at - 1) % Frames], LongInterval * _intervalMs) : _intervalMs;
            return start;
        }

        private long Find(double capturedMs)
        {
            long at = Math.Max(0, _count - 1);
            while (at > Oldest && _captured[at % Frames] > capturedMs)
                at--;
            return at;
        }
    }
}
