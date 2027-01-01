namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class FrameTimeline
    {
        public const int Capacity = 3;
        public const int LongCapacity = 12;

        private const int IntervalSamples = 16;
        private const int DelaySamples = 32;
        private const double LongestGapMs = 250;
        private const double LongestPairMs = 170;
        private const double LongestIntervalMs = 105;
        private const double StartShare = 0.87;
        private const double StopShare = 0.95;
        private const double SteadyRefreshes = 0.03;
        private const double MostEarly = 0.8;
        private const double LongestUnlimitedDelayMs = 40;

        private readonly double[] _frames = new double[LongCapacity];
        private readonly double[] _captures = new double[LongCapacity];
        private readonly double[] _arrivals = new double[LongCapacity];
        private readonly double[] _intervals = new double[IntervalSamples];
        private readonly double[] _delays = new double[DelaySamples];
        private readonly double[] _sorted = new double[DelaySamples];
        private int _intervalCount;
        private int _delayCount;
        private double _plannedMs;
        private double _capturedMs;
        private double _delayMs;
        private double _shownMs;
        private double _refreshTimeMs;
        private double _refreshCount;
        private double _switchSinceMs;
        private double _pausedUntilMs;
        private bool _beyond;
        private bool _rested;
        private double _stepRest;
        private int _kept = Capacity;
        private double _spanMs;

        public int Count { get; private set; }

        public double RefreshMs { get; private set; }

        public double IntervalMs { get; private set; }

        public double SlotMs { get; private set; }

        public bool Generating { get; private set; }

        public bool Unlimited { get; set; }

        public double PictureMs { get; set; }

        public double DelayMs => _delayMs;

        public double ShownMs => _shownMs;

        public double FreshMs { get; private set; }

        public double FromMs => _captures[0];

        public double ToMs => _captures[1];

        public int MostStep => Math.Max(1, (int)(IntervalMs * StartShare / RefreshMs));

        public double NextSlotMs => SlotMs + RefreshMs + Math.Clamp(RefreshMs * 0.22, 0.4, 3);

        public void Reset(double refreshMs)
        {
            RefreshMs = PictureMs = refreshMs;
            _refreshTimeMs = refreshMs * 120;
            _refreshCount = 120;
            _switchSinceMs = 0;
            _kept = Capacity;
            _spanMs = 0;
            SlotMs = 0;
            Generating = false;
            Restart();
        }

        public void DropFrames()
        {
            Count = 0;
            _delayMs = 0;
            _shownMs = 0;
        }

        public void Rest()
        {
            _rested = true;
            _switchSinceMs = 0;
            DropFrames();
        }

        public bool Lengthen(bool on)
        {
            int kept = on ? LongCapacity : Capacity;
            if (kept == _kept)
                return false;
            _kept = kept;
            _spanMs = 0;
            if (!on)
                DropFrames();
            return true;
        }

        public void Resume() => _pausedUntilMs = 0;

        public void Spread(double spanMs) => _spanMs = spanMs;

        public void Pause(double untilMs)
        {
            _pausedUntilMs = untilMs;
            _switchSinceMs = 0;
            Generating = false;
            DropFrames();
        }

        public bool TryBeginSlot(double nowMs)
        {
            double late = nowMs - NextSlotMs;
            if (late < 0)
                return false;
            SlotMs += (Math.Floor(late / RefreshMs) + 1) * RefreshMs;
            return true;
        }

        public void AddFrame(double capturedMs, double nowMs)
        {
            double drift = capturedMs - SlotMs;
            drift -= Math.Round(drift / RefreshMs) * RefreshMs;
            double interval = capturedMs - _capturedMs;
            _capturedMs = capturedMs;
            if (_rested && _intervalCount > 0)
                SlotMs += drift;
            else if (interval > LongestGapMs)
            {
                Restart();
                SlotMs += drift;
            }
            else
            {
                SlotMs += drift * 0.1;
                MeasureRefresh(interval);
                _intervals[_intervalCount++ % IntervalSamples] = interval;
                IntervalMs = AverageInterval();
            }

            _rested = false;
            double time = capturedMs;
            if (Count > 0)
            {
                double previous = _frames[Count - 1];
                double expected = previous + IntervalMs;
                double error = capturedMs - expected;
                if (Math.Abs(error) <= RefreshMs * 1.05)
                    time = expected + error * 0.15;
                time = Math.Max(time, previous + 0.1);
            }
            while (Count >= _kept)
                RemoveOldest();
            _frames[Count] = time;
            _captures[Count] = capturedMs;
            _arrivals[Count++] = nowMs;
        }

        public void RemoveOldest()
        {
            Count--;
            Array.Copy(_frames, 1, _frames, 0, Count);
            Array.Copy(_captures, 1, _captures, 0, Count);
            Array.Copy(_arrivals, 1, _arrivals, 0, Count);
        }

        public bool UpdateMode(double nowMs)
        {
            double share = _intervalCount >= 8 ? Math.Max(RefreshMs, PictureMs) / IntervalMs : double.PositiveInfinity;
            double most = Unlimited ? double.MaxValue : Generating && !_beyond ? StopShare : StartShare;
            bool wanted = share < most && IntervalMs < LongestIntervalMs * (Generating ? 1.2 : 1) && (Generating || nowMs >= _pausedUntilMs);
            if (wanted == Generating)
            {
                _switchSinceMs = 0;
                return false;
            }
            if (_switchSinceMs == 0)
                _switchSinceMs = nowMs;
            if (nowMs - _switchSinceMs < (wanted ? 400 : 1500))
                return false;
            Generating = wanted;
            _beyond = share >= StartShare;
            _switchSinceMs = 0;
            return true;
        }

        public int NextStep(int least) => Math.Min(Math.Max(least, (int)(_stepRest + PictureMs / RefreshMs + 0.01)), MostStep);

        public void Took(int step) => _stepRest = Math.Clamp(_stepRest + PictureMs / RefreshMs - step, 0, 1);

        public bool TryPlan(int step, double leadMs, out double slotMs, out double position)
        {
            bool planned = TryPlan(step, leadMs, out slotMs);
            position = planned ? Position() : 0;
            return planned;
        }

        public double Position()
        {
            double position = Reach(_shownMs), length = _frames[1] - _frames[0], near = Math.Min(0.5, length * 0.04) / length;
            return position < near ? 0 : position > 1 - near ? 1 : position;
        }

        public bool TryPlan(int step, double leadMs, out double slotMs)
        {
            slotMs = 0;
            if (Count < 2)
                return false;
            double newest = _frames[Count - 1];
            double ahead = Math.Max(1, Math.Round((_plannedMs - SlotMs) / RefreshMs) + step);
            double last = Math.Floor((newest + _delayMs - SlotMs) / RefreshMs);
            slotMs = SlotMs + Math.Max(ahead, Math.Min(Math.Ceiling(leadMs / RefreshMs), last)) * RefreshMs;
            double delay = NextDelay(Math.Clamp(slotMs - _plannedMs, 0, 100));
            double target = Math.Max(slotMs - delay, _shownMs);
            if (target > newest + RefreshMs * 0.1)
                return false;
            _plannedMs = slotMs;
            _delayMs = delay;
            target = Math.Min(target, newest);
            FreshMs = _shownMs > 0 ? target - _shownMs : 0;
            _shownMs = target;
            return true;
        }

        public bool Leaves(double timeMs) => Count > 2 && timeMs >= _frames[1];

        public double Reach(double timeMs)
        {
            while (Leaves(timeMs))
                RemoveOldest();
            double start = _frames[0], length = _frames[1] - start, position = Math.Clamp((timeMs - start) / length, 0, 1);
            return length <= LongestPairMs ? position : position < 0.5 ? 0 : 1;
        }

        public double StartPair(double nowMs) => _frames[0] + nowMs - _arrivals[1];

        public void PairReady(double startMs) => _delays[_delayCount++ % DelaySamples] = SlotMs - RefreshMs - startMs;

        private void Restart()
        {
            DropFrames();
            IntervalMs = 0;
            _intervalCount = 0;
            _delayCount = 0;
        }

        private double NextDelay(double elapsed)
        {
            double wanted = MeetRealFrames(WantedDelay());
            return _delayMs == 0 ? wanted : Math.Clamp(wanted, _delayMs - elapsed * 0.02, _delayMs + elapsed * 0.08);
        }

        private double MeetRealFrames(double delay)
        {
            double refreshes = IntervalMs / RefreshMs;
            if (_kept != Capacity || Math.Abs(refreshes - Math.Round(refreshes)) > SteadyRefreshes)
                return delay;
            double early = (SlotMs - delay - _frames[Count - 1]) / RefreshMs;
            early -= Math.Floor(early);
            return delay + (early < MostEarly ? early : early - 1) * RefreshMs;
        }

        private double WantedDelay()
        {
            int count = Math.Min(_delayCount, DelaySamples);
            if (count == 0)
                return IntervalMs;
            Array.Copy(_delays, _sorted, count);
            Array.Sort(_sorted, 0, count);
            double largest = _sorted[count == DelaySamples ? count - 2 : count - 1] + (Unlimited ? Math.Min(RefreshMs * 0.6, 3) : RefreshMs * 0.1);
            double longest = (Math.Max(IntervalMs, _spanMs) + RefreshMs) * 2;
            return Math.Clamp(largest, 0, Unlimited ? Math.Max(longest, LongestUnlimitedDelayMs) : longest);
        }

        private double AverageInterval()
        {
            int count = Math.Min(_intervalCount, IntervalSamples);
            Array.Copy(_intervals, _sorted, count);
            Array.Sort(_sorted, 0, count);
            double middle = _sorted[count / 2], reach = middle * 0.25 + RefreshMs * 1.5;
            double sum = 0;
            int used = 0;
            for (int i = 0; i < count; i++)
            {
                if (Math.Abs(_sorted[i] - middle) > reach)
                    continue;
                sum += _sorted[i];
                used++;
            }
            return sum / used;
        }

        private void MeasureRefresh(double interval)
        {
            double refreshes = Math.Round(interval / RefreshMs);
            if (refreshes < 1 || Math.Abs(interval - refreshes * RefreshMs) > RefreshMs * 0.2)
                return;
            _refreshTimeMs += interval;
            _refreshCount += refreshes;
            if (_refreshCount > 2000)
            {
                _refreshTimeMs *= 0.5;
                _refreshCount *= 0.5;
            }
            RefreshMs = _refreshTimeMs / _refreshCount;
        }
    }
}
