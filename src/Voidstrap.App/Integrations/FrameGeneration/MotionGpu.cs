using System.Numerics;
using System.Runtime.InteropServices;
using Voidstrap.Integrations.Overlays;
using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class MotionGpu : IDisposable
    {
        private const int Slots = 16;

        private readonly List<IDisposable> _owned = [];
        private readonly ID3D11SamplerState[] _samplers;
        private readonly ID3D11Buffer _constants;
        private readonly ID3D11ShaderResourceView[] _reads = new ID3D11ShaderResourceView[Slots];
        private readonly ID3D11UnorderedAccessView[] _writes = new ID3D11UnorderedAccessView[2];
        private MotionParams _params;

        public MotionGpu(ID3D11Device device, ID3D11DeviceContext context)
        {
            Device = device;
            Context = context;
            _samplers = [CreateSampler(Filter.MinMagMipLinear), CreateSampler(Filter.MinMagMipPoint)];
            _constants = Own(
                device.CreateBuffer(
                    new BufferDescription
                    {
                        ByteWidth = (uint)Marshal.SizeOf<MotionParams>(),
                        BindFlags = BindFlags.ConstantBuffer,
                        Usage = ResourceUsage.Default,
                    }
                )
            );
        }

        public ID3D11Device Device { get; }

        public ID3D11DeviceContext Context { get; }

        public Vector4 Work { get; set; }

        public void SetMoments(ReadOnlySpan<float> positions) => positions.CopyTo(_params.Moments);

        public ID3D11ComputeShader Compute(string source, string entry) =>
            Own(Device.CreateComputeShader(OverlayShaderCompiler.Compile(source, entry, "cs_5_0")));

        public ID3D11VertexShader Vertex(string source, string entry) =>
            Own(Device.CreateVertexShader(OverlayShaderCompiler.Compile(source, entry, "vs_5_0")));

        public ID3D11PixelShader Pixel(string source, string entry) =>
            Own(Device.CreatePixelShader(OverlayShaderCompiler.Compile(source, entry, "ps_5_0")));

        public void BeginCompute()
        {
            Context.OMSetRenderTargets((ID3D11RenderTargetView?)null!);
            Context.CSSetConstantBuffer(0, _constants);
            Context.CSSetSamplers(0, _samplers);
        }

        public void EndCompute()
        {
            Array.Clear(_writes);
            Array.Clear(_reads);
            Context.CSSetUnorderedAccessViews(0, _writes);
            Context.CSSetShaderResources(0, _reads);
        }

        public void BeginDraw()
        {
            Context.PSSetConstantBuffer(0, _constants);
            Context.PSSetSamplers(0, _samplers);
        }

        public void SetParams(GpuImage level, GpuImage grid, Vector4 args)
        {
            _params.Work = Work;
            _params.Level = SizeOf(level);
            _params.Grid = SizeOf(grid);
            _params.Args = args;
            Context.UpdateSubresource(_params, _constants);
        }

        public void SetPixelInputs(params ReadOnlySpan<ID3D11ShaderResourceView?> inputs)
        {
            Bind(inputs);
            Context.PSSetShaderResources(0, _reads);
        }

        public void Run(
            ID3D11ComputeShader shader,
            GpuImage output,
            GpuImage? output2,
            int groupSize,
            params ReadOnlySpan<ID3D11ShaderResourceView?> inputs
        ) => Dispatch(shader, output, output2, (output.Width + groupSize - 1) / groupSize, (output.Height + groupSize - 1) / groupSize, inputs);

        public void Dispatch(
            ID3D11ComputeShader shader,
            GpuImage output,
            GpuImage? output2,
            int groupsX,
            int groupsY,
            params ReadOnlySpan<ID3D11ShaderResourceView?> inputs
        ) => Dispatch(shader, output, output2, groupsX, groupsY, 1, inputs);

        public void Dispatch(
            ID3D11ComputeShader shader,
            GpuImage output,
            GpuImage? output2,
            int groupsX,
            int groupsY,
            int groupsZ,
            params ReadOnlySpan<ID3D11ShaderResourceView?> inputs
        )
        {
            _writes[0] = output.Write;
            _writes[1] = output2?.Write!;
            Context.CSSetUnorderedAccessViews(0, _writes);
            Bind(inputs);
            Context.CSSetShaderResources(0, _reads);
            Context.CSSetShader(shader);
            Context.Dispatch((uint)groupsX, (uint)groupsY, (uint)groupsZ);
        }

        public void Dispose()
        {
            foreach (IDisposable resource in _owned)
                resource.Dispose();
            _owned.Clear();
        }

        private static Vector4 SizeOf(GpuImage image) => new(image.Width, image.Height, 1f / image.Width, 1f / image.Height);

        private void Bind(ReadOnlySpan<ID3D11ShaderResourceView?> inputs)
        {
            for (int i = 0; i < Slots; i++)
                _reads[i] = i < inputs.Length ? inputs[i]! : null!;
        }

        private T Own<T>(T resource)
            where T : IDisposable
        {
            _owned.Add(resource);
            return resource;
        }

        private ID3D11SamplerState CreateSampler(Filter filter) =>
            Own(
                Device.CreateSamplerState(
                    new SamplerDescription
                    {
                        Filter = filter,
                        AddressU = TextureAddressMode.Clamp,
                        AddressV = TextureAddressMode.Clamp,
                        AddressW = TextureAddressMode.Clamp,
                        ComparisonFunc = ComparisonFunction.Never,
                        MaxLOD = float.MaxValue,
                    }
                )
            );
    }
}
