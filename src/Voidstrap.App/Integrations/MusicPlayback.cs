namespace Voidstrap.Integrations;

public enum MusicCommand
{
    Previous,
    PlayPause,
    Next,
    SeekBackward,
    SeekForward,
    SeekTo,
    VolumeDown,
    VolumeUp,
    SetVolume,
    Mute,
}

public enum MusicCommandStatus
{
    Accepted,
    Pending,
    Unavailable,
    Failed,
}

public sealed record MusicFeedback(
    MusicCommand Command,
    MusicCommandStatus Status,
    double? Level = null,
    bool? Muted = null,
    TimeSpan? Position = null,
    TimeSpan? Duration = null,
    string? TrackTitle = null,
    bool AtLimit = false
);

public sealed record MusicPlaybackSnapshot(
    string Title,
    string Artist,
    byte[]? Cover,
    bool Playing,
    TimeSpan Position,
    DateTime SampledAt,
    TimeSpan Duration,
    double Volume,
    bool Muted,
    bool CanControl,
    bool CanSeek,
    bool CanGoNext,
    bool CanGoPrevious,
    bool CanSetVolume,
    bool CanToggleMute,
    long Revision,
    bool FromApp = false,
    bool IsLive = false,
    long AppGeneration = 0
)
{
    public TimeSpan PositionNow
    {
        get
        {
            TimeSpan position = Playing ? Position + (DateTime.UtcNow - SampledAt) : Position;
            if (position < TimeSpan.Zero)
                return TimeSpan.Zero;
            return Duration > TimeSpan.Zero && position > Duration ? Duration : position;
        }
    }
}

public sealed record MusicCommandResult(
    MusicCommandStatus Status,
    MusicFeedback? Feedback,
    MusicPlaybackSnapshot? Snapshot
);

public sealed record MusicQueueEntry(string Title, string Artist, string? Artwork = null);
