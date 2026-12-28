using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct CameraHint(Vector3 Turn, double Along, double Across, Vector3 Orbit, Vector3 Drift, double Slack, double Lift = 0);
}
