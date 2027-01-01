using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Voidstrap.Integrations.AntiAliasing
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct AntiAliasingParams
    {
        public Vector4 Dims;
        public Vector4 SrcRect;
    }

    internal sealed class AntiAliasingOverlay
    {
        private const string LOG_IDENT = "AntiAliasing";

        private static readonly ID3D11ShaderResourceView[] _nullSrvs = new ID3D11ShaderResourceView[2];

        private readonly Dictionary<string, ID3D11PixelShader> _shaders = [];
        private readonly RenderImage?[] _work = new RenderImage?[2];

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private ID3D11VertexShader? _vs;
        private ID3D11SamplerState? _sampler;
        private ID3D11Buffer? _cbuffer;

        private int _width;
        private int _height;
        private int _method;
        private int _history;
        private bool _seeded;

        public void AttachExternal(ID3D11Device device, ID3D11DeviceContext context, int width, int height)
        {
            _device = device;
            _context = context;
            _vs = device.CreateVertexShader(OverlayShaderCompiler.Compile(AntiAliasingShaders.Source, "VSMain", "vs_5_0"));
            _sampler = device.CreateSamplerState(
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
            _cbuffer = device.CreateBuffer(
                new BufferDescription
                {
                    ByteWidth = (uint)Marshal.SizeOf<AntiAliasingParams>(),
                    BindFlags = BindFlags.ConstantBuffer,
                    Usage = ResourceUsage.Default,
                    CPUAccessFlags = CpuAccessFlags.None,
                }
            );
            Resize(width, height);
            Select(AntiAliasingSettings.MethodIndex);
            App.Logger.WriteLine(LOG_IDENT, $"Attached as a composited stage at {_width}x{_height}");
        }

        public void RenderInto(ID3D11ShaderResourceView input, ID3D11RenderTargetView output, int width, int height)
        {
            if (width != _width || height != _height)
                Resize(width, height);
            int method = AntiAliasingSettings.MethodIndex;
            if (method != _method && AntiAliasingPreparation.Finished(method))
                Select(method);
            _context!.VSSetShader(_vs);
            _context.PSSetConstantBuffer(0, _cbuffer);
            _context.PSSetSampler(0, _sampler);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewport(new Viewport(0, 0, _width, _height, 0, 1));
            Render(input, output);
            _context.PSSetShaderResources(0, _nullSrvs);
        }

        private void Resize(int width, int height)
        {
            _width = width;
            _height = height;
            ReleaseWork();
            _context!.UpdateSubresource(
                new AntiAliasingParams { Dims = new Vector4(width, height, 1f / width, 1f / height), SrcRect = new Vector4(0f, 0f, 1f, 1f) },
                _cbuffer!
            );
        }

        private void Select(int method)
        {
            _method = method;
            ReleaseWork();
            App.Logger.WriteLine(LOG_IDENT, "Method active: " + AntiAliasingSettings.MethodNames[method]);
        }

        private void Render(ID3D11ShaderResourceView input, ID3D11RenderTargetView output)
        {
            switch (_method)
            {
                case 1:
                    Draw("PSFxaa", output, input);
                    break;
                case 2:
                    Draw("PSFxaaUltra", output, input);
                    break;
                case 3:
                case 4:
                    Draw("PSSmaaEdge", Work(0).Target, input);
                    Draw(_method == 4 ? "PSSmaaWeightsUltra" : "PSSmaaWeights", Work(1).Target, Work(0).Read);
                    Draw("PSSmaaBlend", output, input, Work(1).Read);
                    break;
                case 5:
                    Draw("PSDlaaMask", Work(0).Target, input);
                    Draw("PSDlaa", output, Work(0).Read);
                    break;
                case 6:
                    Draw("PSNfaa", output, input);
                    break;
                case 7:
                    RenderImage last = Work(_history), next = Work(_history ^ 1);
                    if (!_seeded)
                        Draw("PSPass", last.Target, input);
                    _seeded = true;
                    Draw("PSTsaa", next.Target, input, last.Read);
                    Draw("PSTsaaSharpen", output, next.Read);
                    _history ^= 1;
                    break;
                default:
                    Draw("PSPass", output, input);
                    break;
            }
        }

        private void Draw(string pass, ID3D11RenderTargetView target, ID3D11ShaderResourceView first, ID3D11ShaderResourceView? second = null)
        {
            _context!.PSSetShaderResources(0, _nullSrvs);
            _context.OMSetRenderTargets(target);
            _context.PSSetShader(Shader(pass));
            _context.PSSetShaderResource(0, first);
            if (second != null)
                _context.PSSetShaderResource(1, second);
            _context.Draw(3, 0);
        }

        private ID3D11PixelShader Shader(string pass)
        {
            if (!_shaders.TryGetValue(pass, out ID3D11PixelShader? shader))
                _shaders[pass] = shader = _device!.CreatePixelShader(OverlayShaderCompiler.Compile(AntiAliasingShaders.Source, pass, "ps_5_0"));
            return shader;
        }

        private RenderImage Work(int index) => _work[index] ??= new RenderImage(_device!, _width, _height);

        private void ReleaseWork()
        {
            for (int i = 0; i < _work.Length; i++)
            {
                _work[i]?.Dispose();
                _work[i] = null;
            }
            _seeded = false;
        }

        public void DisposeExternal()
        {
            ReleaseWork();
            foreach (ID3D11PixelShader shader in _shaders.Values)
                shader.Dispose();
            _shaders.Clear();
            _cbuffer?.Dispose();
            _sampler?.Dispose();
            _vs?.Dispose();
            _cbuffer = null;
            _sampler = null;
            _vs = null;
        }
    }
}
