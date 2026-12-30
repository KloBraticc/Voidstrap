namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct HookedMove(double TimeMs, int X, int Y, int CursorX, int CursorY, bool RightPressed);
}
