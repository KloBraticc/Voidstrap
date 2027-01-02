namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GenerationDetail
    {
        private const double MostShare = 0.04;
        private const double LittleShare = 0.015;
        private const double MostBurden = 1;
        private const double PatienceMs = 20000;
        private const double MostPatienceMs = 300000;

        private static readonly int[] WorkSizes = [57600, 32400, 14400];
        private static int s_step = -1;

        private double _burden;
        private double _calmMs;
        private double _patienceMs = PatienceMs;
        private bool _raised;

        public GenerationDetail(bool sharesMemory)
        {
            if (s_step < 0)
                s_step = sharesMemory ? 1 : 0;
        }

        public int WorkPixels => WorkSizes[s_step];

        public bool Exhausted { get; private set; }

        public bool Adapt(double share, double windowMs)
        {
            _burden = Math.Max(0, _burden + share / MostShare - 1);
            _calmMs = share < LittleShare ? _calmMs + windowMs : 0;
            bool heavy = _burden > MostBurden;
            Exhausted = heavy && s_step == WorkSizes.Length - 1;
            if (heavy)
                _burden = 0;
            if (heavy && !Exhausted)
            {
                if (_raised)
                    _patienceMs = Math.Min(_patienceMs * 2, MostPatienceMs);
                return Change(1);
            }
            return _calmMs > _patienceMs && s_step > 0 && Change(-1);
        }

        private bool Change(int by)
        {
            s_step += by;
            _raised = by < 0;
            _calmMs = 0;
            return true;
        }
    }
}
