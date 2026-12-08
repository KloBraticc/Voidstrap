using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace Voidstrap.Models;

public enum PreviewPartKind
{
    Block,
    Ball,
    Cylinder,
    Wedge
}

public sealed record PreviewPart(string Name, PreviewPartKind Kind, Matrix3D Transform, Vector3D Size, Color Color, int Material);
