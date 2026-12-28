using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensTracker
    {
        private const double Usual = 0.714;
        private const double Shortest = 0.35;
        private const double Longest = 3;
        private const double LeastZoom = 0.0015;
        private const double Share = 0.18;
        private const double LeastTurn = 0.0078;
        private const double LeastRise = 0.01;
        private const double Memory = 0.9;
        private const double Pace = 0.3;
        private const double Settled = 0.03;
        private const int FewProbes = 4;
        private const int UnsettledWait = 2;
        private const int SettledWait = 11;

        private double _usual;
        private double _shorter;
        private double _longer;
        private double _probes;
        private double _off;
        private int _wait;

        public double Focal { get; private set; }

        public double Scale => Focal / _usual;

        public void Resize(int height)
        {
            _usual = Usual * height;
            Focal = _usual;
            _shorter = _longer = _probes = _off = 0;
            _wait = 0;
        }

        public float Probe(in CameraHint hint)
        {
            if (hint.Along > 0 && !Turned(hint.Turn) || _wait-- > 0)
                return 0;
            _wait = _probes < FewProbes || Math.Abs(_off) > Settled ? UnsettledWait : SettledWait;
            return (float)Math.Exp(Share);
        }

        public void Add(in CameraFit fit, double implied)
        {
            double change = Math.Abs(fit.Zoom) > LeastZoom ? -Math.Log(1 + Math.Clamp(fit.Zoom, -0.5, 0.5)) : 0;
            if (fit.Shorter != 0 && Turned(fit.Turn))
            {
                _shorter = _shorter * Memory + fit.Shorter;
                _longer = _longer * Memory + fit.Longer;
                _probes = _probes * Memory + 1;
                double rise = Math.Max(_shorter + _longer, LeastRise * _probes);
                _off = Math.Clamp(0.5 * Share * (_shorter - _longer) / rise, -Share, Share);
                if (_probes > FewProbes - 1)
                {
                    double step = Pace * _off, hinted = implied > 0 ? Math.Log(implied / Scale) : 0;
                    if (_off * hinted > 0 && Math.Abs(_off) > Settled / 2 && Math.Abs(hinted) > Settled)
                        step = Math.Clamp(hinted / 2, -Share, Share);
                    _shorter -= rise * step / Share;
                    _longer += rise * step / Share;
                    change += step;
                }
            }
            Focal = Math.Clamp(Focal * Math.Exp(change), Shortest * _usual / Usual, Longest * _usual / Usual);
        }

        private bool Turned(Vector3 turn) => turn.Length() * Scale > LeastTurn;
    }
}
