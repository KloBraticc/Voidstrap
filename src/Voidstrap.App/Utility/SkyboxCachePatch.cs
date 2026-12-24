namespace Voidstrap.Utility;

internal static class SkyboxCachePatch
{
    private const string ResourceName = "SkyboxPatch.bin";

    private const int MaxHeaderBytes = 4096;

    private static readonly (string Hash, int Length, string Sha256)[] DefaultFaces =
    [
        ("16cc540aff3319742f644a08bb82b3ab", 417415, "319C7B1F9130B4549302AB5093C2D9C25D30D20AAB2FBA538B1037D774E4EAB9"),
        ("62f2515c03e8a94546ef33dfc7ea5c28", 567323, "7B2372752355C1147FA4BD57A5B32D20280C3FA32EBEBF89FEEA5DA2C2984961"),
        ("3b2882a19b6fd8b12c29230467f42aec", 195294, "66ACFAA06492E429EF4EDF9C6D017E0CBE9E7AD0B123B730EABFA51520C5359E"),
    ];

    private static readonly string[] RetiredHashes =
    [
        "a564ec8aeef3614e788d02f0090089d8",
        "7328622d2d509b95dd4dd2c721d1ca8b",
        "a50f6563c50ca4d5dcb255ee5cfab097",
        "6c94b9385e52d221f0538aadaceead2d",
        "9244e00ff9fd6cee0bb40a262bb35d31",
        "78cb2e93aee0cdbd79b15a866bc93a54",
    ];

    private static readonly Lazy<byte[]> Patch = new(() => Resource.Get(ResourceName));

    private static string BackupFolder => Path.Combine(Paths.Data, "SkyboxCache");

    public static void Update(bool active)
    {
        const string LOG_IDENT = "SkyboxCachePatch::Update";

        try
        {
            RemovePatches(RetiredHashes);
            if (active)
                Install();
            else
                Restore();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The default sky could not be " + (active ? "replaced: " : "restored: ") + ex.Message);
        }
    }

    public static void Reapply()
    {
        if (RobloxAssetCache.HasBackups(BackupFolder))
            RobloxAssetCache.Reapply(BackupFolder);
    }

    private static void Install()
    {
        HashSet<string> hashes = [.. DefaultFaces.Select(face => face.Hash)];
        hashes.UnionWith(RobloxAssetCache.InstalledHashes(BackupFolder));
        hashes.UnionWith(FindDefaultFaces());
        if (RobloxAssetCache.InstalledHashes(BackupFolder).Count() == hashes.Count && hashes.All(IsPatched))
        {
            RobloxCacheIndex.Sync(hashes);
            return;
        }
        RemovePatches(hashes.Where(hash => !File.Exists(Path.Combine(BackupFolder, hash + ".lock"))));
        Directory.CreateDirectory(BackupFolder);
        string source = Path.Combine(BackupFolder, "Patch");
        File.WriteAllBytes(source, Patch.Value);
        RobloxAssetCache.Install([.. hashes.Select(hash => new AssetCacheEntry(hash, source))], BackupFolder);
    }

    private static void Restore()
    {
        if (!Directory.Exists(BackupFolder))
            return;
        string[] hashes = [.. RobloxAssetCache.InstalledHashes(BackupFolder)];
        RobloxAssetCache.Restore(BackupFolder);
        if (!hashes.Any(IsPatched))
            Directory.Delete(BackupFolder, recursive: true);
    }

    private static IEnumerable<string> FindDefaultFaces()
    {
        DirectoryInfo root = new(RobloxAssetCache.Root);
        if (!root.Exists)
            yield break;
        foreach (FileInfo file in root.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (!RobloxAssetCache.IsValidHash(file.Name))
                continue;
            foreach ((_, int length, string sha256) in DefaultFaces)
            {
                long header = file.Length - length;
                if (header is >= RobloxAssetCache.HeaderBytes and <= MaxHeaderBytes && HasPayload(file.FullName, (int)header, sha256))
                    yield return file.Name;
            }
        }
    }

    private static bool HasPayload(string path, int header, string sha256)
    {
        return Convert.ToHexString(App.ComputeSha256(File.ReadAllBytes(path)[header..])).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPatched(string hash)
    {
        FileInfo file = new(RobloxAssetCache.GetEntryPath(hash));
        return file.Exists && file.Length == Patch.Value.Length && File.ReadAllBytes(file.FullName).AsSpan().SequenceEqual(Patch.Value);
    }

    private static void RemovePatches(IEnumerable<string> hashes)
    {
        foreach (string hash in hashes.Where(IsPatched))
        {
            string path = RobloxAssetCache.GetEntryPath(hash);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
