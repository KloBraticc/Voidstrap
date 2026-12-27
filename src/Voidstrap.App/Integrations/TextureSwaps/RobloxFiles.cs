using System.IO.Compression;
using Voidstrap.AppData;
using Voidstrap.Platform.Linux;
using Voidstrap.Utility;

namespace Voidstrap.Integrations.TextureSwaps;

// The files of an installed Roblox the way Roblox ships them, no matter which mods have replaced them since. Paths use / and
// are the ones of the Windows version on every platform.
internal abstract class RobloxFiles(string version)
{
    // Changes with every update of Roblox
    public string Version { get; } = version;

    public abstract IReadOnlyList<string> List(string folder);

    // Files whose original can't be found are left out
    public abstract Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyCollection<string> paths, CancellationToken token);

    // The player that would be launched right now, for the previews on the settings page. Null until Roblox is installed.
    public static async Task<RobloxFiles?> FindPlayerAsync(CancellationToken token)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && !LinuxRuntimeChoice.PlayerUsesRosemary)
            return await Bootstrapper.CreateLinuxAssetIndexProvider().LoadAsync(token).ConfigureAwait(false) is { Succeeded: true, Value: { } package }
                ? new AndroidRobloxFiles(package)
                : null;
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            string? bundle = Voidstrap.Utility.Platform.UsesLinuxHost ? LinuxRosemary.ApplicationPath(RosemaryApplication.Player) : MacRobloxBundle.Find();
            return bundle != null && Directory.Exists(bundle) ? FromMacBundle(bundle) : null;
        }
        RobloxPlayerData player = new();
        return CommonAppData.IsVersionGuidValid(player.State.VersionGuid) && Directory.Exists(player.Directory)
            ? new WindowsRobloxFiles(player.Directory, player.State.VersionGuid, player, player.State.ModManifest)
            : null;
    }

    public static RobloxFiles FromMacBundle(string bundle)
    {
        string resources = Path.Combine(bundle, "Contents", "Resources");
        return new FolderRobloxFiles(resources, MacRobloxBundle.ReadVersion(bundle) ?? "unknown", path => MacModSync.FindOriginal(resources, path));
    }

    // Roblox Studio in Vinegar, null until it is installed. The replaced files are kept next to the new ones.
    public static RobloxFiles? FindVinegarStudio()
    {
        string? newest = LinuxRuntimeConfigurationPaths
            .CreateDefault(Paths.Mods)
            .VinegarVersionsDirectories.Where(Directory.Exists)
            .SelectMany(Directory.EnumerateDirectories)
            .Where(static folder => File.Exists(Path.Combine(folder, "RobloxStudioBeta.exe")))
            .MaxBy(Directory.GetLastWriteTimeUtc);
        return newest == null
            ? null
            : new FolderRobloxFiles(newest, Path.GetFileName(newest), path => Path.Combine(newest, path) + LinuxRuntimeConfiguration.VinegarBackupSuffix);
    }
}

// A Roblox that lies unpacked in a folder, where something else keeps a copy of every file a mod replaces
internal sealed class FolderRobloxFiles(string root, string version, Func<string, string?> findOriginal) : RobloxFiles(version)
{
    public override IReadOnlyList<string> List(string folder) => ListFolder(root, folder);

    public override async Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyCollection<string> paths, CancellationToken token)
    {
        Dictionary<string, byte[]> files = [];
        foreach (string path in paths)
        {
            string? file = new[] { findOriginal(path), Path.Combine(root, path) }.FirstOrDefault(File.Exists);
            if (file != null)
                files[path] = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
        }
        return files;
    }

    internal static List<string> ListFolder(string root, string folder)
    {
        string path = Path.Combine(root, folder.Replace('/', Path.DirectorySeparatorChar));
        return Directory.Exists(path)
            ?
            [
                .. Directory
                    .EnumerateFiles(path)
                    .Select(file => folder + "/" + Path.GetFileName(file))
                    .Where(static file => !file.EndsWith(LinuxRuntimeConfiguration.VinegarBackupSuffix, StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal),
            ]
            : [];
    }
}

// The Android version, which Sober and Mocktail run. Mods never touch its package.
internal sealed class AndroidRobloxFiles(SoberApkAssetIndex package) : RobloxFiles(package.PackageSha256)
{
    public override IReadOnlyList<string> List(string folder) => package.List(folder);

    public override Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyCollection<string> paths, CancellationToken token) => package.ReadAsync(paths, token);
}

// On Windows mods replace the files of Roblox for good. So a copy of each original is kept before that happens, and one that
// was replaced earlier comes out of the package Roblox was installed from.
internal sealed class WindowsRobloxFiles(
    string root,
    string version,
    IAppData data,
    IEnumerable<string> replaced,
    Func<IReadOnlyCollection<string>, Task>? downloadPackages = null
) : RobloxFiles(version)
{
    private readonly HashSet<string> _replaced = new(replaced.Select(static path => path.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase);

    private string OriginalsRoot => Path.Combine(TextureSwaps.Root, "Originals", data.BinaryType);

    private string Originals => Path.Combine(OriginalsRoot, Version);

    public override IReadOnlyList<string> List(string folder) => FolderRobloxFiles.ListFolder(root, folder);

    public override async Task<Dictionary<string, byte[]>> ReadAsync(IReadOnlyCollection<string> paths, CancellationToken token)
    {
        Dictionary<string, byte[]> files = [];
        List<string> missing = [];
        foreach (string path in paths)
        {
            string kept = Path.Combine(Originals, path);
            string installed = Path.Combine(root, path);
            if (File.Exists(kept))
                files[path] = await File.ReadAllBytesAsync(kept, token).ConfigureAwait(false);
            else if (!_replaced.Contains(path) && File.Exists(installed))
                Keep(path, files[path] = await File.ReadAllBytesAsync(installed, token).ConfigureAwait(false));
            else
                missing.Add(path);
        }
        if (missing.Count == 0)
            return files;
        if (downloadPackages != null)
            await downloadPackages(missing).ConfigureAwait(false);
        Dictionary<string, ZipArchive?> archives = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string path in missing)
                if (ModGenerator.ReadPackagedOriginal(data, path, archives) is { } original)
                    Keep(path, files[path] = original);
        }
        finally
        {
            foreach (ZipArchive? archive in archives.Values)
                archive?.Dispose();
        }
        return files;
    }

    // Only the installed version is kept, an update brings new files anyway
    private void Keep(string path, byte[] original)
    {
        if (!Directory.Exists(Originals) && Directory.Exists(OriginalsRoot))
            Directory.Delete(OriginalsRoot, true);
        string kept = Path.Combine(Originals, path);
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        string staging = kept + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(staging, original);
        File.Move(staging, kept, true);
    }
}
