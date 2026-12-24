using System.Runtime.InteropServices;

namespace Voidstrap.Utility;

internal static unsafe class RobloxCacheIndex
{
    private const int OpenReadWrite = 0x00000002;

    private const int InlineLimit = 7000;

    private const int CachedAssetCategory = 10;

    private static readonly Lazy<nint> Library = new(
        () =>
            NativeLibrary.Load(
                OperatingSystem.IsWindows() ? "winsqlite3" : OperatingSystem.IsMacOS() ? "/usr/lib/libsqlite3.dylib" : "libsqlite3.so.0"
            )
    );

    private static string DatabasePath
    {
        get
        {
            string folder = Path.GetDirectoryName(RobloxAssetCache.Root)!;
            if (Platform.UsesLinuxHost)
            {
                if (LinuxRuntimeChoice.PlayerUsesMocktail && Platform.RuntimeHost is Voidstrap.Platform.Linux.LinuxPlatformHost host)
                    folder = host.MocktailRuntime.RobloxAppDataRoot;
                else if (!LinuxRuntimeChoice.PlayerUsesRosemary)
                    folder = Path.GetFullPath(Path.Combine(folder, "..", "..", "data", "sober", "appData"));
            }
            return Path.Combine(folder, "rbx-storage.db");
        }
    }

    public static void Sync(IReadOnlyCollection<string> hashes)
    {
        const string LOG_IDENT = "RobloxCacheIndex::Sync";

        string database = DatabasePath;
        if (hashes.Count == 0 || !File.Exists(database))
            return;
        try
        {
            Execute(database, hashes.Select(Statement));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The Roblox cache index could not be updated: " + ex.Message);
        }
    }

    private static string Statement(string hash)
    {
        FileInfo file = new(RobloxAssetCache.GetEntryPath(hash));
        if (!file.Exists)
            return $"DELETE FROM files WHERE id=x'{hash}';";
        string content = file.Length <= InlineLimit ? "x'" + Convert.ToHexString(File.ReadAllBytes(file.FullName)) + "'" : "NULL";
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return string.Create(
            CultureInfo.InvariantCulture,
            $"INSERT INTO files(id,content,size,hits,atime,category,score,ttl) VALUES(x'{hash}',{content},{file.Length},1,{now},{CachedAssetCategory},{now + 1},0) ON CONFLICT(id) DO UPDATE SET content=excluded.content,size=excluded.size;"
        );
    }

    private static void Execute(string database, IEnumerable<string> statements)
    {
        var open = (delegate* unmanaged[Cdecl]<byte*, nint*, int, nint, int>)NativeLibrary.GetExport(Library.Value, "sqlite3_open_v2");
        var timeout = (delegate* unmanaged[Cdecl]<nint, int, int>)NativeLibrary.GetExport(Library.Value, "sqlite3_busy_timeout");
        var execute = (delegate* unmanaged[Cdecl]<nint, byte*, nint, nint, nint, int>)NativeLibrary.GetExport(Library.Value, "sqlite3_exec");
        var close = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(Library.Value, "sqlite3_close_v2");

        nint handle = 0;
        try
        {
            fixed (byte* path = Encoding.UTF8.GetBytes(database + "\0"))
            {
                nint opened = 0;
                int result = open(path, &opened, OpenReadWrite, 0);
                handle = opened;
                Check(result);
            }
            Check(timeout(handle, 3000));
            Run("BEGIN IMMEDIATE;");
            try
            {
                foreach (string statement in statements)
                    Run(statement);
                Run("COMMIT;");
            }
            catch
            {
                fixed (byte* rollback = "ROLLBACK;\0"u8)
                    execute(handle, rollback, 0, 0, 0);
                throw;
            }
        }
        finally
        {
            if (handle != 0)
                close(handle);
        }

        void Run(string sql)
        {
            fixed (byte* text = Encoding.UTF8.GetBytes(sql + "\0"))
                Check(execute(handle, text, 0, 0, 0));
        }

        static void Check(int result)
        {
            if (result != 0)
                throw new IOException("SQLite error " + result.ToString(CultureInfo.InvariantCulture));
        }
    }
}
