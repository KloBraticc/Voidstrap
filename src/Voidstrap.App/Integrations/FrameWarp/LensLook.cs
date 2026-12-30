namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct LensLook(CameraGauge Gauge, MouseTurn Mouse, double Guess, double Home, double Slide, double Opened, double Bias, double Green, double PassedMs);
}
