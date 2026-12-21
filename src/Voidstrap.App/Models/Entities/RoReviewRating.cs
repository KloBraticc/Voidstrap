using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.Models.Entities;

public sealed partial class RoReviewRating : ObservableObject
{
    private bool _voting;

    private bool _awaitingServer;

    private bool _outdated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Total), nameof(Percent))]
    private int _up;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Total), nameof(Percent))]
    private int _down;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpVoted), nameof(IsDownVoted))]
    private bool? _vote;

    [ObservableProperty]
    private string _errorText = string.Empty;

    public RoReviewRating(long placeId, string? reviewId = null)
    {
        PlaceId = placeId;
        ReviewId = reviewId;
    }

    public long PlaceId { get; }

    public string? ReviewId { get; }

    public long ViewerId { get; private set; }

    public bool IsOutdated => _outdated;

    public int Total => Up + Down;

    public int Percent => Total == 0 ? 0 : (int)Math.Round(Up * 100.0 / Total);

    public bool IsUpVoted => Vote == true && IsViewer;

    public bool IsDownVoted => Vote == false && IsViewer;

    private bool IsViewer => ViewerId == RoReviewService.SessionUserId;

    private bool CanVote => ReviewId == null || RoReviewService.IsServerReviewId(ReviewId);

    public void Load(int up, int down, bool? vote, long viewerId, bool outdated = false)
    {
        if (_awaitingServer)
            return;
        Up = up;
        Down = down;
        Vote = vote;
        ViewerId = viewerId;
        _outdated = outdated;
        RefreshViewer();
    }

    public void Load(RoReviewRating source) => Load(source.Up, source.Down, source.Vote, source.ViewerId, source._outdated);

    public void RefreshViewer()
    {
        OnPropertyChanged(nameof(IsUpVoted));
        OnPropertyChanged(nameof(IsDownVoted));
    }

    [RelayCommand(AllowConcurrentExecutions = true, CanExecute = nameof(CanVote))]
    private Task VoteUpAsync() => CastAsync(true);

    [RelayCommand(AllowConcurrentExecutions = true, CanExecute = nameof(CanVote))]
    private Task VoteDownAsync() => CastAsync(false);

    private async Task CastAsync(bool up)
    {
        if (_voting)
            return;
        _voting = true;
        ErrorText = string.Empty;
        try
        {
            bool? shown = IsViewer ? Vote : null;
            RoReviewResult ready = await RoReviewService.EnsureSignedInAsync();
            if (ready.Ok && (_outdated || !IsViewer))
                ready = await LoadCurrentAsync();
            if (!ready.Ok)
            {
                ErrorText = ready.Error;
                return;
            }
            if (Vote == up && shown != up)
                return;

            (int previousUp, int previousDown, bool? previousVote) = (Up, Down, Vote);
            _awaitingServer = true;
            Toggle(up);
            RoReviewResult result = await RoReviewService.VoteAsync(PlaceId, ReviewId, up);
            if (!result.Ok)
            {
                (Up, Down, Vote) = (previousUp, previousDown, previousVote);
                ErrorText = result.Error;
            }
        }
        finally
        {
            _awaitingServer = false;
            _voting = false;
        }
    }

    private async Task<RoReviewResult> LoadCurrentAsync()
    {
        RoReviewData? data = await RoReviewService.FetchReviewsAsync(PlaceId, CancellationToken.None);
        RoReviewRating? current = ReviewId == null ? data?.Rating : data?.Reviews.Find(review => review.Id == ReviewId)?.Rating;
        if (current == null)
            return RoReviewResult.Failed();
        Load(current);
        return RoReviewResult.Success;
    }

    private void Toggle(bool up)
    {
        bool? previous = Vote;
        bool? next = previous == up ? null : up;
        Up = Math.Max(0, Up + (next == true ? 1 : 0) - (previous == true ? 1 : 0));
        Down = Math.Max(0, Down + (next == false ? 1 : 0) - (previous == false ? 1 : 0));
        Vote = next;
    }
}
