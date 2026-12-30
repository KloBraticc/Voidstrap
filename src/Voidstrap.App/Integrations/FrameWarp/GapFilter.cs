namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class GapFilter(FrameDelay delay)
    {
        private const double Pixel = LookTracker.Pixel;
        private const double LooseMs = 15;
        private const double WanderShare = 0.02;
        private const double LostShare = 0.5;
        private const double LeastTravel = 3 * Pixel;
        private const double LargestSlip = 4 * Pixel;
        private const double OutlierSpread = 16;
        private const double MostSurprise = 6;
        private const double SurpriseKeep = 0.7;
        private const double LeastJitter = 0.05;
        private const double JitterPace = 0.1;
        private const double GrainPace = 0.05;
        private const double BurstShare = 4;
        private const double SteadyMs = 2;
        private const double TightLateMs = 5;
        private const double TightJitterMs = 3.5;

        private double _yaw;
        private double _both;
        private double _pitch;
        private double _late;
        private double _lateYaw;
        private double _latePitch;
        private double _jitter = 4;
        private double _grain = Square(0.3 * Pixel);
        private double _surprise;
        private double _leftMs;
        private bool _moving;

        public bool Tight { get; set; }

        private double MostLate => Square(Tight ? TightLateMs : LooseMs);

        public double JitterMs => Math.Sqrt(_jitter);

        public double DoubtMs => Math.Sqrt(_jitter + _late);

        public void Restart()
        {
            _yaw = _pitch = Square(Pixel);
            _both = 0;
            LoosenDelay();
        }

        public void LoosenDelay()
        {
            _late = Square(LooseMs);
            _lateYaw = _latePitch = 0;
        }

        public void Steady()
        {
            _late = Math.Min(_late, Square(SteadyMs));
            _lateYaw = _latePitch = _surprise = 0;
            _moving = false;
        }

        public double Slip(double fromPace, double toPace) => Math.Sqrt(_jitter * (Square(fromPace) + Square(toPace)) + _late * Square(toPace));

        public void Pass(double passed, double trust, LookAngles doubt)
        {
            _yaw += doubt.Yaw;
            _pitch += doubt.Pitch;
            _late = Math.Min(Square(Math.Sqrt(_late) + (1 - trust) * LostShare * passed) + Square(WanderShare * passed), MostLate);
        }

        public void Learn(LookAngles gap, LookAngles speed, double capturedMs, double readMs, double passed, LookAngles sway, LookAngles burst)
        {
            double pace = speed.Length, before = _moving ? _leftMs : double.NaN;
            _moving = pace * passed > LeastTravel;
            if (!_moving)
            {
                _surprise = 0;
                if (gap.Length * gap.Length > OutlierSpread * (_yaw + _pitch + _grain))
                    Widen(gap.Yaw, gap.Pitch);
                return;
            }
            double x = speed.Yaw / pace, y = speed.Pitch / pace, square = pace * pace;
            double along = gap.Yaw * x + gap.Pitch * y, aside = gap.Pitch * x - gap.Yaw * y;
            double spreadAlong = _yaw * x * x + 2 * _both * x * y + _pitch * y * y, spreadAside = _yaw * y * y - 2 * _both * x * y + _pitch * x * x;
            double shared = _lateYaw * x + _latePitch * y, whole = spreadAlong + 2 * pace * shared + square * _late + _grain + _jitter * square;
            double weight = 1 / (1 + (spreadAlong + _grain) / square);
            delay.Compare(capturedMs, readMs - along / pace, weight, Math.Clamp((pace * _late + shared) * pace / whole, 0, 1), 2 * JitterMs);
            double most = Math.Clamp(passed / 2, 4, 8);
            bool swayed = along * along > OutlierSpread * whole && along * along < BurstShare * (burst.Yaw * x * x + burst.Pitch * y * y);
            if (swayed)
                Widen(along * x, along * y);
            else
                _surprise = _surprise * SurpriseKeep + Math.Clamp(along / Math.Sqrt(whole), -most, most);
            if (Math.Abs(_surprise) > MostSurprise)
            {
                double slip = Math.Min(Math.Abs(along), LargestSlip);
                _late = Math.Min(_late + along * along / square, MostLate);
                Widen(slip * x, slip * y);
                _surprise = 0;
            }
            if (!double.IsNaN(before))
                _jitter += JitterPace * (Math.Clamp((Square(along / pace - before) - (_grain + 2 * (sway.Yaw * x * x + sway.Pitch * y * y)) / square) / 2, LeastJitter, Math.Min(Tight ? Square(TightJitterMs) : double.MaxValue, Math.Max(1, passed * passed / 4))) - _jitter);
            if (aside * aside > OutlierSpread * (spreadAside + _grain))
                Widen(aside * y, aside * x);
            _grain += GrainPace * (Math.Clamp(aside * aside - spreadAside, Square(0.1 * Pixel), Square(2 * Pixel)) - _grain);
        }

        public double Later(LookAngles gap, LookAngles speed) => Correct(gap, speed, false).Later;

        public LookAngles Settle(LookAngles gap, LookAngles speed, double laterMs, bool held)
        {
            double late = _late;
            if (held)
                _late = _lateYaw = _latePitch = 0;
            LookAngles change = Correct(held ? gap : gap + speed * laterMs, speed, true).Change, left = gap - change;
            if (held)
                _late = late;
            if (_moving)
                _leftMs = (left.Yaw * speed.Yaw + left.Pitch * speed.Pitch) / Square(speed.Length);
            return change;
        }

        private void Widen(double yaw, double pitch)
        {
            _yaw += yaw * yaw;
            _pitch += pitch * pitch;
        }

        private (LookAngles Change, double Later) Correct(LookAngles gap, LookAngles speed, bool settle)
        {
            double yawYaw = _yaw + _lateYaw * speed.Yaw, yawPitch = _both + _lateYaw * speed.Pitch;
            double pitchYaw = _both + _latePitch * speed.Yaw, pitchPitch = _pitch + _latePitch * speed.Pitch;
            double lateYaw = _lateYaw + _late * speed.Yaw, latePitch = _latePitch + _late * speed.Pitch;
            double sumYaw = yawYaw + speed.Yaw * lateYaw + _grain + _jitter * speed.Yaw * speed.Yaw;
            double sumBoth = yawPitch + speed.Yaw * latePitch + _jitter * speed.Yaw * speed.Pitch;
            double sumPitch = pitchPitch + speed.Pitch * latePitch + _grain + _jitter * speed.Pitch * speed.Pitch;
            double inverse = 1 / (sumYaw * sumPitch - sumBoth * sumBoth);
            double yawA = (yawYaw * sumPitch - yawPitch * sumBoth) * inverse, yawB = (yawPitch * sumYaw - yawYaw * sumBoth) * inverse;
            double pitchA = (pitchYaw * sumPitch - pitchPitch * sumBoth) * inverse, pitchB = (pitchPitch * sumYaw - pitchYaw * sumBoth) * inverse;
            double lateA = (lateYaw * sumPitch - latePitch * sumBoth) * inverse, lateB = (latePitch * sumYaw - lateYaw * sumBoth) * inverse;
            if (settle)
            {
                _yaw -= yawA * yawYaw + yawB * yawPitch;
                _both -= yawA * pitchYaw + yawB * pitchPitch;
                _pitch -= pitchA * pitchYaw + pitchB * pitchPitch;
                _lateYaw -= yawA * lateYaw + yawB * latePitch;
                _latePitch -= pitchA * lateYaw + pitchB * latePitch;
                _late -= lateA * lateYaw + lateB * latePitch;
                (_yaw, _pitch, _late) = (Math.Max(_yaw, 0), Math.Max(_pitch, 0), Math.Max(_late, 0));
            }
            return (new LookAngles(yawA * gap.Yaw + yawB * gap.Pitch, pitchA * gap.Yaw + pitchB * gap.Pitch), lateA * gap.Yaw + lateB * gap.Pitch);
        }

        private static double Square(double value) => value * value;
    }
}
