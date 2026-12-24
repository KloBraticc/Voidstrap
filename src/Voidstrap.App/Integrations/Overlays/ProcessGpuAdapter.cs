using System.Runtime.InteropServices;

namespace Voidstrap.Integrations.Overlays
{
    internal static partial class ProcessGpuAdapter
    {
        private const uint NotEnoughMemory = 8;
        private const int HeaderSize = 8;

        private static readonly Guid _gpuEngines = new("978c167d-4764-4d9c-9824-14747351dc81");

        [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial uint PerfEnumerateCounterSetInstances(
            string? machine,
            in Guid counterSet,
            [Out] byte[]? instances,
            int size,
            out int needed
        );

        public static long? FindRenderAdapterLuid(int processId)
        {
            string prefix = string.Create(CultureInfo.InvariantCulture, $"pid_{processId}_luid_0x");
            return ReadEngineNames()
                .Where(name => name.StartsWith(prefix, StringComparison.Ordinal) && name.Contains("engtype_3D", StringComparison.Ordinal))
                .Select(name => name[prefix.Length..].Split('_'))
                .GroupBy(parts => Convert.ToInt64(parts[0], 16) << 32 | Convert.ToInt64(parts[1], 16))
                .OrderByDescending(engines => engines.Count())
                .FirstOrDefault()
                ?.Key;
        }

        private static List<string> ReadEngineNames()
        {
            byte[] data = [];
            int size;
            uint status;
            do
            {
                status = PerfEnumerateCounterSetInstances(null, in _gpuEngines, data, data.Length, out size);
                if (status == NotEnoughMemory)
                    data = new byte[size + 4096];
            } while (status == NotEnoughMemory);

            List<string> names = [];
            int length;
            for (int at = 0; status == 0 && at < size && (length = BitConverter.ToInt32(data, at)) > HeaderSize; at += length)
                names.Add(Encoding.Unicode.GetString(data, at + HeaderSize, length - HeaderSize).TrimEnd('\0'));
            return names;
        }
    }
}
