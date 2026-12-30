using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class DepthLift
    {
        private const double MemoryMs = 300;
        private const double Hold = 1e-5;
        private const double Most = 0.5;

        private double _steps;
        private double _match;

        public double Wanted => Math.Clamp(_match / (_steps + Hold), -Most, Most);

        public void Reset() => _steps = _match = 0;

        public void Add(in CameraFit fit, Vector3 due, double passed)
        {
            if (fit.Fresh)
                Reset();
            _match -= fit.Lift * _steps;
            Vector3 off = fit.Turn - due, step = fit.Step;
            double keep = Math.Exp(-passed / MemoryMs);
            _steps = _steps * keep + step.X * step.X + step.Y * step.Y;
            _match = _match * keep + off.Y * step.X - off.X * step.Y;
        }
    }
}
