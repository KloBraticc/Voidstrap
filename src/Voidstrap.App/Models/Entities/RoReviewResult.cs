namespace Voidstrap.Models.Entities;

public readonly record struct RoReviewResult(bool Ok, string Error)
{
    public static RoReviewResult Success => new(true, string.Empty);

    public static RoReviewResult NeedsAccount => new(false, Strings.Ui_Session_RoReviewNeedsAccount);

    public static RoReviewResult Failed(string? reason = null) =>
        new(false, string.IsNullOrWhiteSpace(reason) ? Strings.Ui_Session_RoReviewFailed : Strings.Ui_Session_RoReviewFailed + " (" + reason.Trim() + ")");
}
