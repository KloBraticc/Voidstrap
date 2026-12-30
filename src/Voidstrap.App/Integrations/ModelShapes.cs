using System.Windows;
using System.Windows.Media.Media3D;

namespace Voidstrap.Integrations;

internal static class ModelShapes
{
    private const int RoundSteps = 32;

    private const int SphereRows = 16;

    private static readonly (Vector3D Normal, Vector3D Right, Vector3D Up)[] BoxFaces =
    [
        (new(1, 0, 0), new(0, 0, -1), new(0, 1, 0)),
        (new(0, 1, 0), new(1, 0, 0), new(0, 0, -1)),
        (new(0, 0, 1), new(1, 0, 0), new(0, 1, 0)),
        (new(-1, 0, 0), new(0, 0, 1), new(0, 1, 0)),
        (new(0, -1, 0), new(1, 0, 0), new(0, 0, 1)),
        (new(0, 0, -1), new(-1, 0, 0), new(0, 1, 0)),
    ];

    public static readonly TexturedMesh[] Sides = Enumerable.Range(0, BoxFaces.Length).Select(side => BuildBox([side])).ToArray();

    public static readonly TexturedMesh Box = BuildBox(Enumerable.Range(0, BoxFaces.Length));

    public static readonly TexturedMesh Sphere = BuildSphere();

    public static readonly TexturedMesh CylinderAlongX = BuildCylinder(static (along, a, b) => new(along, a, b));

    public static readonly TexturedMesh CylinderAlongY = BuildCylinder(static (along, a, b) => new(b, along, a));

    public static readonly TexturedMesh Wedge = BuildFlat(
        [new(-0.5, -0.5, -0.5), new(0.5, -0.5, -0.5), new(0.5, -0.5, 0.5), new(-0.5, -0.5, 0.5), new(0.5, 0.5, 0.5), new(-0.5, 0.5, 0.5)],
        [[0, 1, 2, 3], [3, 2, 4, 5], [1, 0, 5, 4], [1, 4, 2], [0, 3, 5]]
    );

    public static readonly TexturedMesh CornerWedge = BuildFlat(
        [new(-0.5, -0.5, -0.5), new(0.5, -0.5, -0.5), new(0.5, -0.5, 0.5), new(-0.5, -0.5, 0.5), new(0.5, 0.5, -0.5)],
        [[0, 1, 2, 3], [1, 4, 2], [0, 4, 1], [3, 2, 4], [0, 3, 4]]
    );

    private static TexturedMesh BuildBox(IEnumerable<int> sides)
    {
        TexturedMesh mesh = new();
        foreach (int side in sides)
        {
            (Vector3D normal, Vector3D right, Vector3D up) = BoxFaces[side];
            int start = mesh.Positions.Count;
            foreach ((double x, double y) in new[] { (-0.5, -0.5), (0.5, -0.5), (0.5, 0.5), (-0.5, 0.5) })
            {
                mesh.Positions.Add((Point3D)(normal * 0.5 + right * x + up * y));
                mesh.Normals.Add(normal);
                mesh.Coords.Add(new Point(x + 0.5, 0.5 - y));
            }
            mesh.Indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }
        return mesh;
    }

    private static TexturedMesh BuildSphere()
    {
        TexturedMesh mesh = new();
        for (int row = 0; row <= SphereRows; row++)
        for (int step = 0; step <= RoundSteps; step++)
        {
            double tilt = Math.PI * row / SphereRows;
            double turn = 2 * Math.PI * step / RoundSteps;
            Vector3D direction = new(Math.Sin(tilt) * Math.Sin(turn), Math.Cos(tilt), Math.Sin(tilt) * Math.Cos(turn));
            mesh.Positions.Add((Point3D)(direction * 0.5));
            mesh.Normals.Add(direction);
            mesh.Coords.Add(new Point((double)step / RoundSteps, (double)row / SphereRows));
        }
        AddGrid(mesh, SphereRows, RoundSteps);
        return mesh;
    }

    private static TexturedMesh BuildCylinder(Func<double, double, double, Vector3D> place)
    {
        TexturedMesh mesh = new();
        for (int row = 0; row <= 1; row++)
        for (int step = 0; step <= RoundSteps; step++)
        {
            double turn = 2 * Math.PI * step / RoundSteps;
            mesh.Positions.Add((Point3D)place(0.5 - row, Math.Sin(turn) * 0.5, Math.Cos(turn) * 0.5));
            mesh.Normals.Add(place(0, Math.Sin(turn), Math.Cos(turn)));
            mesh.Coords.Add(new Point((double)step / RoundSteps, row));
        }
        AddGrid(mesh, 1, RoundSteps);
        foreach (double end in new[] { 0.5, -0.5 })
        {
            int center = mesh.Positions.Count;
            for (int step = -1; step <= RoundSteps; step++)
            {
                double turn = 2 * Math.PI * step / RoundSteps;
                double radius = step < 0 ? 0 : 0.5;
                mesh.Positions.Add((Point3D)place(end, Math.Sin(turn) * radius, Math.Cos(turn) * radius));
                mesh.Normals.Add(place(end * 2, 0, 0));
                mesh.Coords.Add(new Point(0.5 + Math.Cos(turn) * radius, 0.5 - Math.Sin(turn) * radius));
                if (step > 0)
                    mesh.Indices.AddRange([center, center + step, center + step + 1]);
            }
        }
        return mesh;
    }

    private static void AddGrid(TexturedMesh mesh, int rows, int steps)
    {
        for (int row = 0; row < rows; row++)
        for (int step = 0; step < steps; step++)
        {
            int start = row * (steps + 1) + step;
            int below = start + steps + 1;
            mesh.Indices.AddRange([start, below, below + 1, start, below + 1, start + 1]);
        }
    }

    private static TexturedMesh BuildFlat(Point3D[] corners, int[][] faces)
    {
        TexturedMesh mesh = new();
        Point3D inside = (Point3D)(corners.Aggregate(default(Vector3D), static (sum, corner) => sum + (Vector3D)corner) / corners.Length);
        foreach (int[] face in faces)
        {
            int start = mesh.Positions.Count;
            Vector3D normal = Vector3D.CrossProduct(corners[face[1]] - corners[face[0]], corners[face[2]] - corners[face[0]]);
            normal.Normalize();
            if (Vector3D.DotProduct(normal, corners[face[0]] - inside) < 0)
                normal.Negate();
            foreach (int corner in face)
            {
                mesh.Positions.Add(corners[corner]);
                mesh.Normals.Add(normal);
                mesh.Coords.Add(new Point(corners[corner].X + 0.5, 0.5 - corners[corner].Z));
            }
            for (int i = 2; i < face.Length; i++)
                mesh.Indices.AddRange([start, start + i - 1, start + i]);
        }
        return mesh;
    }
}
