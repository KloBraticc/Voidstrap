namespace Voidstrap.Utility;

internal static class SkyboxMod
{
    private static string TargetFolder => Path.Combine(Paths.Mods, ModAutoFixer.SkyFolder);

    private static string HashesPath => Path.Combine(Paths.Data, "SkyboxFaces.json");

    private static string OriginalsFolder => Path.Combine(Paths.Data, "SkyboxOriginals");

    private static string AppliedPath => Path.Combine(Paths.Data, "SkyboxApplied.txt");

    public static bool IsActive =>
        App.Settings.Prop.SkyBoxDataSending
        && File.Exists(HashesPath)
        && App.SkyboxFileNames.All(face => File.Exists(Path.Combine(TargetFolder, face)));

    public static bool IsFace(string relative)
    {
        string normalized = relative.Replace('\\', '/');
        string folder = ModAutoFixer.SkyFolder.Replace('\\', '/');
        return normalized.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)
            && App.SkyboxFileNames.Contains(normalized[(folder.Length + 1)..], StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsSkyReplaced()
    {
        return App.SkyboxFileNames.Any(face => File.Exists(Path.Combine(TargetFolder, face)))
            || ManagedModStore.ScanEnabledFiles().Files.Any(file => IsFace(file.Relative));
    }

    public static bool IsApplied(string packFolder) =>
        File.Exists(AppliedPath) && File.ReadAllText(AppliedPath) == DescribeApplied(packFolder);

    public static void Apply(string packFolder)
    {
        ModsFolder.Gate.Wait();
        try
        {
            if (IsApplied(packFolder))
                return;
            Dictionary<string, byte[]> faces = App.SkyboxFileNames.ToDictionary(face => face, face => ReadFace(Path.Combine(packFolder, face)));
            HashSet<string> owned = LoadOwnedHashes();
            HashSet<string> known = new(owned, StringComparer.OrdinalIgnoreCase);
            known.UnionWith(faces.Values.Select(Hash));
            JsonFile.SerializeAtomic(HashesPath, known.Order(StringComparer.Ordinal).ToArray(), JsonOptions.Compact, createBackup: false);
            Directory.CreateDirectory(TargetFolder);
            foreach ((string face, byte[] bytes) in faces)
            {
                string target = Path.Combine(TargetFolder, face);
                if (File.Exists(target))
                {
                    string current = Hash(File.ReadAllBytes(target));
                    if (current == Hash(bytes))
                        continue;
                    File.SetAttributes(target, FileAttributes.Normal);
                    if (!owned.Contains(current))
                    {
                        Directory.CreateDirectory(OriginalsFolder);
                        File.Move(target, Path.Combine(OriginalsFolder, face), overwrite: true);
                    }
                }
                string temporary = target + ".tmp";
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, target, overwrite: true);
            }
            File.WriteAllText(AppliedPath, DescribeApplied(packFolder));
        }
        finally
        {
            ModsFolder.Gate.Release();
        }
    }

    public static void Remove()
    {
        ModsFolder.Gate.Wait();
        try
        {
            if (!Directory.Exists(TargetFolder) && !Directory.Exists(OriginalsFolder))
                return;
            HashSet<string> owned = LoadOwnedHashes();
            foreach (string face in App.SkyboxFileNames)
            {
                string target = Path.Combine(TargetFolder, face);
                if (File.Exists(target) && owned.Contains(Hash(File.ReadAllBytes(target))))
                {
                    File.SetAttributes(target, FileAttributes.Normal);
                    File.Delete(target);
                }
                string original = Path.Combine(OriginalsFolder, face);
                if (File.Exists(original) && !File.Exists(target))
                {
                    Directory.CreateDirectory(TargetFolder);
                    File.Move(original, target);
                }
            }
            DeleteWhenEmpty(OriginalsFolder);
            DeleteWhenEmpty(TargetFolder);
        }
        finally
        {
            ModsFolder.Gate.Release();
        }
    }

    private static HashSet<string> LoadOwnedHashes()
    {
        const string LOG_IDENT = "SkyboxMod::LoadOwnedHashes";

        if (File.Exists(HashesPath))
        {
            try
            {
                return new HashSet<string>(JsonFile.Deserialize<string[]>(HashesPath), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The list of applied skybox files is unreadable and was rebuilt: " + ex.Message);
            }
        }
        HashSet<string> hashes = new(StringComparer.OrdinalIgnoreCase);
        List<string> packs = [SkyboxImageConverter.CustomPackDirectory];
        if (Directory.Exists(Paths.SkyboxPack))
            packs.AddRange(Directory.EnumerateDirectories(Paths.SkyboxPack));
        foreach (string file in packs.SelectMany(pack => App.SkyboxFileNames.Select(face => Path.Combine(pack, face))).Where(File.Exists))
        {
            try
            {
                hashes.Add(Hash(File.ReadAllBytes(file)));
                hashes.Add(Hash(ReadFace(file)));
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "A saved skybox face could not be read: " + ex.Message);
            }
        }
        return hashes;
    }

    private static string? DescribeApplied(string packFolder)
    {
        StringBuilder description = new();
        foreach (
            string path in App.SkyboxFileNames
                .SelectMany(face => new[] { Path.Combine(packFolder, face), Path.Combine(TargetFolder, face) })
                .Prepend(HashesPath)
        )
        {
            FileInfo file = new(path);
            if (!file.Exists)
                return null;
            description.Append(CultureInfo.InvariantCulture, $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{file.CreationTimeUtc.Ticks}\n");
        }
        return description.ToString();
    }

    private static byte[] ReadFace(string path)
    {
        return ModAutoFixer.NeedsSkyConversion(path) ? Raster.Load(path).EncodePng() : File.ReadAllBytes(path);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(App.ComputeSha256(bytes));

    private static void DeleteWhenEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }
}
