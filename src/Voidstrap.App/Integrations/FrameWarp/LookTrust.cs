namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class LookTrust
    {
        private const double WindowMs = 20;
        private const double Keep = 0.85;
        private const double SettleMs = 60;
        private const double LeastPush = 6 * LookTracker.Pixel;
        private const double LargestMiss = 0.3;
        private const double Sure = 2;

        private LookAngles _moved;
        private LookAngles _seen;
        private LookAngles _spread;
        private double _passed;
        private LookAngles _pushed;
        private LookAngles _matched;
        private LookAngles _squares;
        private double _windows;
        private LookAngles _wanted;
        private bool _yawJudged;
        private bool _pitchJudged;

        public LookAngles Value { get; private set; }

        public double Least => Math.Min(Value.Yaw, Value.Pitch);

        public LookAngles Miss => new(MissOf(_pushed.Yaw, _matched.Yaw), MissOf(_pushed.Pitch, _matched.Pitch));

        public void Start()
        {
            Begin();
            Value = _wanted;
        }

        public void Begin()
        {
            _wanted = new LookAngles(1, 1);
            _pushed = _matched = _squares = default;
            _windows = 0;
        }

        public void Judge(LookAngles moved, LookAngles seen, LookAngles spread, double passed, bool known)
        {
            _moved += moved;
            _seen += seen;
            _spread += spread;
            _passed += passed;
            if (_passed < WindowMs)
                return;
            var weight = new LookAngles(1 / (1 + _spread.Yaw / LookTracker.PixelSquare), 1 / (1 + _spread.Pitch / LookTracker.PixelSquare));
            _pushed = _pushed * Keep + weight * _moved * _moved;
            _matched = _matched * Keep + weight * _moved * _seen;
            _squares = _squares * Keep + weight * _seen * _seen;
            _windows = _windows * Keep + 1;
            _moved = _seen = _spread = default;
            _passed = 0;
            _wanted = known
                ? new LookAngles(
                    Wanted(_pushed.Yaw, _matched.Yaw, _squares.Yaw, ref _yawJudged, _wanted.Yaw, _wanted.Pitch),
                    Wanted(_pushed.Pitch, _matched.Pitch, _squares.Pitch, ref _pitchJudged, _wanted.Pitch, _wanted.Yaw)
                )
                : default;
        }

        public void Pass(double passed)
        {
            double most = passed / SettleMs;
            LookAngles missing = _wanted - Value;
            Value += new LookAngles(Math.Clamp(missing.Yaw, -most, most), Math.Clamp(missing.Pitch, -most, most));
        }

        private double Wanted(double pushed, double matched, double square, ref bool judged, double current, double other)
        {
            if (pushed < LeastPush * LeastPush)
                return judged ? current : other;
            judged = true;
            double slope = matched / pushed, noise = Math.Max(square - slope * matched, 0) / Math.Max(_windows - 1, 0.5), doubt = Sure * Math.Sqrt(noise / pushed);
            return Worth(slope + doubt);
        }

        private static double Worth(double slope)
        {
            double x = Math.Clamp((slope - 0.35) / 0.35, 0, 1);
            return x * x * (3 - 2 * x);
        }

        private static double MissOf(double pushed, double matched) =>
            pushed < LeastPush * LeastPush ? 0 : Math.Clamp(matched / pushed - 1, -LargestMiss, LargestMiss);
    }
}
