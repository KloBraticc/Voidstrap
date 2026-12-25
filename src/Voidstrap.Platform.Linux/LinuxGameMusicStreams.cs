namespace Voidstrap.Platform.Linux;

public sealed record LinuxGameMusicStreams(IReadOnlyList<LinuxAudioStream> Game, IReadOnlyList<LinuxAudioStream> Music);
