namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct FramePlace(double FromMs, double ToMs, double Share)
    {
        public double TimeMs => FromMs + (ToMs - FromMs) * Share;

        public static FramePlace At(double frameMs) => new(frameMs, frameMs, 0);
    }
}
