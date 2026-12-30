namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class CameraSway
    {
        private const double RestingPace = 0.1 * LookTracker.Pixel;
        private const double RiseMs = 50;
        private const double FallMs = 400;
        private const double BurstMs = 5000;
        private const double Shared = 0.25;

        private LookAngles _usual;
        private LookAngles _burst;

        public void Expect(LookAngles pace) => _usual = new LookAngles(Math.Max(_usual.Yaw, pace.Yaw), Math.Max(_usual.Pitch, pace.Pitch));

        public LookAngles Usual(double passed) => Over(_usual, passed);

        public LookAngles Burst(double passed) => Over(_burst, passed);

        public void Add(LookAngles miss, LookAngles speed, double mousePace, double noise, double passed)
        {
            double pace = speed.Length, rest = 1 / (1 + Square(mousePace / RestingPace)), x = pace > 0 ? speed.Yaw / pace : 0, y = pace > 0 ? speed.Pitch / pace : 0;
            double aside = Square(miss.Pitch * x - miss.Yaw * y);
            double usual = Learn(_usual.Yaw, miss.Yaw, aside, rest, (1 - rest) * y * y, noise, passed, _burst.Yaw, out double burst);
            double usualPitch = Learn(_usual.Pitch, miss.Pitch, aside, rest, (1 - rest) * x * x, noise, passed, _burst.Pitch, out double burstPitch);
            _usual = new LookAngles(usual, usualPitch);
            _burst = new LookAngles(burst, burstPitch);
        }

        private static double Learn(double usual, double miss, double aside, double rest, double side, double noise, double passed, double before, out double burst)
        {
            double weight = rest + side, value = weight > 0 ? Math.Max(0, (rest * miss * miss + side * aside) / weight - noise) / (passed * passed) : 0;
            burst = Math.Max(before * Math.Exp(-passed / BurstMs), weight > 0.5 ? value : 0);
            return usual + weight * (1 - Math.Exp(-passed / (value > usual ? RiseMs : FallMs))) * (value - usual);
        }

        private static LookAngles Over(LookAngles pace, double passed) =>
            new LookAngles(Math.Max(pace.Yaw, Shared * pace.Pitch), Math.Max(pace.Pitch, Shared * pace.Yaw)) * (passed * passed);

        private static double Square(double value) => value * value;
    }
}
