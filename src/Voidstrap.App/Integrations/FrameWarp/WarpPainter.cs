using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.FrameGeneration;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class WarpPainter : IDisposable
    {
        private const float LeastDepth = 0.05f;

        [StructLayout(LayoutKind.Sequential)]
        private struct PaintParams
        {
            public Vector4 Size;
            public Vector4 PlaceNow;
            public Vector4 PlaceThen;
            public Vector4 View;
            public Vector4 BackX;
            public Vector4 BackY;
            public Vector4 BackZ;
            public Vector4 Slide;
            public Vector4 TurnThen;
            public Vector4 StepThen;
            public Vector4 Edge;
            public Vector4 Cells;
            public Vector4 Beyond;
        }

        private readonly MotionGpu _gpu;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _pixelShader;
        private readonly ID3D11RenderTargetView[] _targets = new ID3D11RenderTargetView[2];

        public WarpPainter(MotionGpu gpu)
        {
            _gpu = gpu;
            _constants = gpu.Device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<PaintParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                }
            );
            _vertexShader = gpu.Vertex(PaintShaders.Source, "VSMain");
            _pixelShader = gpu.Pixel(PaintShaders.Source, "PSPaint");
        }

        public void Paint(
            in WarpPicture now,
            in WarpPicture then,
            float share,
            Vector3 shift,
            Vector3 centre,
            float focal,
            int width,
            int height,
            int margin,
            Vector2 cells,
            ID3D11RenderTargetView world,
            ID3D11RenderTargetView front
        )
        {
            WarpView view = now.View;
            float angle = shift.Length(), old = then.View == null ? 0 : 1 - share;
            Quaternion forth = angle > 0 ? Quaternion.CreateFromAxisAngle(-shift / angle, angle) : Quaternion.Identity, back = Quaternion.Conjugate(forth);
            var turn = new Vector3(view.Turn.X, view.Turn.Y, view.Turn.Z);
            float turned = turn.Length();
            Quaternion before = turned > 0 ? Quaternion.CreateFromAxisAngle(turn / turned, turned) : Quaternion.Identity;
            Vector3 walk = view.Step - centre + Vector3.Transform(centre, before);
            walk = Vector3.Transform(walk, Quaternion.Conjugate(before)) * old;
            Vector3 slide = Vector3.Transform(centre, back) - centre + walk;
            float zoom = 1 + view.Turn.W * old;
            Vector3 x = Vector3.Transform(Vector3.UnitX, back), y = Vector3.Transform(Vector3.UnitY, back), z = Vector3.Transform(Vector3.UnitZ, back);
            Vector4 over = Overflow(x, y, z, focal, zoom, width, height);
            Vector2 plate = new(view.Plate.Width, view.Plate.Height), layer = new(view.Matte.Width, view.Matte.Height);
            var paint = new PaintParams
            {
                Size = new Vector4(width, height, 1f / width, 1f / height),
                PlaceNow = new Vector4(now.Left, now.Top, 1f / now.Width, 1f / now.Height),
                PlaceThen = then.View == null ? default : new Vector4(then.Left, then.Top, 1f / then.Width, 1f / then.Height),
                View = new Vector4(focal, share, margin, then.View == null ? 0 : 1),
                BackX = new Vector4(x, zoom),
                BackY = new Vector4(y, 0),
                BackZ = new Vector4(z, 0),
                Slide = new Vector4(slide, 0),
                TurnThen = view.Turn,
                StepThen = new Vector4(view.Step, 0),
                Edge = over,
                Cells = new Vector4(cells / new Vector2(width, height), 1.5f / view.Matte.Width, 1.5f / view.Matte.Height),
                Beyond = new Vector4(layer / plate / new Vector2(width, height), (plate.X - layer.X) / plate.X / 2, (plate.Y - layer.Y) / plate.Y / 2),
            };
            ID3D11DeviceContext context = _gpu.Context;
            context.UpdateSubresource(paint, _constants);
            _gpu.BeginDraw();
            context.PSSetConstantBuffer(0, _constants);
            (_targets[0], _targets[1]) = (world, front);
            context.OMSetBlendState(null);
            context.OMSetRenderTargets(_targets);
            context.RSSetViewport(new Viewport(0, 0, width + margin * 2, height + margin * 2, 0, 1));
            context.IASetInputLayout(null);
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.VSSetShader(_vertexShader);
            context.PSSetShader(_pixelShader);
            _gpu.SetPixelInputs(now.Image, then.Image ?? now.Image, view.Matte.Read, (then.View ?? view).Matte.Read, view.Near.Read, view.Plate.Read, view.Fill.Read, view.Around.Read);
            context.Draw(3, 0);
            _gpu.SetPixelInputs();
        }

        public void Dispose() => _constants.Dispose();

        private static Vector4 Overflow(Vector3 x, Vector3 y, Vector3 z, float focal, float zoom, int width, int height)
        {
            Vector4 over = default;
            var middle = new Vector2(width, height) / 2;
            for (int i = 0; i < 9; i++)
            {
                var at = new Vector2(width * (i % 3) * 0.5f, height * (i / 3) * 0.5f);
                Vector2 ray = (at - middle) / (focal * zoom);
                Vector3 a = x * ray.X + y * ray.Y + z;
                Vector2 from = middle + new Vector2(a.X, a.Y) * focal / Math.Max(a.Z, LeastDepth);
                if (i % 3 == 0)
                    over.X = Math.Max(over.X, -from.X);
                if (i / 3 == 0)
                    over.Y = Math.Max(over.Y, -from.Y);
                if (i % 3 == 2)
                    over.Z = Math.Max(over.Z, from.X - width);
                if (i / 3 == 2)
                    over.W = Math.Max(over.W, from.Y - height);
            }
            return Vector4.Min(over, new Vector4(width, height, width, height));
        }
    }
}
