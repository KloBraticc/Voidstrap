using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.FrameGeneration;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.MotionBlur
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionBlurParams
    {
        public Vector4 Dims;
        public Vector4 Mb;
        public Vector4 Flow;
    }

    internal sealed class MotionBlurOverlay
    {
        private const string LOG_IDENT = "MotionBlur";
        private const float DeadZonePixels = 1.5f;
        private const double ResyncGapMs = 250.0;
        private const double ReferenceFps = 60.0;
        private const int WorkPixels = 129600;

        private static readonly ID3D11ShaderResourceView[] _nullSrvs = new ID3D11ShaderResourceView[3];

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;

        private ID3D11VertexShader? _vs;
        private ID3D11PixelShader? _psPass;
        private ID3D11PixelShader? _psBlur;
        private ID3D11SamplerState? _sampler;
        private ID3D11Buffer? _cbuffer;
        private MotionEstimator? _motion;

        private int _width;
        private int _height;
        private double _lastFrameMs;
        private double _intervalEmaMs;

        public void AttachExternal(ID3D11Device device, ID3D11DeviceContext context, int width, int height)
        {
            _device = device;
            _context = context;
            _width = Math.Max(16, width);
            _height = Math.Max(16, height);
            try
            {
                CreatePipeline();
                _motion = new MotionEstimator(device, context, false);
                _motion.Resize(_width, _height, WorkPixels);
            }
            catch
            {
                DisposeExternal();
                throw;
            }
            ResetHistory();
            App.Logger.WriteLine(LOG_IDENT, $"Attached as a per pixel motion blur stage at {_width}x{_height}");
        }

        private static byte[] Compile(string entry, string profile) => OverlayShaderCompiler.Compile(MotionBlurShaders.Source, entry, profile);

        private void CreatePipeline()
        {
            _vs = _device!.CreateVertexShader(Compile("VSMain", "vs_5_0"));
            _psPass = _device.CreatePixelShader(Compile("PSPass", "ps_5_0"));
            _psBlur = _device.CreatePixelShader(Compile("PSBlur", "ps_5_0"));

            _sampler = _device.CreateSamplerState(
                new SamplerDescription
                {
                    Filter = Filter.MinMagMipLinear,
                    AddressU = TextureAddressMode.Clamp,
                    AddressV = TextureAddressMode.Clamp,
                    AddressW = TextureAddressMode.Clamp,
                    ComparisonFunc = ComparisonFunction.Never,
                    MinLOD = 0,
                    MaxLOD = float.MaxValue,
                }
            );

            _cbuffer = _device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<MotionBlurParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                    CPUAccessFlags = CpuAccessFlags.None,
                }
            );
        }

        private void ResetHistory()
        {
            _lastFrameMs = 0;
            _intervalEmaMs = 0;
            _motion?.Reset();
        }

        private void DrawPass(
            ID3D11PixelShader ps,
            ID3D11RenderTargetView target,
            ID3D11ShaderResourceView t0,
            ID3D11ShaderResourceView? t1 = null,
            ID3D11ShaderResourceView? t2 = null
        )
        {
            _context!.VSSetShader(_vs);
            _context.PSSetConstantBuffer(0, _cbuffer);
            _context.PSSetSampler(0, _sampler);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            _context.PSSetShaderResources(0, _nullSrvs);
            _context.OMSetRenderTargets(target);
            _context.PSSetShader(ps);
            _context.PSSetShaderResource(0, t0);
            if (t1 != null)
                _context.PSSetShaderResource(1, t1);
            if (t2 != null)
                _context.PSSetShaderResource(2, t2);
            _context.Draw(3, 0);
            _context.PSSetShaderResources(0, _nullSrvs);
        }

        public void RenderInto(ID3D11ShaderResourceView input, ID3D11RenderTargetView output, int width, int height, double frameTimeMs = 0)
        {
            width = Math.Max(16, width);
            height = Math.Max(16, height);
            if (width != _width || height != _height)
            {
                _width = width;
                _height = height;
                _motion!.Resize(_width, _height, WorkPixels);
                ResetHistory();
            }

            double now = frameTimeMs > 0 ? frameTimeMs : Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
            double gap = _lastFrameMs > 0 && now > _lastFrameMs ? now - _lastFrameMs : 0;
            if (gap > ResyncGapMs)
            {
                ResetHistory();
                gap = 0;
            }
            _lastFrameMs = now;
            if (gap > 0.5)
            {
                double sample = _intervalEmaMs > 0 ? Math.Clamp(gap, _intervalEmaMs * 0.5, _intervalEmaMs * 2.0) : gap;
                _intervalEmaMs = _intervalEmaMs <= 0 ? sample : _intervalEmaMs * 0.95 + sample * 0.05;
            }
            if (!_motion!.Push(input))
            {
                DrawPass(_psPass!, output, input);
                return;
            }

            int strength = MotionBlurSettings.StrengthIndex;
            double fps = _intervalEmaMs > 0.5 ? 1000.0 / _intervalEmaMs : 60.0;
            float rateScale = (float)Math.Clamp(fps / ReferenceFps, 0.5, 3.0);
            float resolutionScale = Math.Clamp(_height / 1080f, 0.5f, 3f);
            float deadZone = DeadZonePixels * resolutionScale * MathF.Sqrt(Math.Max(1f, rateScale));
            GpuImage current = _motion.Backward;
            GpuImage previous = _motion.HasPreviousFlow ? _motion.PreviousBackward : current;
            _context!.UpdateSubresource(
                new MotionBlurParams
                {
                    Dims = new Vector4(_width, _height, 1f / _width, 1f / _height),
                    Mb = new Vector4(
                        MotionBlurSettings.ShutterFor(strength) * rateScale,
                        MotionBlurSettings.MaxBlurPixelsFor(strength) * resolutionScale,
                        deadZone,
                        0f
                    ),
                    Flow = _motion.FlowScale,
                },
                _cbuffer!
            );
            DrawPass(_psBlur!, output, input, current.Read, previous.Read);
        }

        public void DisposeExternal()
        {
            try
            {
                _motion?.Dispose();
                _motion = null;
                _cbuffer?.Dispose();
                _sampler?.Dispose();
                _psPass?.Dispose();
                _psBlur?.Dispose();
                _vs?.Dispose();
                _cbuffer = null;
                _sampler = null;
                _psPass = null;
                _psBlur = null;
                _vs = null;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("MotionBlurOverlay::DisposeExternal", ex);
            }
        }
    }
}
