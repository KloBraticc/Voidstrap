using System.Numerics;
using System.Windows.Media.Media3D;
using Voidstrap.Integrations.Animation;

namespace Voidstrap.Models;

public sealed record AvatarSkin(string[] Bones, int[] First, int[] Second, float[] Weights, Vector3[] SecondPositions, Vector3[] SecondNormals);

public sealed record AvatarMesh(Vector3[] Positions, Vector3[] Normals, Vector2[] Coords, int[] Indices);

public sealed record AvatarPiece(AvatarMesh Mesh, AvatarTexture? Texture, Vector3 Tint, string Part, Matrix3D Offset)
{
    public AvatarSkin? Skin { get; init; }

    public bool DoubleSided { get; init; }
}

public sealed record AvatarEffect(string Kind, string Part, Matrix3D Offset, Vector3 Color);

public sealed record AvatarJoint(string Parent, string Child, RobloxCFrame C0, RobloxCFrame C1);

public sealed record AvatarRig(string Root, IReadOnlyList<AvatarJoint> Joints, AnimationData? Animation);

public sealed record AvatarScene(IReadOnlyList<AvatarPiece> Pieces, Rect3D Bounds, double Yaw)
{
    public double Ground { get; init; } = Bounds.Y;

    public AvatarRig? Rig { get; init; }

    public IReadOnlyList<AvatarEffect> Effects { get; init; } = [];

    // False while an item is missing that could not be downloaded yet
    public bool Complete { get; init; } = true;
}
