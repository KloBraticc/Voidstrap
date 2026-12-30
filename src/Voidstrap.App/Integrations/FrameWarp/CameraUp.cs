using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class CameraUp
    {
        private const double Steepest = 1.5;
        private const double SteepestSlope = 2;
        private const double UnknownPitch = 0.05;
        private const double UnknownRoll = 0.002;
        private const double UsualTilt = 0.15;
        private const double TiltMs = 1000;
        private const double LevelMs = 4000;
        private const double SteadyLevelMs = 2000;
        private const double LeanError = 0.04;
        private const double PinnedPitch = 0.0004;
        private const double Limit = 1.4;
        private const double Polar = 1.2;
        private const double RockingMs = 500;
        private const double TurnError = 0.02;
        private const double Creep = 1e-7;
        private const double LeanPixels = 2;
        private const double Strange = 4;
        private const double MostChange = 0.1;

        private Vector3 _up = Vector3.UnitY;
        private Vector3 _side = Vector3.UnitX;
        private double _pitchSpread = UnknownPitch;
        private double _bothSpread;
        private double _rollSpread = UnknownRoll;
        private double _rocking;

        public bool Steady { get; set; }

        public double Pitch { get; private set; }

        public double Roll { get; private set; }

        private Vector3 Ahead => Vector3.Cross(_side, _up);

        public void Restart()
        {
            _pitchSpread = UnknownPitch;
            _rollSpread = UnknownRoll;
            _bothSpread = 0;
            Set(Pitch, 0);
        }

        public LookAngles Flat(Vector3 turn, double pixel)
        {
            double lean = Lean(turn), square = lean * lean, rolled = lean * square / (square + Square(LeanPixels * pixel));
            double slope = Math.Clamp(Math.Tan(Pitch), -SteepestSlope, SteepestSlope) * Math.Max(0, 1 - _pitchSpread / UnknownPitch);
            return new LookAngles(Vector3.Dot(turn, _up) - rolled * slope, -Vector3.Dot(turn, _side));
        }

        public Vector3 Turn(LookAngles look)
        {
            Quaternion both = Quaternion.CreateFromAxisAngle(_up, (float)look.Yaw) * Quaternion.CreateFromAxisAngle(_side, (float)-look.Pitch);
            if (both.W < 0)
                both = -both;
            var axis = new Vector3(both.X, both.Y, both.Z);
            float size = axis.Length();
            return size < 1e-7f ? 2 * axis : axis * (2 * MathF.Atan2(size, both.W) / size);
        }

        public void Pin(double pitch)
        {
            _pitchSpread = PinnedPitch;
            _bothSpread = 0;
            Set(pitch, Roll);
        }

        public void Lean(Vector3 turn, double mostYaw, double passed, double pixel)
        {
            double yaw = Vector3.Dot(turn, _up), swing = Math.Clamp(yaw, -mostYaw, mostYaw), lean = Lean(turn), noise = Square(LeanPixels * pixel) + (Steady ? Square(LeanError * turn.Length()) : 0);
            double rocking = Math.Max(0, lean * lean - _pitchSpread * swing * swing - noise) / (passed * passed);
            _rocking += (1 - Math.Exp(-passed / RockingMs)) * (rocking - _rocking);
            Learn(swing, 0, lean, noise + _rocking * passed * passed);
        }

        public void Follow(Vector3 turn, double mostYaw, double passed, double pixel)
        {
            double yaw = Vector3.Dot(turn, _up);
            if (mostYaw > 0)
                Lean(turn, mostYaw, passed, pixel);
            _up = Vector3.Transform(_up, Quaternion.Conjugate(Rotation(turn)));
            double risen = Math.Asin(Math.Clamp(_up.Z, -1f, 1f));
            Set(risen, Math.Abs(risen) > Polar ? Roll : Math.Atan2(_up.X, _up.Y));
            Swing(yaw, Square(TurnError * turn.Length()) + Creep);
            double flat = Math.Cos(Pitch), level = 1 - Math.Exp(-passed / (Steady ? SteadyLevelMs : LevelMs));
            Learn(0, 1, -Roll * flat, Square(UsualTilt * flat) * TiltMs / passed);
            _rollSpread = Math.Min(Square(Math.Sqrt(_rollSpread) + Math.Abs(Roll) * flat * level), UnknownPitch);
            Set(Pitch, Roll * (1 - level));
        }

        public void Level(double yaw, double missedPitch, double noise) => Learn(0, yaw, missedPitch, noise);

        private double Lean(Vector3 turn) => Vector3.Dot(turn, Ahead) + Vector3.Dot(turn, _up) * Vector3.Dot(turn, _side) / 2;

        private void Learn(double pitch, double roll, double seen, double noise)
        {
            double toPitch = _pitchSpread * pitch + _bothSpread * roll, toRoll = _bothSpread * pitch + _rollSpread * roll;
            double usual = pitch * toPitch + roll * toRoll + noise, share = 1 / Math.Max(usual, seen * seen / Strange);
            _up += Ahead * (float)Math.Clamp(share * toPitch * seen, -MostChange, MostChange) + _side * (float)Math.Clamp(share * toRoll * seen, -MostChange, MostChange);
            _pitchSpread = Math.Max(_pitchSpread - share * toPitch * toPitch, 0);
            _bothSpread -= share * toPitch * toRoll;
            _rollSpread = Math.Max(_rollSpread - share * toRoll * toRoll, 0);
            double risen = Math.Atan2(_up.Z, Math.Sqrt(_up.X * _up.X + _up.Y * _up.Y));
            Set(risen, Math.Abs(risen) > Polar ? Roll : Math.Atan2(_up.X, _up.Y));
        }

        private void Swing(double yaw, double noise)
        {
            (double sin, double cos) = Math.SinCos(yaw);
            double pitch = _pitchSpread, both = _bothSpread, roll = _rollSpread;
            _pitchSpread = Math.Min(pitch * cos * cos + 2 * both * sin * cos + roll * sin * sin + noise, UnknownPitch);
            _rollSpread = Math.Min(roll * cos * cos - 2 * both * sin * cos + pitch * sin * sin + noise, UnknownPitch);
            double most = Math.Sqrt(_pitchSpread * _rollSpread);
            _bothSpread = Math.Clamp(both * (cos * cos - sin * sin) + (roll - pitch) * sin * cos, -most, most);
        }

        private void Set(double pitch, double roll)
        {
            double most = Steady ? Limit : Steepest;
            (Pitch, Roll) = (Math.Clamp(pitch, -most, most), roll);
            (double rise, double flat) = Math.SinCos(Pitch);
            (double sin, double cos) = Math.SinCos(roll);
            _up = new Vector3((float)(sin * flat), (float)(cos * flat), (float)rise);
            _side = new Vector3((float)cos, (float)-sin, 0);
        }

        private static Quaternion Rotation(Vector3 turn)
        {
            float angle = turn.Length();
            return angle > 0 ? Quaternion.CreateFromAxisAngle(turn / angle, angle) : Quaternion.Identity;
        }

        private static double Square(double value) => value * value;
    }
}
