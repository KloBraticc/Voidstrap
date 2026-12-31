namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpAccuracy
    {
        private const int Aims = 256;
        private const int LeastResults = 20;
        private const double Noticed = 2 * LookTracker.Pixel;

        private readonly record struct Aim(double TimeMs, LookAngles Place, double Behind);

        private readonly Aim[] _aims = new Aim[Aims];
        private readonly List<double> _behind = [];
        private readonly List<double> _missed = [];
        private long _count;

        public void Restart() => _count = 0;

        public void Aimed(double nowMs, LookAngles place, double behind) => _aims[_count++ % Aims] = new Aim(nowMs, place, behind);

        public void Seen(double readMs, LookAngles place)
        {
            long at = _count - 1, oldest = Math.Max(0, _count - Aims);
            while (at >= oldest && _aims[at % Aims].TimeMs > readMs)
                at--;
            if (at < oldest || at == _count - 1)
                return;
            Aim before = _aims[at % Aims], after = _aims[(at + 1) % Aims];
            double part = (readMs - before.TimeMs) / (after.TimeMs - before.TimeMs);
            if (before.Behind < Noticed)
                return;
            _behind.Add(before.Behind);
            _missed.Add((before.Place + (after.Place - before.Place) * part - place).Length);
        }

        public bool TryTake(out double behind, out double missed, out double worst)
        {
            behind = missed = worst = 0;
            if (_missed.Count < LeastResults)
                return false;
            _behind.Sort();
            _missed.Sort();
            behind = _behind[_behind.Count / 2];
            missed = _missed[_missed.Count / 2];
            worst = _missed[_missed.Count * 95 / 100];
            _behind.Clear();
            _missed.Clear();
            return true;
        }
    }
}
