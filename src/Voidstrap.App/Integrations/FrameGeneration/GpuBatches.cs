using Vortice.Direct3D11;

namespace Voidstrap.Integrations.FrameGeneration
{
    internal sealed class GpuBatches : IDisposable
    {
        private const int Slots = 8;
        private const double LongestWaitMs = 100;

        private readonly ID3D11DeviceContext _context;
        private readonly ID3D11Query[] _queries = new ID3D11Query[Slots * 3];
        private readonly double[] _pairStarts = new double[Slots];
        private readonly long[] _sentAt = new long[Slots];

        public GpuBatches(ID3D11Device device, ID3D11DeviceContext context)
        {
            _context = context;
            for (int i = 0; i < _queries.Length; i++)
                _queries[i] = device.CreateQuery(new QueryDescription(i % 3 == 0 ? QueryType.TimestampDisjoint : QueryType.Timestamp));
        }

        public long Sent { get; private set; }

        public long Finished { get; private set; }

        public double WaitMs { get; set; }

        public void Begin()
        {
            long slot = Sent % Slots * 3;
            _context.Begin(_queries[slot]);
            _context.End(_queries[slot + 1]);
        }

        public void End(double pairStartMs)
        {
            long slot = Sent % Slots * 3;
            _context.End(_queries[slot + 2]);
            _context.End(_queries[slot]);
            _context.Flush();
            _pairStarts[Sent % Slots] = pairStartMs;
            _sentAt[Sent % Slots] = Stopwatch.GetTimestamp();
            Sent++;
        }

        public bool TryFinish(out double busyMs, out double pairStartMs)
        {
            busyMs = double.NaN;
            pairStartMs = _pairStarts[Finished % Slots];
            long slot = Finished % Slots * 3;
            if (
                Finished == Sent
                || !_context.GetData(_queries[slot], AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint clock)
                || !_context.GetData(_queries[slot + 1], AsyncGetDataFlags.DoNotFlush, out ulong start)
                || !_context.GetData(_queries[slot + 2], AsyncGetDataFlags.DoNotFlush, out ulong end)
            )
                return false;
            double waitMs = Stopwatch.GetElapsedTime(_sentAt[Finished % Slots]).TotalMilliseconds;
            WaitMs += (Math.Min(waitMs, LongestWaitMs) - WaitMs) * 0.25;
            Finished++;
            if (!clock.Disjoint && end > start)
                busyMs = (end - start) * 1000.0 / clock.Frequency;
            return true;
        }

        public void Dispose()
        {
            foreach (ID3D11Query query in _queries)
                query.Dispose();
        }
    }
}
