namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class ZoomWatch
    {
        public const int Levels = 3;
        private const int Steps = 10;
        private const double Step = 1.15;
        private const double LeastChange = 0.12;
        private const double SampleMs = 12;
        private const double MostPerSample = 4;
        private const double Clearly = 10;
        private const double Familiar = 3;
        private const double MostEvidence = 20;
        private const double CalmPace = 0.002;
        private const double FadePace = 0.003;
        private const double Tail = 3;

        private readonly Run[] _runs = new Run[Steps * 2 + Levels];
        private double _calmMs = double.MaxValue;
        private double _still;
        private LookAngles _push;
        private LookAngles _turn;
        private LookAngles _doubt;
        private double _passed;
        private double _lived;
        private long _count;
        private long _from;

        public ZoomWatch()
        {
            for (int i = 0; i < Steps; i++)
            {
                _runs[i].Ratio = Math.Pow(Step, i + 1);
                _runs[i + Steps].Ratio = Math.Pow(Step, -i - 1);
            }
        }

        public int Level { get; private set; }

        public double Ratio { get; private set; }

        public double Doubt { get; private set; }

        public double LagMs { get; private set; }

        public long Since { get; private set; }

        public void Know(int level, double ratio) => _runs[Steps * 2 + level].Ratio = ratio;

        public void Clear()
        {
            for (int i = 0; i < _runs.Length; i++)
                _runs[i] = new Run { Ratio = _runs[i].Ratio };
            _still = 0;
            Next();
        }

        public bool Add(LookAngles push, LookAngles turn, LookAngles doubt, LookAngles sway, double passed, double activity, double jitterMs, double slipMs, double lagMs)
        {
            _count++;
            _calmMs = Math.Min(jitterMs, _calmMs + passed * CalmPace);
            _push += push;
            _turn += turn;
            _doubt += doubt;
            _passed += passed;
            _lived += passed * activity;
            if (_passed < SampleMs)
                return false;
            bool found = Judge(_doubt + sway * (_passed * _passed), slipMs, lagMs);
            Next();
            return found;
        }

        private void Next()
        {
            _push = _turn = _doubt = default;
            _passed = _lived = 0;
            _from = _count + 1;
        }

        private bool Judge(LookAngles doubt, double slipMs, double lagMs)
        {
            LookAngles push = _push, turn = _turn, slip = push * (_calmMs / _passed), shake = slip * slip * 2;
            double pace = push.Length / _passed, same = Likely(turn - push, doubt + shake), fade = _lived * FadePace;
            _still = Grown(_still, Likely(turn, doubt), same, fade);
            double most = Math.Max(Clearly, _still);
            for (int i = 0; i < _runs.Length; i++)
            {
                ref Run run = ref _runs[i];
                double change = Math.Abs(run.Ratio - 1);
                if (run.Ratio <= 0 || change < LeastChange)
                    continue;
                LookAngles missed = turn - push * run.Ratio, spread = doubt + shake * (run.Ratio * run.Ratio);
                run.Evidence = Grown(run.Evidence, Likely(missed, spread), same, fade);
                if (run.Evidence == 0)
                {
                    run = new Run { Ratio = run.Ratio };
                    continue;
                }
                if (run.Since == 0)
                    (run.Since, run.Pace, run.LagMs) = (_from, pace, lagMs);
                run.Moved += push;
                run.Clear |= change * run.Moved.Length > slipMs * Math.Max(run.Pace, pace);
                LookAngles weight = Weight(missed, spread) * push;
                run.Pushed += Sum(weight * push);
                run.Matched += Sum(weight * turn);
                double sure = i < Steps * 2 ? run.Evidence : run.Evidence + Familiar;
                if (!run.Clear || sure <= most)
                    continue;
                most = sure;
                Level = i - Steps * 2;
                Ratio = Level >= 0 ? run.Ratio : Math.Clamp(run.Matched / run.Pushed, run.Ratio / Step, run.Ratio * Step);
                Doubt = 1 / Math.Sqrt(run.Pushed) / Ratio;
                LagMs = run.LagMs;
                Since = _count - run.Since;
            }
            return most > Math.Max(Clearly, _still);
        }

        private static double Grown(double evidence, double likely, double same, double fade) =>
            Math.Clamp(evidence + Math.Clamp(likely - same, -MostPerSample, MostPerSample) - fade, 0, MostEvidence);

        private static double Likely(LookAngles missed, LookAngles spread) => Likely(missed.Yaw, spread.Yaw) + Likely(missed.Pitch, spread.Pitch);

        private static double Likely(double missed, double spread) => -0.5 * Math.Log(spread) - (Tail + 1) / 2 * Math.Log(1 + missed * missed / (Tail * spread));

        private static LookAngles Weight(LookAngles missed, LookAngles spread) => new(Weight(missed.Yaw, spread.Yaw), Weight(missed.Pitch, spread.Pitch));

        private static double Weight(double missed, double spread) => (Tail + 1) / (Tail * spread + missed * missed);

        private static double Sum(LookAngles both) => both.Yaw + both.Pitch;

        private struct Run
        {
            public double Ratio;
            public double Evidence;
            public double Pushed;
            public double Matched;
            public double Pace;
            public double LagMs;
            public LookAngles Moved;
            public long Since;
            public bool Clear;
        }
    }
}
