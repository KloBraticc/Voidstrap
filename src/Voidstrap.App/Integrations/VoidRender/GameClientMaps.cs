using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace Voidstrap.Integrations.VoidRender;

internal sealed record GameClientMap(string Id, string ResourceName);

internal static class GameClientMaps
{
    public static IReadOnlyList<GameClientMap> All { get; } =
        new GameClientMap[] { new("default", "Voidstrap.Resources.GameClientMap.rbxl.gz") };

    public static GameClientMap Default => All[0];

    private static readonly SemaphoreSlim ExtractGate = new(1, 1);

    public static async Task<string?> ExtractAsync(GameClientMap map, CancellationToken token)
    {
        const string LOG_IDENT = "GameClientMaps::ExtractAsync";
        await ExtractGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string hash;
            using (Stream? probe = assembly.GetManifestResourceStream(map.ResourceName))
            {
                if (probe == null)
                {
                    App.Logger.WriteLine(LOG_IDENT, "The map resource " + map.ResourceName + " is missing");
                    return null;
                }
                hash = Convert.ToHexString(await SHA256.HashDataAsync(probe, token).ConfigureAwait(false))[..12];
            }
            string directory = Path.Combine(Paths.Cache, "GameClient", "Maps");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, map.Id + "-" + hash + ".rbxl");
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return path;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (Stream source = assembly.GetManifestResourceStream(map.ResourceName)!)
            await using (GZipStream place = new(source, CompressionMode.Decompress))
            await using (FileStream target = File.Create(temp))
                await place.CopyToAsync(target, token).ConfigureAwait(false);
            File.Move(temp, path, true);
            foreach (string stale in Directory.EnumerateFiles(directory, map.Id + "-*.rbxl"))
            {
                if (!string.Equals(stale, path, StringComparison.OrdinalIgnoreCase))
                    TryDelete(stale);
            }
            App.Logger.WriteLine(LOG_IDENT, "Extracted the map " + map.Id);
            return path;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return null;
        }
        finally
        {
            ExtractGate.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
