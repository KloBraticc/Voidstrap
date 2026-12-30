namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpLoad
    {
        private const double MostShare = 0.18;
        private const double LittleShare = 0.07;
        private const double PatienceMs = 10000;
        private const double MostPatienceMs = 300000;
        private const double BusyPatience = 3;
        private const double PromptMs = 40;
        private const double PromptFrames = 3;
        private const double Prompt = 0.7;
        private const double Enough = 1;
        private const double Extreme = 4;
        private const double SettleMs = 1500;

        private static int s_step = -1;
        private static int s_usual = -1;

        private double _changedAtMs;
        private double _patienceMs = PatienceMs;
        private double _burden;
        private double _delay;
        private bool _raised;

        public WarpLoad(bool sharesMemory)
        {
            if (s_step < 0)
                s_step = sharesMemory ? WarpEffort.SharedMemoryStep : 0;
        }

        public WarpEffort Effort => WarpEffort.Steps[s_step];

        public int Step => s_step;

        public bool Adapt(double share, double tookMs, double intervalMs, bool canRise, double nowMs)
        {
            int before = s_step;
            double heavy = share / MostShare, slow = tookMs / Math.Max(PromptMs, PromptFrames * intervalMs);
            if (_changedAtMs == 0)
                _changedAtMs = nowMs;
            if (nowMs - _changedAtMs < SettleMs && heavy <= Extreme)
                return false;
            _burden = Math.Max(0, _burden + heavy - 1);
            _delay = Math.Max(0, _delay + slow - 1);
            if (_burden > Enough)
            {
                s_step = Math.Min(s_step + (heavy > Extreme ? 3 : heavy > 2 ? 2 : 1), WarpEffort.Steps.Length - 1);
                s_usual = -1;
            }
            else if (_delay > Enough && s_step < WarpEffort.LightestStep)
            {
                s_usual = s_step;
                s_step = WarpEffort.LightestStep;
            }
            else if (share < LittleShare && slow < Prompt && s_step > 0)
            {
                int next = s_usual < 0 ? s_step - 1 : s_usual;
                if (nowMs - _changedAtMs <= (canRise || WarpEffort.Steps[next].SameDetail(Effort) ? _patienceMs : _patienceMs * BusyPatience))
                    return false;
                s_step = next;
                s_usual = -1;
            }
            if (s_step == before)
                return false;
            if (s_step > before && _raised)
                _patienceMs = Math.Min(_patienceMs * 2, MostPatienceMs);
            _raised = s_step < before;
            _changedAtMs = nowMs;
            _burden = _delay = 0;
            return !WarpEffort.Steps[before].SameDetail(Effort);
        }
    }
}
