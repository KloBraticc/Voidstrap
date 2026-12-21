namespace Voidstrap.Models;

public sealed record GameFriendRecord
{
    public int Probed { get; init; }

    public DateTime ProbedAt { get; init; }

    public DateTime DetailedAt { get; init; }

    public IReadOnlyDictionary<long, DateTime> Awarded { get; init; } = new Dictionary<long, DateTime>();

    [JsonIgnore]
    public bool Detailed => DetailedAt != DateTime.MinValue;
}
