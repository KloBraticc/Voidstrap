using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct CameraGauge(Vector4 Mean, Vector4 SpreadX, Vector4 SpreadY, Vector4 Rest)
    {
        public const int Values = 16;
        private const double MostSpread = 1;

        public static CameraGauge Read(ReadOnlySpan<float> v) => new(new Vector4(v), new Vector4(v[4..]), new Vector4(v[8..]), new Vector4(v[12..]));

        public double Cost => Rest.Z;

        public CameraGauge Probed(double wider, double doubt)
        {
            double vague = Square(Math.Abs(wider) + doubt);
            return new CameraGauge(
                Mean with { W = (float)wider },
                new Vector4(SpreadX.X + (float)(vague * Square(Mean.X)), 0, 0, 0),
                new Vector4(SpreadY.X + (float)(vague * Square(Mean.Y)), 0, 0, SpreadY.W),
                new Vector4(0, (float)(doubt * doubt), Rest.Z, Rest.W)
            );
        }

        public bool Fresh => Rest.W > 0;

        public double Strain => Math.Max(1, Cost * Cost);

        public bool Sound =>
            float.IsFinite(Mean.LengthSquared() + SpreadX.LengthSquared() + SpreadY.LengthSquared() + Rest.LengthSquared())
            && Math.Abs(Mean.X) + Math.Abs(Mean.Y) + Math.Abs(Mean.Z) < 2
            && SpreadX.X > 0 && SpreadY.X > 0 && SpreadY.W > 0 && Rest.Y > 0;

        public CameraFit Settled(in CameraFit fit, double wider, double doubt)
        {
            double size = Square(fit.Turn.X) + Square(fit.Turn.Y), lean = size > 0 ? Math.Clamp((SpreadX.W * fit.Turn.X + SpreadY.Z * fit.Turn.Y) / (Rest.Y * size), -1, 1) : 0;
            float grown = (float)(1 + lean * wider);
            double vague = lean * lean * doubt;
            return fit with
            {
                Turn = new Vector3(fit.Turn.X * grown, fit.Turn.Y * grown, fit.Turn.Z),
                SpreadX = Math.Min(fit.SpreadX + vague * Square(fit.Turn.X), MostSpread),
                SpreadY = Math.Min(fit.SpreadY + vague * Square(fit.Turn.Y), MostSpread),
            };
        }

        private static double Square(double value) => value * value;
    }
}
