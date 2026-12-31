namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct LensProbe(double Least, double Less, double Same, double More, double Most, double Share)
    {
        private const double Looks = 20;
        private const double LeastDoubt = 0.1;
        private const double MostDoubt = 0.5;

        public bool Sound => Share > 0 && double.IsFinite(Least + Less + Same + More + Most);

        public double Find(out double doubt)
        {
            ReadOnlySpan<double> costs = [Least, Less, Same, More, Most];
            int best = 2;
            for (int i = 0; i < costs.Length; i++)
            {
                if (costs[i] < costs[best])
                    best = i;
            }
            int middle = Math.Clamp(best, 1, 3);
            double before = costs[middle - 1], after = costs[middle + 1], bend = before - 2 * costs[middle] + after, wider = (best - 2) * Share;
            if (best == middle)
                wider += Share * (before - after) / Math.Max(2 * bend, 1e-9);
            doubt = Math.Clamp(Share / Math.Sqrt(Looks * Math.Max(best == middle ? bend : Math.Abs(before - after) / 2, 1e-9)) * Math.Max(1, costs[best]), LeastDoubt, MostDoubt);
            return wider;
        }
    }
}
