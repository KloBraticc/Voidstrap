namespace Voidstrap.Integrations.MusicDucking;

internal interface IMusicDuckingAudio : IDisposable
{
    bool GamePresent { get; }

    IReadOnlyList<MusicStream> Music { get; }

    Task RefreshAsync(CancellationToken token);

    float TakeGamePeak();

    Task<float?> ReadVolumeAsync(MusicStream stream, CancellationToken token);

    Task<bool> WriteVolumeAsync(MusicStream stream, float volume, CancellationToken token);
}
