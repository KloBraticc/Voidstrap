using Voidstrap.Integrations;

namespace Voidstrap.Models.Entities;

public sealed class CommunityCard
{
    public CommunityCard(CommunityGame game, CommunityReview review)
    {
        Game = game;
        Review = review;
    }

    public CommunityGame Game { get; }

    public CommunityReview Review { get; private set; }

    public RoReviewEntry? ShownEntry { get; private set; }

    public RoReviewEntry Entry => ShownEntry ??= CreateEntry();

    public void Update(CommunityReview review)
    {
        Review = review;
        ShownEntry?.Merge(CreateEntry());
    }

    public void ApplyEdit(string content, IReadOnlyDictionary<string, long>? mentions)
    {
        Review.ApplyEdit(content, mentions);
        ShownEntry?.ApplyEdit(content, mentions);
    }

    private RoReviewEntry CreateEntry()
    {
        RoReviewEntry entry = new(Review.PlaceId, Review.Id, Review.AuthorId)
        {
            AuthorName = Review.AuthorName,
            AvatarUrl = string.IsNullOrEmpty(Review.AvatarUrl) ? null : Review.AvatarUrl,
            Content = Review.Content,
            Mentions = Review.Mentions,
            IsEdited = Review.IsEdited,
            UnixTime = Review.UnixTime,
        };
        entry.Rating.Load(Review.UpCount, Review.DownCount, Review.Vote, Review.ViewerId, true);
        entry.SetViewer(RoReviewService.SessionUserId);
        return entry;
    }
}

public sealed record CommunityRow(bool IsWide, CommunityCard First, CommunityCard? Second);
