namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct LookAngles(double Yaw, double Pitch)
    {
        public double Length => Math.Sqrt(Yaw * Yaw + Pitch * Pitch);

        public static LookAngles operator +(LookAngles a, LookAngles b) => new(a.Yaw + b.Yaw, a.Pitch + b.Pitch);

        public static LookAngles operator -(LookAngles a, LookAngles b) => new(a.Yaw - b.Yaw, a.Pitch - b.Pitch);

        public static LookAngles operator *(LookAngles a, LookAngles b) => new(a.Yaw * b.Yaw, a.Pitch * b.Pitch);

        public static LookAngles operator *(LookAngles a, double b) => new(a.Yaw * b, a.Pitch * b);
    }
}
