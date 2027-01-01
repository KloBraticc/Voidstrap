using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static partial class CacheCompression
{
    private const string Library = "voidcache";

    private const uint LibraryVersion = 2;

    private static readonly int HalfTheProcessor = Math.Max(1, Environment.ProcessorCount / 2);

    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan DelayInGame = TimeSpan.FromMinutes(5);

    private enum Status
    {
        Done = 0,
        Failed = 1,
        Stopped = 2,
        Unsupported = 3,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Report
    {
        public ulong Files;
        public ulong Compressed;
        public ulong AlreadyCompressed;
        public ulong Busy;
        public ulong Size;
        public ulong Saved;
    }

    private static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    public static Task RunAsync(CancellationToken token) => RunAsync(StartDelay, HalfTheProcessor, token);

    public static Task RunInGameAsync(CancellationToken token) => RunAsync(DelayInGame, 1, token);

    private static async Task RunAsync(TimeSpan delay, int threads, CancellationToken token)
    {
        const string LOG_IDENT = "CacheCompression::RunAsync";
        if (!Supported)
            return;
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
            await Task.Run(() => Run(threads, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The cache stays uncompressed, its library could not be loaded: " + ex.Message);
        }
    }

    private static void Run(int threads, CancellationToken token)
    {
        const string LOG_IDENT = "CacheCompression::Run";
        if (!Paths.Initialized || !Directory.Exists(Paths.Cache) || GetVersion() != LibraryVersion)
            return;
        Stopwatch clock = Stopwatch.StartNew();
        byte[] folder = Encoding.UTF8.GetBytes(Paths.Cache);
        using CancellationTokenRegistration stop = token.Register(Stop);
        Status status = Compress(folder, (nuint)folder.Length, (nuint)threads, out Report report);
        string time = $"{clock.ElapsedMilliseconds} ms";
        switch (status)
        {
            case Status.Done:
                string saved = report.Saved > 0 ? $", saving {report.Saved / 1048576.0:0.0} of {report.Size / 1048576.0:0.0} MB" : string.Empty;
                App.Logger.WriteLine(
                    LOG_IDENT,
                    $"Compressed {report.Compressed} cache files in {time}, {report.AlreadyCompressed} were done before and {report.Busy} were in use{saved}"
                );
                break;
            case Status.Unsupported:
                App.Logger.WriteLine(LOG_IDENT, "The drive that holds the cache does not support compression");
                break;
            case Status.Stopped:
                App.Logger.WriteLine(LOG_IDENT, $"Stopped after {time}, the rest is compressed next time");
                break;
            default:
                App.Logger.WriteWarning(LOG_IDENT, "The cache could not be compressed");
                break;
        }
    }

    [LibraryImport(Library, EntryPoint = "voidcache_version")]
    private static partial uint GetVersion();

    [LibraryImport(Library, EntryPoint = "voidcache_stop")]
    private static partial void Stop();

    [LibraryImport(Library, EntryPoint = "voidcache_compress")]
    private static partial Status Compress(ReadOnlySpan<byte> folder, nuint length, nuint threads, out Report report);
}
