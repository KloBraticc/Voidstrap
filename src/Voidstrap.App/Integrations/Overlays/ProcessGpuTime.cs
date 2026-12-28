using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class ProcessGpuTime
    {
        private const int ProcessNodeStatistics = 6;
        private const int MostNodes = 64;
        private const double TicksPerMs = 10000;

        private readonly uint _adapterLow;
        private readonly int _adapterHigh;

        [StructLayout(LayoutKind.Explicit, Size = 808)]
        private struct QueryStatistics
        {
            [FieldOffset(0)]
            public int Type;

            [FieldOffset(4)]
            public uint AdapterLow;

            [FieldOffset(8)]
            public int AdapterHigh;

            [FieldOffset(16)]
            public IntPtr Process;

            [FieldOffset(24)]
            public long RunningTime;

            [FieldOffset(800)]
            public int Node;
        }

        [LibraryImport("kernel32.dll")]
        private static partial IntPtr GetCurrentProcess();

        [LibraryImport("gdi32.dll")]
        private static partial int D3DKMTQueryStatistics(ref QueryStatistics statistics);

        public ProcessGpuTime(ID3D11Device device)
        {
            using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
            var luid = adapter.Description.Luid;
            _adapterLow = luid.LowPart;
            _adapterHigh = luid.HighPart;
        }

        public double ReadMs()
        {
            long ticks = 0;
            for (int node = 0; node < MostNodes; node++)
            {
                var statistics = new QueryStatistics
                {
                    Type = ProcessNodeStatistics,
                    AdapterLow = _adapterLow,
                    AdapterHigh = _adapterHigh,
                    Process = GetCurrentProcess(),
                    Node = node,
                };
                if (D3DKMTQueryStatistics(ref statistics) != 0)
                    return node == 0 ? double.NaN : ticks / TicksPerMs;
                ticks += statistics.RunningTime;
            }
            return ticks / TicksPerMs;
        }
    }
}
