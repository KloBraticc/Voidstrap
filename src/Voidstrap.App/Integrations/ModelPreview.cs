using System.Windows.Media.Media3D;

namespace Voidstrap.Integrations;

internal sealed record ModelPreview(Model3D Model, MeshGeometry3D Outline, Rect3D Bounds, double FrontAngle, int Triangles, bool HasMissingShapes);
