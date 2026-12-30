using System.Runtime.InteropServices;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Voidstrap.Integrations.Overlays
{
    internal sealed partial class ProcessGpuTime
    {
        private const int NodeStatistics = 5;
        private const int ProcessNodeStatistics = 6;
        private const int MostNodes = 64;
        private const double TicksPerMs = 10000;

        private readonly uint _adapterLow;
        private readonly int _adapterHigh;
        private readonly long[] _ownTicks = new long[MostNodes];
        private readonly long[] _allTicks = new long[MostNodes];
        private long _idleReadAt;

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
                if (!TryRead(ProcessNodeStatistics, node, out long running))
                    return node == 0 ? double.NaN : ticks / TicksPerMs;
                ticks += running;
            }
            return ticks / TicksPerMs;
        }

        public double ReadIdle()
        {
            double passed = _idleReadAt == 0 ? 0 : Stopwatch.GetElapsedTime(_idleReadAt).TotalMilliseconds * TicksPerMs;
            _idleReadAt = Stopwatch.GetTimestamp();
            long most = 0;
            double busy = double.NaN;
            for (int node = 0; node < MostNodes && TryRead(ProcessNodeStatistics, node, out long own) && TryRead(NodeStatistics, node, out long all); node++)
            {
                if (own - _ownTicks[node] > most)
                    (most, busy) = (own - _ownTicks[node], (all - _allTicks[node]) / passed);
                (_ownTicks[node], _allTicks[node]) = (own, all);
            }
            return passed > 0 ? Math.Clamp(1 - busy, 0, 1) : double.NaN;
        }

        private bool TryRead(int type, int node, out long runningTime)
        {
            var statistics = new QueryStatistics
            {
                Type = type,
                AdapterLow = _adapterLow,
                AdapterHigh = _adapterHigh,
                Process = type == ProcessNodeStatistics ? GetCurrentProcess() : IntPtr.Zero,
                Node = node,
            };
            bool read = D3DKMTQueryStatistics(ref statistics) == 0;
            runningTime = statistics.RunningTime;
            return read;
        }
    }
}
