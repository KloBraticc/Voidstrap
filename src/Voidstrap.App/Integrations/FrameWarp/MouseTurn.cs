using System.Numerics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal readonly record struct MouseTurn(bool Known, Vector3 Push, Vector3 Before, Vector3 After, double JitterMs, double DoubtMs, double OwnX, double OwnY);
}
