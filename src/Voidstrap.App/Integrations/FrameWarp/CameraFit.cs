using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct CameraFit(
        Vector3 Turn,
        float Zoom,
        Vector3 Step,
        bool Fresh,
        float Cost,
        double SpreadX,
        double SpreadBoth,
        double SpreadY,
        double Lift,
        bool Searched
    )
    {
        public const int Values = 20;
        public const double Crowd = 300;
        private const double LeastPart = 0.1;
        private const double Hidden = 25;

        public static CameraFit Read(ReadOnlySpan<float> v) =>
            new(
                new Vector3(v[0], v[1], v[2]),
                v[3],
                new Vector3(v[4], v[5], v[6]),
                v[7] > 0,
                v[8],
                Crowd * v[12],
                Crowd * v[13],
                Crowd * v[14],
                v[16] + v[17],
                v[19] > 1.5f
            );

        public bool Sound => double.IsFinite(Turn.LengthSquared() + Step.LengthSquared() + Zoom + Cost + SpreadX + SpreadBoth + SpreadY) && Turn.LengthSquared() < 1 && SpreadX is > 0 and < 1 && SpreadY is > 0 and < 1;

        public Vector3 Alone(in CameraHint hint, out double spreadX, out double spreadY)
        {
            double inverse = 1 / Math.Max(SpreadX * SpreadY - SpreadBoth * SpreadBoth, 1e-30);
            double x = SpreadY * inverse, both = -SpreadBoth * inverse, y = SpreadX * inverse;
            double along = Weight(hint.Along), across = Weight(hint.Across);
            Vector3 course = hint.Turn.LengthSquared() > 1e-10f ? Vector3.Normalize(hint.Turn) : Vector3.Zero;
            double hintX = across + (along - across) * course.X * course.X;
            double hintBoth = (along - across) * course.X * course.Y;
            double hintY = across + (along - across) * course.Y * course.Y;
            double ownX = Math.Max(x - hintX, x * LeastPart), ownY = Math.Max(y - hintY, y * LeastPart);
            double limit = 0.95 * Math.Sqrt(ownX * ownY), ownBoth = Math.Clamp(both - hintBoth, -limit, limit);
            inverse = 1 / (ownX * ownY - ownBoth * ownBoth);
            spreadX = ownY * inverse;
            spreadY = ownX * inverse;
            double offX = Turn.X - hint.Turn.X, offY = Turn.Y - hint.Turn.Y;
            double pullX = hintX * offX + hintBoth * offY, pullY = hintBoth * offX + hintY * offY;
            var own = Turn + new Vector3((float)(spreadX * pullX - ownBoth * inverse * pullY), (float)(spreadY * pullY - ownBoth * inverse * pullX), 0);
            if (x - hintX < x * LeastPart)
                spreadX *= Hidden;
            if (y - hintY < y * LeastPart)
                spreadY *= Hidden;
            return own;
        }

        private static double Weight(double spread) => spread > 0 ? 1 / (spread * spread) : 0;
    }
}
