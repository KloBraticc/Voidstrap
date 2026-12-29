using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensTracker
    {
        private const double Usual = 0.714;
        private const double Shortest = 0.35;
        private const double Longest = 3;
        private const double LeastZoom = 0.0015;
        private const double Unzoomable = 0.05;
        private const double Return = 0.1;
        private const double Share = 0.18;
        private const double LeastTurn = 0.0078;
        private const double LeastRise = 0.01;
        private const double Pace = 0.6;
        private const double Kept = 3;
        private const double Moved = 0.2;
        private const int FewProbes = 4;

        private double _usual;
        private double _shorter;
        private double _longer;
        private double _probes;
        private double _zoom;

        public double Focal { get; private set; }

        public double Scale => Focal / _usual;

        public void Resize(int height)
        {
            _usual = Usual * height;
            Focal = _usual;
            _zoom = _shorter = _longer = _probes = 0;
        }

        public float Probe(in CameraHint hint) => hint.Along > 0 && !Turned(hint.Turn) ? 0 : (float)Math.Exp(Share);

        public void Add(in CameraFit fit)
        {
            double change = Math.Abs(fit.Zoom) > LeastZoom ? -Math.Log(1 + Math.Clamp(fit.Zoom, -0.5, 0.5)) : 0;
            if (Math.Abs(_zoom + change) < Unzoomable)
                change -= (_zoom + change) * Return;
            _zoom += change;
            if (fit.Shorter != 0 && Turned(fit.Turn))
            {
                Keep(Math.Exp(-Math.Abs(fit.Turn.Y) / Kept));
                _shorter += fit.Shorter;
                _longer += fit.Longer;
                _probes++;
                if (_probes >= FewProbes)
                {
                    double rise = Math.Max(_shorter + _longer, LeastRise * _probes), step = Pace * Math.Clamp(0.5 * Share * (_shorter - _longer) / rise, -Share, Share);
                    _shorter -= rise * step / Share;
                    _longer += rise * step / Share;
                    Keep(Math.Exp(-Math.Abs(step) / Moved));
                    change += step;
                }
            }
            Focal = Math.Clamp(Focal * Math.Exp(change), Shortest * _usual / Usual, Longest * _usual / Usual);
        }

        private void Keep(double share)
        {
            _shorter *= share;
            _longer *= share;
            _probes *= share;
        }

        private bool Turned(Vector3 turn) => Math.Abs(turn.Y) * Scale > LeastTurn;
    }
}
