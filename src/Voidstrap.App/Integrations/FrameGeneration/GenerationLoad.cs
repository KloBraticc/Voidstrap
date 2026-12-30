namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GenerationLoad
    {
        private const int MostOwed = 2;
        private const double MostMissed = 2;
        private const double ForgivenPerMs = 0.0025;
        private const double LongestOwedMs = 200;
        private const double TogetherMs = 1;
        private const double TrialMs = 250;
        private const double LongestTrialMs = 1500;
        private const double SlowMs = 200;
        private const double ShortestHoldMs = 4000;
        private const double LongestHoldMs = 60000;
        private const double ShortestPauseMs = 1000;
        private const double LongestPauseMs = 10000;
        private const double LongestCostlyPauseMs = 60000;
        private const double StableMs = 5000;

        private int _owed;
        private double _missed;
        private double _missedAtMs;
        private double _capturedAtMs;
        private double _owedSinceMs;
        private bool _eased;
        private double _startedAtMs;
        private double _behindAtMs;
        private double _slowSinceMs;
        private double _easeAtMs;
        private double _holdMs = ShortestHoldMs;
        private double _pausedAtMs = double.NegativeInfinity;
        private double _pauseMs = ShortestPauseMs;

        public int Step { get; private set; } = 1;

        public bool Proven { get; private set; }

        public void Start(double nowMs)
        {
            Proven = false;
            _owed = 0;
            _missed = 0;
            _startedAtMs = nowMs;
            _behindAtMs = nowMs;
            _slowSinceMs = nowMs;
            _easeAtMs = nowMs + _holdMs;
        }

        public void Resume(double nowMs)
        {
            _owed = 0;
            _missed = 0;
            _startedAtMs = _behindAtMs = _slowSinceMs = nowMs;
        }

        public void FrameCaptured(double nowMs)
        {
            bool together = nowMs - _capturedAtMs < TogetherMs;
            _capturedAtMs = nowMs;
            if (together && _owed > 0)
                return;
            if (_owed == 0)
                _owedSinceMs = nowMs;
            if (_owed < MostOwed)
            {
                _owed++;
                return;
            }
            double forgiven = Math.Max(0, _missed - (nowMs - _missedAtMs) * ForgivenPerMs);
            _missed = nowMs - _owedSinceMs < LongestOwedMs ? forgiven + 1 : MostMissed;
            _missedAtMs = nowMs;
        }

        public void ImageReady(double nowMs)
        {
            _owedSinceMs = nowMs;
            if (_owed > 0)
                _owed--;
        }

        public bool KeepsUp(double nowMs)
        {
            if (Proven)
                return _missed < MostMissed;
            if (_owed > 1)
                _behindAtMs = nowMs;
            _missed = 0;
            Proven = nowMs - _behindAtMs >= TrialMs;
            return nowMs - _startedAtMs < LongestTrialMs;
        }

        public void Adapt(double nowMs, double waitMs, double intervalMs, int mostStep)
        {
            if (waitMs <= intervalMs * 1.5)
                _slowSinceMs = nowMs;
            else if (nowMs - _slowSinceMs >= SlowMs)
                Reduce(nowMs, mostStep);
            if (Step == 1 || nowMs < _easeAtMs || waitMs > intervalMs * 1.1)
                return;
            Step--;
            _eased = true;
            _easeAtMs = nowMs + _holdMs;
        }

        public bool Reduce(double nowMs, int mostStep)
        {
            if (nowMs >= _easeAtMs)
                _holdMs = ShortestHoldMs;
            else if (_eased)
                _holdMs = Math.Min(_holdMs * 2, LongestHoldMs);
            _eased = false;
            _slowSinceMs = nowMs;
            _easeAtMs = nowMs + _holdMs;
            if (Step >= mostStep)
                return false;
            Step++;
            return true;
        }

        public double Pause(double nowMs, bool costly)
        {
            double longest = costly ? LongestCostlyPauseMs : LongestPauseMs;
            _pauseMs = nowMs - _pausedAtMs < _pauseMs + StableMs ? Math.Min(_pauseMs * 2, longest) : ShortestPauseMs;
            _pausedAtMs = nowMs;
            return _pauseMs;
        }
    }
}
