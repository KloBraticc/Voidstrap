using Voidstrap.Utility;

namespace Voidstrap.Integrations.TextureSwaps;

// The textures of a swap as Roblox ships them and as they are with the current settings
internal sealed record SwapPreview(IReadOnlyDictionary<string, byte[]> Originals, IReadOnlyList<Raster> Before, IReadOnlyList<Raster> After)
{
    // The files of Roblox are only read once, the next previews take them from the last one. Null if there is no Roblox yet.
    public static async Task<SwapPreview?> MakeAsync(TextureSwap swap, AppSettings settings, SwapPreview? last, CancellationToken token)
    {
        if (last == null)
        {
            if (
                await RobloxFiles.FindPlayerAsync(token).ConfigureAwait(false) is not { } roblox
                || await swap.ReadOriginalsAsync(roblox, token).ConfigureAwait(false) is not { } originals
            )
                return null;
            last = new SwapPreview(originals, swap.Preview(originals), []);
        }
        token.ThrowIfCancellationRequested();
        Dictionary<string, byte[]> made = swap.Build(last.Originals, settings, token);
        return last with { After = made.Count > 0 ? swap.Preview(made) : last.Before };
    }
}
