namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LensMemory
    {
        private const int Bins = 16;
        private const double BinWidth = 0.16;
        private const double SureMs = 100;
        private const double MostGap = 1;
        private const double Halfway = 0.5;

        private readonly double[] _scales = new double[Bins];
        private readonly double[] _sure = new double[Bins];
        private double _least;
        private double _seenFocal;

        public double Caution { get; private set; } = 1;

        public void Begin(double least, double focal)
        {
            Array.Clear(_scales);
            Array.Clear(_sure);
            (_least, _seenFocal, Caution) = (least, focal, 1);
        }

        public double Scale(double focal, double scale) => Knows(focal) ? _scales[Bin(focal)] : scale - (focal - _seenFocal);

        public void Learn(double focal, double scale, double passedMs)
        {
            int bin = Bin(focal);
            double part = Math.Min(1, passedMs / SureMs);
            _sure[bin] = Math.Min(1, _sure[bin] + part);
            _scales[bin] += (scale - _scales[bin]) * _sure[bin] * part;
            if (_sure[bin] >= 1)
                _seenFocal = focal;
        }

        public void Judge(double focal, double scale)
        {
            int bin = Bin(focal);
            double missing = _sure[bin] >= 1 ? _scales[bin] - scale : (_seenFocal - focal) * (1 - _sure[bin]);
            Caution = Math.Exp(Math.Clamp(missing, -MostGap, 0) * Halfway);
        }

        private bool Knows(double focal) => _sure[Bin(focal)] >= 1;

        private int Bin(double focal) => (int)Math.Clamp((focal - _least) / BinWidth, 0, Bins - 1);
    }
}
