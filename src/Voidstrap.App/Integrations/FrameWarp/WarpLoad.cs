namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpLoad
    {
        private const double MostShare = 0.15;
        private const double LittleShare = 0.05;
        private const double PatienceMs = 20000;
        private const double BusyPatience = 3;
        private const double PromptMs = 40;
        private const double PromptFrames = 3;
        private const double Prompt = 0.7;

        private static int s_step = -1;

        private double _changedAtMs;
        private double _patienceMs = PatienceMs;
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
            if (heavy > 1)
                s_step = Math.Min(s_step + (heavy > 4 ? 3 : heavy > 2 ? 2 : 1), WarpEffort.Steps.Length - 1);
            else if (slow > 1)
                s_step = Math.Max(s_step, WarpEffort.LightestStep);
            else if (share < LittleShare && slow < Prompt && s_step > 0 && nowMs - _changedAtMs > (canRise || WarpEffort.Steps[s_step - 1].SameDetail(Effort) ? _patienceMs : _patienceMs * BusyPatience))
                s_step--;
            if (s_step == before)
                return false;
            if (s_step > before && _raised)
                _patienceMs *= 2;
            _raised = s_step < before;
            _changedAtMs = nowMs;
            return !WarpEffort.Steps[before].SameDetail(Effort);
        }
    }
}
