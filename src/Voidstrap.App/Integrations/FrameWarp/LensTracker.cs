using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensTracker
    {
        private const double Usual = 0.714;
        private const double Shortest = 0.35;
        private const double Longest = 3;
        private const double Unzoomable = 0.05;
        private const double Return = 0.1;
        private const double ZoomDoubt = 0.2;
        private const double Share = 0.18;
        private const double LeastTurn = 0.0078;
        private const double FirstDoubt = 0.35;
        private const double UsualDoubt = 0.25;
        private const double Wander = 0.025;
        private const double SteadyMs = 250;
        private const double HalfTurn = 0.035;
        private const double UsualBend = 3;
        private const double BendWeight = 8;
        private const double LeastBend = 1.5;
        private const double SharpestBend = 20;
        private const double UsualNoise = 0.33;
        private const double NoiseWeight = 15;
        private const double Memory = 0.9967;
        private const double Strange = 3;
        private const double UsualPull = 0.8;
        private const double PullDoubt = 0.00024;

        private double _usual;
        private double _doubt;
        private double _bends;
        private double _bendWeight;
        private double _noises;
        private double _looks;
        private double _pull;
        private double _zoom;

        public double Focal { get; private set; }

        public double Scale => Focal / _usual;

        public void Resize(int height)
        {
            if (_usual == Usual * height)
                return;
            _usual = Usual * height;
            Focal = _usual;
            _doubt = FirstDoubt * FirstDoubt;
            _zoom = _pull = _bends = _bendWeight = _noises = _looks = 0;
        }

        public float Probe(in CameraHint hint) => hint.Along > 0 && !Turned(hint.Turn) ? 0 : (float)Math.Exp(Share);

        public void Add(in CameraFit fit, double passedMs)
        {
            double change = fit.Zoomed ? -Math.Log(1 + Math.Clamp(fit.Zoom, -0.5, 0.5)) : 0;
            if (Math.Abs(_zoom + change) < Unzoomable)
                change -= (_zoom + change) * Return;
            _zoom += change;
            Loosen(Square(Wander) * passedMs / 1000 + Square(ZoomDoubt * change));
            if (fit.Shorter != 0 && Turned(fit.Turn))
                change += Learn(Math.Abs(fit.Turn.Y) * Scale, fit.Shorter, fit.Longer, passedMs);
            Focal = Math.Clamp(Focal * Math.Exp(change), Shortest * _usual / Usual, Longest * _usual / Usual);
        }

        private double Learn(double turn, double shorter, double longer, double passedMs)
        {
            double slope = (longer - shorter) / (2 * Share), sharpness = Math.Clamp((longer + shorter) / (Share * Share), -SharpestBend / 2, SharpestBend), part = turn / (turn + HalfTurn);
            double bend = Math.Max((UsualBend * BendWeight + _bends) / (BendWeight + _bendWeight), LeastBend) * part;
            double noise = (UsualNoise * UsualNoise * NoiseWeight + _noises) / (NoiseWeight + _looks), most = Strange * Math.Sqrt(bend * bend * _doubt + noise);
            slope = Math.Clamp(slope, -most, most);
            _pull += (slope - _pull) * (1 - Math.Exp(-passedMs / SteadyMs));
            Loosen(PullDoubt * Square(Math.Max(0, Math.Abs(_pull) / Math.Sqrt(noise) - UsualPull)) * passedMs);
            double gain = _doubt * bend / (bend * bend * _doubt + noise * (1 + SteadyMs / passedMs));
            _bends = _bends * Memory + sharpness;
            _bendWeight = _bendWeight * Memory + part;
            _noises = _noises * Memory + Math.Min(Square(slope - _pull), Strange * Strange * noise);
            _looks = _looks * Memory + 1;
            _doubt *= 1 - gain * bend;
            return -gain * slope;
        }

        private void Loosen(double doubt) => _doubt = Math.Max(_doubt, Math.Min(_doubt + doubt, Square(UsualDoubt)));

        private bool Turned(Vector3 turn) => Math.Abs(turn.Y) * Scale > LeastTurn;

        private static double Square(double value) => value * value;
    }
}
