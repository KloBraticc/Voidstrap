using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed partial class PointerCurve
    {
        private const uint ReadAcceleration = 0x03;
        private const uint ReadSpeed = 0x70;
        private const int UsualSpeed = 10;
        private static readonly (double Counts, double Pointer)[] Curve = [(0, 0), (1.505, 0.685), (4.375, 2.65), (13.5, 12.15), (140, 284)];

        private readonly double _speed;
        private readonly bool _accelerated;

        public PointerCurve()
        {
            Span<int> acceleration = [0, 0, 0];
            Span<int> speed = [UsualSpeed];
            SystemParametersInfo(ReadAcceleration, 0, acceleration, 0);
            SystemParametersInfo(ReadSpeed, 0, speed, 0);
            _accelerated = acceleration[2] != 0;
            _speed =
                _accelerated ? speed[0] / 10.0
                : speed[0] <= 2 ? speed[0] / 32.0
                : speed[0] <= UsualSpeed ? (speed[0] - 2) / 8.0
                : 1 + (speed[0] - UsualSpeed) / 4.0;
        }

        public string Description => $"pointer speed {_speed:0.##}{(_accelerated ? " with acceleration" : "")}";

        public LookAngles Move(int x, int y)
        {
            double size = Size(x, y);
            return size > 0 ? new LookAngles(x, y) * (_speed * (_accelerated ? Along(size, false) / size : 1)) : default;
        }

        public LookAngles Counts(int x, int y)
        {
            double size = Size(x, y) / _speed;
            return size > 0 ? new LookAngles(x, y) * ((_accelerated ? Along(size, true) / size : 1) / _speed) : default;
        }

        private static double Size(int x, int y) => Math.Max(Math.Abs(x), Math.Abs(y)) + Math.Min(Math.Abs(x), Math.Abs(y)) / 2.0;

        private static double Along(double value, bool back)
        {
            int part = 1;
            while (part < Curve.Length - 1 && (back ? Curve[part].Pointer : Curve[part].Counts) < value)
                part++;
            ((double fromCounts, double fromPointer), (double toCounts, double toPointer)) = (Curve[part - 1], Curve[part]);
            double steepness = (toPointer - fromPointer) / (toCounts - fromCounts);
            return back ? fromCounts + (value - fromPointer) / steepness : fromPointer + (value - fromCounts) * steepness;
        }

        [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SystemParametersInfo(uint action, uint parameter, Span<int> values, uint update);
    }
}
