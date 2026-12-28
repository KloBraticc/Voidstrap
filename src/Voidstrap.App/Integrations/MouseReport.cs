namespace Voidstrap.Integrations
{
    internal readonly record struct MouseReport(double TimeMs, int DeltaX, int DeltaY, ushort Buttons)
    {
        public const ushort RightDown = 0x4;
        public const ushort RightUp = 0x8;
    }
}
