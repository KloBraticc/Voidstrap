namespace Voidstrap.Models.Entities;

public sealed class CommunityReview
{
    public string Id { get; set; } = string.Empty;
    public long PlaceId { get; set; }
    public string GameName { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public long AuthorId { get; set; }
    public string AvatarUrl { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public bool IsEdited { get; set; }
    public long UnixTime { get; set; }
    public int UpCount { get; set; }
    public int DownCount { get; set; }
    public long ViewerId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Vote { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, long>? Mentions { get; set; }

    public void ApplyEdit(string content, IReadOnlyDictionary<string, long>? mentions)
    {
        Content = content;
        Mentions = mentions;
        IsEdited = true;
    }
}
