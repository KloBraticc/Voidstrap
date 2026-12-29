namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class FrameDelay
    {
        public const double LeastMs = 1;
        public const double MostMs = 400;
        private const int Frames = 256;
        private const int Depths = 4;
        private const double UsualIntervalMs = 1000.0 / 60;
        private const double Queued = 0.1;
        private const double Memory = 0.998;
        private const double ClearlyBetter = 0.7;
        private const double LeastEvidence = 30;
        private const double MostMissMs = 20;

        private readonly double[] _captured = new double[Frames];
        private readonly double[] _read = new double[Frames];
        private readonly double[] _offsets = new double[Depths];
        private readonly double[] _misses = new double[Depths];
        private long _count;
        private int _depth;

        public FrameDelay() => Array.Fill(_offsets, LagSearch.Usual(UsualIntervalMs));

        public void Saw(double capturedMs)
        {
            if (_count > 0 && capturedMs <= _captured[(_count - 1) % Frames])
                return;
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
            double captured = Start(_count - 1, 0), readMs = captured - lagMs, interval = captured - Start(_count - 1, 1);
            Array.Fill(_read, double.NaN);
            _depth = 0;
            for (int i = 0; i < Depths; i++)
            {
                _offsets[i] = Start(_count - 1, i) - readMs;
                _misses[i] = 0;
                if (_offsets[i] > -Queued * interval)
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

        private double Start(long at, int depth) => _captured[Math.Max(Oldest, at - depth) % Frames];

        private long Find(double capturedMs)
        {
            long at = Math.Max(0, _count - 1);
            while (at > Oldest && _captured[at % Frames] > capturedMs)
                at--;
            return at;
        }
    }
}
