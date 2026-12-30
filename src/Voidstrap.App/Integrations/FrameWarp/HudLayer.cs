using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.FrameWarp
{
    internal sealed class HudLayer : IDisposable
    {
        private const int Block = 8;
        private const int StateBytes = 24;
        private const int Outputs = 4;
        private const int Rounds = 20;
        private const int MostPixels = 9000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct HudParams
        {
            public Vector4 Shape;
            public Vector4 Place;
            public Vector4 Finer;
        }

        private readonly MotionGpu _gpu;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11ComputeShader _learnShader;
        private readonly ID3D11ComputeShader _leftShader;
        private readonly ID3D11VertexShader _vertexShader;
        private readonly ID3D11PixelShader _settleShader;
        private readonly ID3D11UnorderedAccessView[] _writes = new ID3D11UnorderedAccessView[Outputs];
        private ID3D11Buffer? _learned;
        private ID3D11UnorderedAccessView? _learnedWrite;
        private GpuImage? _open;
        private GpuImage? _awake;
        private GpuImage? _left;
        private int _width;
        private int _height;
        private int _round;
        private int _finer;

        public HudLayer(MotionGpu gpu)
        {
            _gpu = gpu;
            _constants = gpu.Device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<HudParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                }
            );
            _learnShader = gpu.Compute(HudShaders.Source, "CSLearn");
            _leftShader = gpu.Compute(HudShaders.Source, "CSLeft");
            _vertexShader = gpu.Vertex(HudShaders.Source, "VSMain");
            _settleShader = gpu.Pixel(HudShaders.Source, "PSSettle");
        }

        public GpuImage Left => _left!;

        public void Resize(int width, int height, int layerWidth, int layerHeight)
        {
            _left?.Dispose();
            _left = new GpuImage(_gpu.Device, layerWidth, layerHeight, Format.R16G16_Float);
            int finer = width * height > MostPixels ? 2 : 1;
            (width, height) = ((width + finer - 1) / finer, (height + finer - 1) / finer);
            if (_learned != null && width == _width && height == _height && finer == _finer)
                return;
            Release();
            (_width, _height, _finer) = (width, height, finer);
            _learned = _gpu.Device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)(Blocks(width) * Blocks(height) * Block * Block * StateBytes),
                    BindFlags = BindFlags.UnorderedAccess,
                    Usage = ResourceUsage.Default,
                    MiscFlags = ResourceOptionFlags.BufferStructured,
                    StructureByteStride = StateBytes,
                }
            );
            _learnedWrite = _gpu.Device.CreateUnorderedAccessView(_learned);
            _open = new GpuImage(_gpu.Device, width, height, Format.R8_UNorm);
            _awake = new GpuImage(_gpu.Device, Blocks(width), Blocks(height), Format.R32_UInt);
            Forget();
        }

        public void Learn(in WarpPicture captured, WarpView view, WarpView old, GpuImage fit, GpuImage low, GpuImage high, GpuImage enclosed)
        {
            ID3D11DeviceContext context = _gpu.Context;
            _round = (_round + 1) % Rounds;
            var hud = new HudParams
            {
                Shape = new Vector4(_width, _height, 1f / _width, 1f / _height),
                Place = new Vector4(captured.Left, captured.Top, Blocks(_width), _round),
                Finer = new Vector4(_finer, _finer * _finer, 1f / captured.Width, 1f / captured.Height),
            };
            context.UpdateSubresource(hud, _constants);
            context.CSSetConstantBuffer(2, _constants);
            _gpu.EndCompute();
            (_writes[0], _writes[1], _writes[2], _writes[3]) = (_learnedWrite!, view.Clean.Write, _open!.Write, _awake!.Write);
            context.CSSetUnorderedAccessViews(0, _writes);
            context.CSSetShaderResources(0, [captured.Image!, old.Plate.Read, view.Near.Read, fit.Read, low.Read, high.Read, old.Clean.Read, enclosed.Read]);
            context.CSSetShader(_learnShader);
            context.Dispatch((uint)Blocks(_width), (uint)Blocks(_height), 1);
            Array.Clear(_writes);
            context.CSSetUnorderedAccessViews(0, _writes);
            _gpu.EndCompute();
        }

        public void Settle(WarpView view, RenderImage frame, ID3D11Buffer camera)
        {
            ID3D11DeviceContext context = _gpu.Context;
            _gpu.BeginDraw();
            context.PSSetConstantBuffer(1, camera);
            context.PSSetConstantBuffer(2, _constants);
            context.OMSetBlendState(null);
            context.IASetInputLayout(null);
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.VSSetShader(_vertexShader);
            context.OMSetRenderTargets(frame.Target);
            _gpu.SetPixelInputs(view.Clean.Read, _open!.Read);
            context.RSSetViewport(new Viewport(0, 0, frame.Width, frame.Height, 0, 1));
            context.PSSetShader(_settleShader);
            context.Draw(3, 0);
            _gpu.SetPixelInputs();
        }

        public void Hand(WarpView view, GpuImage enclosed) => _gpu.Run(_leftShader, _left!, null, 8, enclosed.Read, view.Clean.Read);

        public void Dispose()
        {
            Release();
            _left?.Dispose();
            _constants.Dispose();
        }

        private static int Blocks(int size) => (size + Block - 1) / Block;

        private void Forget()
        {
            _gpu.Context.ClearUnorderedAccessView(_learnedWrite!, new Int4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_awake!.Write, new Int4(0, 0, 0, 0));
            _gpu.Context.ClearUnorderedAccessView(_open!.Write, new Color4(1, 1, 1, 1));
        }

        private void Release()
        {
            _learnedWrite?.Dispose();
            _learned?.Dispose();
            _open?.Dispose();
            _awake?.Dispose();
            (_learnedWrite, _learned, _open, _awake) = (null, null, null, null);
        }
    }
}
