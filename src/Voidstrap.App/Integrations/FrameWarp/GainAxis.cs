namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class GainAxis
    {
        public const double SpanMs = 80;
        private const double LongMs = 6000;
        private const double RecentMs = 400;
        private const double NoiseMs = 1500;
        private const double Exactness = 0.05;
        private const double Wander = 0.03;
        private const double Certain = 6;
        private const double Outlier = 4;
        private const double LeastZoomDoubt = 0.05;
        private const double Slower = 0.4;
        private const double Faster = 0.1;
        private const double Bias = 0.08;
        private const double Steady = 0.005;
        private const double RenewMs = 250;
        private const double Sure = 1;
        private const double Custom = 0.2;

        private Sums _long;
        private Sums _recent;
        private double _noise;

        public double Value => _long.Push > 0 ? _long.Match / _long.Push : 0;

        public double Info => _long.Push;

        private double Lately => _recent.Push > 0 ? _recent.Match / _recent.Push : Value;

        public void Begin(double value, double info, double noise)
        {
            _long = new Sums { Push = info, Match = info * value };
            _recent = default;
            _noise = noise;
        }

        public void Begin(GainAxis before, double value) => Begin(value, 1 / Square(Bias * value), before._noise);

        public void Begin(GainAxis before, double ratio, double doubt)
        {
            double value = before.Value * ratio;
            Begin(value, 1 / Square(Math.Max(doubt, LeastZoomDoubt) * Math.Max(Math.Abs(value), 1e-9)), before._noise);
        }

        public void Add(double push, double turn, double doubt, double slide, double passed, double activity)
        {
            double value = Value, missed = turn - value * push, usual = Math.Max(doubt + _noise, 1e-12), odd = value != 0 ? missed * missed / usual : 0;
            double lived = passed * activity, weight = passed / SpanMs / usual, most = Square(push / Math.Max(slide, 1e-9));
            if (value != 0)
                _noise += (1 - Math.Exp(-lived / NoiseMs)) * (Math.Clamp(Square(turn - Lately * push) - doubt, 0, Outlier * Outlier * usual) - _noise);
            weight /= 1 + odd / Outlier;
            double renewed = 1 - Math.Exp(-lived / RenewMs);
            _long.Add(push, turn, weight, lived / LongMs, most, renewed);
            _recent.Add(push, turn, weight, lived / RecentMs, most, renewed);
        }

        public double Settled(double expected, GainAxis other, double share)
        {
            double value = Value, info = Info, sign = value * Math.Sqrt(info) < -Certain ? -1 : 1;
            if (other.Info > 0)
            {
                double size = Math.Abs(other.Value) * share, pull = 1 / (Square(share) / other.Info + Square(Exactness * size));
                value = (value * info + sign * size * pull) / (info + pull);
                info += pull;
            }
            if (expected > 0)
            {
                double pull = 1 / Square(Custom * expected);
                value = (value * info + sign * expected * pull) / (info + pull);
                info += pull;
            }
            double off = value * sign - expected;
            bool usual = expected > 0 && Math.Abs(off) < Math.Clamp(Sure / Math.Sqrt(Math.Max(info, 1e-12)), Bias * expected, (off < 0 ? Slower : Faster) * expected);
            if (usual)
                value = sign * expected;
            double hold = 1 / Square(Math.Max((usual ? Steady : Wander) * Math.Abs(value), 1e-9));
            return (_recent.Match + value * hold) / (_recent.Push + hold);
        }

        private static double Square(double value) => value * value;

        private struct Sums
        {
            public double Push;
            public double Match;

            public void Add(double push, double turn, double weight, double age, double most, double renewed)
            {
                double keep = Math.Exp(-age), evidence = weight * push * push;
                Push *= keep;
                Match *= keep;
                if (evidence <= 0 || Push >= most)
                    return;
                double fresh = Math.Min(evidence, Math.Max(most - Push, most * renewed)), kept = Math.Min(1, (most - fresh) / Math.Max(Push, 1e-12));
                Push = Push * kept + fresh;
                Match = Match * kept + fresh * turn / push;
            }
        }
    }
}
