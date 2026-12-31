namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class MomentLoad
    {
        private const int First = 2;

        private const double LeastShare = 0.15;
        private const double MostShare = 0.35;
        private const double UnknownShare = 0.2;
        private const double FreeUse = 0.6;
        private const double SharedWork = 2;
        private const double Heavy = 1.1;
        private const double WorthRaising = 1.2;
        private const double PatienceMs = 1000;
        private const double MostPatienceMs = 120000;
        private const double SettledMs = 20000;
        private const double RetryMs = 30000;
        private const double LongestBurstMs = 3;

        private static int s_count = First;

        private int _images;
        private int _made;
        private double _calmMs;
        private double _patienceMs = PatienceMs;
        private double _raisedAtMs = double.NegativeInfinity;
        private double _loweredAtMs;
        private double _momentMs;

        public int Count => s_count;

        public int Burst => _momentMs > 0 ? (int)Math.Max(1, LongestBurstMs / _momentMs) : s_count;

        private double Average => _images > 0 ? _made / (double)_images : s_count;

        public void Made(int moments)
        {
            _images++;
            _made += moments;
        }

        public double Single(double share) => share * (1 + SharedWork) / (Average + SharedWork);

        public void Adapt(double nowMs, double share, double idle, double windowMs)
        {
            double budget = double.IsFinite(idle) ? Math.Clamp((share + idle) * FreeUse, LeastShare, MostShare) : UnknownShare;
            int fitting = (int)Math.Clamp(budget / share * (Average + SharedWork) - SharedWork, 1, Moments.Most);
            if (_made > 0)
                _momentMs = share * windowMs / _made;
            _images = _made = 0;
            if (share > budget * Heavy && fitting < s_count)
            {
                Lower(nowMs, fitting);
                return;
            }
            _calmMs = fitting >= s_count * WorthRaising ? _calmMs + windowMs : 0;
            if (_calmMs < _patienceMs)
                return;
            s_count = Math.Min(fitting, s_count * 2);
            _calmMs = 0;
            _raisedAtMs = nowMs;
        }

        public void Retry(double nowMs)
        {
            if (s_count > 1 || nowMs - _loweredAtMs < Math.Max(_patienceMs, RetryMs))
                return;
            s_count = First;
            _raisedAtMs = nowMs;
        }

        public void Ease(double nowMs) => Lower(nowMs, Math.Max(1, s_count / 2));

        private void Lower(double nowMs, int count)
        {
            _patienceMs = nowMs - _raisedAtMs < SettledMs ? Math.Min(_patienceMs * 2, MostPatienceMs) : Math.Max(_patienceMs / 2, PatienceMs);
            _calmMs = 0;
            _loweredAtMs = nowMs;
            s_count = count;
        }
    }
}
