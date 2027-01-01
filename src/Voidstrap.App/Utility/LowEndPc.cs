namespace Voidstrap.Utility
{
    internal static class LowEndPc
    {
        private const int WeakProcessorThreads = 4;
        private const long LowMemoryBytes = 6L * 1024 * 1024 * 1024;

        public static readonly bool Processor = Environment.ProcessorCount <= WeakProcessorThreads;

        public static readonly bool Memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < LowMemoryBytes;
    }
}
