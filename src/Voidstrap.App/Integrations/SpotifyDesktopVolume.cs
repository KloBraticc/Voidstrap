#if !CROSSPLAT
using Voidstrap.Integrations.MusicDucking;

namespace Voidstrap.Integrations;

internal static class SpotifyDesktopVolume
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(3);

    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly WindowsMusicDuckingAudio Audio = new();

    private static DateTime _refreshedAt;

    public static async Task<(double Volume, bool Muted)?> ReadAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (MusicStream stream in await FindStreamsAsync().ConfigureAwait(false))
            {
                if (await Audio.ReadVolumeAsync(stream, CancellationToken.None).ConfigureAwait(false) is float volume)
                    return (MusicDucker.NormalVolume(stream.Source) ?? volume, Audio.ReadMuted(stream));
            }
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static Task<bool> SetVolumeAsync(double volume) =>
        ApplyAsync(stream => Audio.WriteVolumeAsync(stream, (float)volume, CancellationToken.None));

    public static Task<bool> SetMutedAsync(bool muted) =>
        ApplyAsync(stream => Task.FromResult(Audio.WriteMuted(stream, muted)));

    private static async Task<bool> ApplyAsync(Func<MusicStream, Task<bool>> change)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            bool applied = false;
            foreach (MusicStream stream in await FindStreamsAsync().ConfigureAwait(false))
                applied |= await change(stream).ConfigureAwait(false);
            return applied;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<List<MusicStream>> FindStreamsAsync()
    {
        if (DateTime.UtcNow - _refreshedAt >= RefreshEvery)
        {
            await Audio.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            _refreshedAt = DateTime.UtcNow;
        }
        return [.. Audio.Music.Where(static stream => stream.Source == App.SpotifyAppName)];
    }
}
#endif
