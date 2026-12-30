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
            public Vector4 Place;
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
            public Vector4 LagX;
            public Vector4 LagY;
            public Vector4 LagZ;
            public Vector4 LagSlide;
            public Vector4 LagEdge;
            public Vector4 Flow;
            public Vector4 Canvas;
        }

        private readonly MotionGpu _gpu;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _worldShader;
        private readonly ID3D11PixelShader _frontShader;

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
            _worldShader = gpu.Pixel(PaintShaders.Source, "PSPaint");
            _frontShader = gpu.Pixel(PaintShaders.Source, "PSFront");
        }

        public void Paint(
            in WarpPicture now,
            in WarpPicture past,
            float share,
            Vector3 shift,
            Vector3 lag,
            Vector3 centre,
            float focal,
            int width,
            int height,
            int margin,
            Vector2 cells,
            Vector2 flow,
            ID3D11RenderTargetView world,
            ID3D11RenderTargetView front,
            ID3D11RenderTargetView surround
        )
        {
            WarpView view = now.View;
            WarpPicture then = view.Cut ? default : past, shown = then.View == null || share >= 0.5f ? now : then;
            float old = then.View == null ? 0 : 1 - share;
            Quaternion back = Rotation(shift), before = Rotation(new Vector3(view.Turn.X, view.Turn.Y, view.Turn.Z)), late = Rotation(lag);
            Vector3 walk = view.Step - centre + Vector3.Transform(centre, before);
            walk = Vector3.Transform(walk, Quaternion.Conjugate(before)) * old;
            Vector3 slide = Vector3.Transform(centre, back) - centre + walk;
            float zoom = 1 + view.Turn.W * old;
            Vector3 x = Vector3.Transform(Vector3.UnitX, back), y = Vector3.Transform(Vector3.UnitY, back), z = Vector3.Transform(Vector3.UnitZ, back);
            Vector3 lagX = Vector3.Transform(Vector3.UnitX, late), lagY = Vector3.Transform(Vector3.UnitY, late), lagZ = Vector3.Transform(Vector3.UnitZ, late);
            Vector4 over = Overflow(x, y, z, focal, zoom, width, height), lagOver = over;
            bool lags = lag != Vector3.Zero;
            if (lags)
            {
                Quaternion whole = Quaternion.Concatenate(back, late);
                lagOver = Overflow(Vector3.Transform(Vector3.UnitX, whole), Vector3.Transform(Vector3.UnitY, whole), Vector3.Transform(Vector3.UnitZ, whole), focal, zoom, width, height);
            }
            Vector2 plate = new(view.Plate.Width, view.Plate.Height), layer = new(view.Matte.Width, view.Matte.Height);
            var paint = new PaintParams
            {
                Size = new Vector4(width, height, 1f / width, 1f / height),
                Place = new Vector4(shown.Left, shown.Top, 1f / shown.Width, 1f / shown.Height),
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
                LagX = new Vector4(lagX, lags ? 1 : 0),
                LagY = new Vector4(lagY, 0),
                LagZ = new Vector4(lagZ, 0),
                LagSlide = new Vector4(centre - Vector3.Transform(centre, late), 0),
                LagEdge = lagOver,
                Flow = new Vector4(flow, then.View != null && share is > 0 and < 1 ? 1 : 0, 0),
                Canvas = new Vector4(1, margin, margin, 0),
            };
            ID3D11DeviceContext context = _gpu.Context;
            context.UpdateSubresource(paint, _constants);
            _gpu.BeginDraw();
            context.PSSetConstantBuffer(0, _constants);
            context.OMSetBlendState(null);
            context.IASetInputLayout(null);
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.VSSetShader(_vertexShader);
            _gpu.SetPixelInputs(view.Clean.Read, (then.View ?? view).Clean.Read, view.Matte.Read, (then.View ?? view).Matte.Read, view.Near.Read, view.Plate.Read, view.Fill.Read, view.Around.Read, view.Flow.Read);
            Draw(_worldShader, world, width + margin * 2, height + margin * 2);
            var around = Backdrop.Around(width, height);
            paint.Canvas = new Vector4(Backdrop.Shrink, around.MarginX, around.MarginY, 0);
            context.UpdateSubresource(paint, _constants);
            Draw(_worldShader, surround, around.PixelWidth, around.PixelHeight);
            _gpu.SetPixelInputs(shown.Image, shown.View.Clean.Read, view.Matte.Read, (then.View ?? view).Matte.Read, view.Clean.Read, (then.View ?? view).Clean.Read, shown.View.Matte.Read, null, view.Flow.Read);
            Draw(_frontShader, front, width, height);
            _gpu.SetPixelInputs();
        }

        public void Dispose() => _constants.Dispose();

        private static Quaternion Rotation(Vector3 turn)
        {
            float angle = turn.Length();
            return angle > 0 ? Quaternion.CreateFromAxisAngle(turn / angle, angle) : Quaternion.Identity;
        }

        private void Draw(ID3D11PixelShader shader, ID3D11RenderTargetView target, int width, int height)
        {
            ID3D11DeviceContext context = _gpu.Context;
            context.OMSetRenderTargets(target);
            context.RSSetViewport(new Viewport(0, 0, width, height, 0, 1));
            context.PSSetShader(shader);
            context.Draw(3, 0);
        }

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
