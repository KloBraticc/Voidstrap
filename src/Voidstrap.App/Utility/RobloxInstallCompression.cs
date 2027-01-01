using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Voidstrap.AppData;

namespace Voidstrap.Utility;

internal static partial class RobloxInstallCompression
{
    private const uint FSCTL_SET_EXTERNAL_BACKING = 0x9030C;

    private const uint FSCTL_GET_EXTERNAL_BACKING = 0x90310;

    private const uint FSCTL_DELETE_EXTERNAL_BACKING = 0x90314;

    private const uint INVALID_FILE_SIZE = 0xFFFFFFFF;

    private const int ERROR_INVALID_FUNCTION = 1;

    private const int ERROR_NOT_SUPPORTED = 50;

    private const int ERROR_OBJECT_NOT_EXTERNALLY_BACKED = 342;

    private const int ERROR_COMPRESSION_NOT_BENEFICIAL = 344;

    private const int SmallestUsefulFile = 4096;

    private static readonly uint[] Xpress16KBacking = [1, 2, 1, 3, 0];

    private static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = Environment.ProcessorCount };

    public static bool Supported => Platform.IsWindows;

    public static IEnumerable<IAppData> Installs()
    {
        yield return new RobloxPlayerData(false);
        if (Platform.IsWindows)
            yield return new RobloxPlayerData(true);
        yield return new RobloxStudioData();
    }

    public static bool SetAll(bool compress)
    {
        List<IAppData> installed = Installs().Where(static data => File.Exists(data.ExecutablePath)).ToList();
        int changed = installed.Count(data => Set(data, compress));
        return changed > 0 || installed.Count == 0;
    }

    public static bool Set(IAppData data, bool compress)
    {
        const string LOG_IDENT = "RobloxInstallCompression::Set";

        string executable = data.ExecutablePath;
        if (!Supported || !File.Exists(executable))
            return false;
        try
        {
            Stopwatch clock = Stopwatch.StartNew();
            int skipped = 0;
            bool supported = true;
            Parallel.ForEach(
                Directory
                    .EnumerateFiles(data.Directory, "*", SearchOption.AllDirectories)
                    .Where(file => !string.Equals(file, executable, StringComparison.OrdinalIgnoreCase)),
                Workers,
                (file, loop) =>
                {
                    int code = SetFile(file, compress);
                    if (code is ERROR_INVALID_FUNCTION or ERROR_NOT_SUPPORTED)
                    {
                        Volatile.Write(ref supported, false);
                        loop.Stop();
                    }
                    else if (code != 0)
                        Interlocked.Increment(ref skipped);
                }
            );
            if (!supported)
            {
                App.Logger.WriteWarning(LOG_IDENT, $"The drive that holds {data.ProductName} does not support compression");
                return false;
            }
            if (SetFile(executable, compress) != 0)
                skipped++;
            App.Logger.WriteLine(
                LOG_IDENT,
                $"{(compress ? "Compressed" : "Decompressed")} {data.ProductName} in {clock.ElapsedMilliseconds} ms, {skipped} files left as they were"
            );
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Could not finish {data.ProductName}: {ex.Message}");
            return true;
        }
    }

    public static void CompressBeforeLaunch(IAppData data)
    {
        if (Supported && App.Settings.Prop.CompressRobloxInstalls && File.Exists(data.ExecutablePath) && !IsCompressed(data.ExecutablePath))
            Set(data, true);
    }

    public static long SavedBytes()
    {
        const string LOG_IDENT = "RobloxInstallCompression::SavedBytes";

        if (!Supported)
            return 0;
        try
        {
            return Installs()
                .Where(static data => File.Exists(data.ExecutablePath))
                .SelectMany(static data => new DirectoryInfo(data.Directory).EnumerateFiles("*", SearchOption.AllDirectories))
                .Sum(static file => Math.Max(0, file.Length - SizeOnDisk(file)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Could not measure the installs: " + ex.Message);
            return 0;
        }
    }

    public static long SizeOnDisk(FileInfo file)
    {
        if (!Supported)
            return file.Length;
        uint low = GetCompressedFileSize(file.FullName, out uint high);
        return low == INVALID_FILE_SIZE && Marshal.GetLastPInvokeError() != 0 ? file.Length : ((long)high << 32) | low;
    }

    private static bool IsCompressed(string path)
    {
        try
        {
            using SafeFileHandle file = Open(path);
            return IsCompressed(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsCompressed(SafeFileHandle file)
    {
        Span<uint> backing = stackalloc uint[Xpress16KBacking.Length];
        return DeviceIoControl(file, FSCTL_GET_EXTERNAL_BACKING, default, 0, backing, backing.Length * sizeof(uint), out _, IntPtr.Zero);
    }

    private static int SetFile(string path, bool compress)
    {
        const string LOG_IDENT = "RobloxInstallCompression::SetFile";

        try
        {
            using SafeFileHandle file = Open(path);
            if (compress && RandomAccess.GetLength(file) <= SmallestUsefulFile)
                return ERROR_COMPRESSION_NOT_BENEFICIAL;
            if (compress && IsCompressed(file))
                return 0;
            bool done = compress
                ? DeviceIoControl(file, FSCTL_SET_EXTERNAL_BACKING, Xpress16KBacking, Xpress16KBacking.Length * sizeof(uint), default, 0, out _, IntPtr.Zero)
                : DeviceIoControl(file, FSCTL_DELETE_EXTERNAL_BACKING, default, 0, default, 0, out _, IntPtr.Zero);
            int code = done ? 0 : Marshal.GetLastPInvokeError();
            if (code is not (0 or ERROR_COMPRESSION_NOT_BENEFICIAL or ERROR_OBJECT_NOT_EXTERNALLY_BACKED))
                App.Logger.WriteWarning(LOG_IDENT, $"Skipped {Path.GetFileName(path)}: {new Win32Exception(code).Message}");
            return code;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, $"Skipped {Path.GetFileName(path)}: {ex.Message}");
            return ex.HResult;
        }
    }

    private static SafeFileHandle Open(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        ReadOnlySpan<uint> input,
        int inputSize,
        Span<uint> output,
        int outputSize,
        out int returned,
        IntPtr overlapped
    );

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetCompressedFileSize(string path, out uint high);
}
