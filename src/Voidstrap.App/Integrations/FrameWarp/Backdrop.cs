namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct Backdrop(int Width, int Height, int MarginX, int MarginY)
    {
        public const int Shrink = 8;
        private const double Sideways = 0.36;
        private const double Upwards = 0.6;

        public int PixelWidth => (Width + 2 * MarginX) / Shrink;

        public int PixelHeight => (Height + 2 * MarginY) / Shrink;

        public static Backdrop Around(int width, int height) => new(width, height, Even(width, Sideways), Even(height, Upwards));

        private static int Even(int size, double share)
        {
            int whole = (int)(size * (1 + 2 * share)) / (2 * Shrink) * 2 * Shrink;
            return (whole - size) / 2;
        }
    }
}
