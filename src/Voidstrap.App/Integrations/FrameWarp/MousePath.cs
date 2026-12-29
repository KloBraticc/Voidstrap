namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class MousePath
    {
        private const int Capacity = 8192;
        private const double LongestStepMs = 10;

        private readonly Lock _gate = new();
        private readonly double[] _times = new double[Capacity];
        private readonly LookAngles[] _counts = new LookAngles[Capacity];
        private readonly LookAngles[] _pointer = new LookAngles[Capacity];
        private long _added;

        public double LastMs
        {
            get
            {
                lock (_gate)
                    return _added == 0 ? double.NegativeInfinity : _times[(_added - 1) % Capacity];
            }
        }

        public double LateMs { get; set; }

        public void Add(double timeMs, LookAngles counts, LookAngles pointer)
        {
            lock (_gate)
            {
                long at = _added % Capacity, before = (_added + Capacity - 1) % Capacity;
                _times[at] = timeMs;
                _counts[at] = _counts[before] + counts;
                _pointer[at] = _pointer[before] + pointer;
                _added++;
            }
        }

        public void Settle(double sinceMs, LookAngles missing)
        {
            lock (_gate)
            {
                long first = _added;
                while (first > Math.Max(1, _added - Capacity + 1) && _times[(first - 1) % Capacity] > sinceMs)
                    first--;
                LookAngles before = _counts[(first - 1 + Capacity) % Capacity];
                double whole = 0;
                for (long i = first; i < _added; i++)
                    whole += (_counts[i % Capacity] - _counts[(i - 1) % Capacity]).Length;
                if (whole == 0)
                    return;
                double part = 0;
                for (long i = first; i < _added; i++)
                {
                    LookAngles counts = _counts[i % Capacity];
                    part += (counts - before).Length;
                    before = counts;
                    _counts[i % Capacity] = counts + missing * (part / whole);
                }
            }
        }

        public LookAngles At(double timeMs, bool pointer)
        {
            LookAngles[] values = pointer ? _pointer : _counts;
            lock (_gate)
            {
                if (_added == 0)
                    return default;
                long low = Math.Max(0, _added - Capacity), high = _added - 1;
                if (timeMs >= _times[high % Capacity])
                    return values[high % Capacity];
                if (timeMs <= _times[low % Capacity])
                    return values[low % Capacity];
                while (high - low > 1)
                {
                    long middle = (low + high) / 2;
                    if (_times[middle % Capacity] <= timeMs)
                        low = middle;
                    else
                        high = middle;
                }
                double end = _times[high % Capacity], start = Math.Max(_times[low % Capacity], end - LongestStepMs - LateMs);
                double share = end > start ? Math.Clamp((timeMs - start) / (end - start), 0, 1) : 1;
                LookAngles first = values[low % Capacity];
                return first + (values[high % Capacity] - first) * share;
            }
        }
    }
}
