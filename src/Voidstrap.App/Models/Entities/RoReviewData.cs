namespace Voidstrap.Models.Entities;

public sealed class RoReviewData
{
    public required RoReviewRating Rating { get; init; }

    public required List<RoReviewEntry> Reviews { get; init; }

    public long Revision { get; init; }

    public long? SessionGeneration { get; init; }

    public long PlaceId => Rating.PlaceId;
}
