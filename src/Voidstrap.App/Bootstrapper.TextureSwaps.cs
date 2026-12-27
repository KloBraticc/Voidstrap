using Voidstrap.Integrations.TextureSwaps;
using Voidstrap.Platform.Linux;

namespace Voidstrap;

public partial class Bootstrapper
{
    // The textures from Advanced FFlags for this launch, by the path they have in Roblox. The user's own mods win over them.
    private async Task<IReadOnlyDictionary<string, string>> PrepareTextureSwapsAsync(Func<Task<RobloxFiles?>> findRoblox, CancellationToken token) =>
        FastFlagsAllowedForThisLaunch() ? await TextureSwaps.PrepareAsync(findRoblox, IsStudioLaunch, token) : TextureSwaps.Nothing;

    // Sober, Mocktail and Vinegar ask for them right before the mods are copied, so they always fit the Roblox that will run
    internal async Task<IReadOnlyList<LinuxModSource>> FindLinuxTextureSwapsAsync(CancellationToken token)
    {
        IReadOnlyDictionary<string, string> swaps = await PrepareTextureSwapsAsync(
            () => IsStudioLaunch ? Task.FromResult(RobloxFiles.FindVinegarStudio()) : RobloxFiles.FindPlayerAsync(token),
            token
        );
        return [.. swaps.Select(static swap => new LinuxModSource(swap.Key, swap.Value))];
    }

    // Makes sure the packages these files came with are in the download folder
    private async Task DownloadPackagesOfAsync(IReadOnlyCollection<string> paths)
    {
        string[] packages =
        [
            .. AppData
                .PackageDirectoryMap.Where(package =>
                    package.Value.Length > 0 && paths.Any(path => path.Replace('/', '\\').StartsWith(package.Value, StringComparison.OrdinalIgnoreCase))
                )
                .Select(static package => package.Key),
        ];
        foreach (string package in packages)
            await FetchPackageAsync(package);
    }
}
