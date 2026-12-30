using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct CameraHint(Vector3 Turn, double Along, double Across, Vector3 Orbit, Vector3 Drift, double Slack, double Lift = 0, double SureAlong = 0, double SureAcross = 0, double Zoom = 0, double ZoomDoubt = 0);
}
