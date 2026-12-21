using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Integrations;

namespace Voidstrap.Models.Entities;

public sealed partial class RoReviewEntry : ObservableObject
{
    [ObservableProperty]
    private string _authorName = string.Empty;

    [ObservableProperty]
    private string? _avatarUrl;

    [ObservableProperty]
    private string _content = string.Empty;

    [ObservableProperty]
    private bool _isEdited;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeText), nameof(TimeDetail))]
    private long _unixTime;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private bool _isMine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(CanModify))]
    private bool _isEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(CanModify))]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand), nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditLengthText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private string _editText = string.Empty;

    [ObservableProperty]
    private string _errorText = string.Empty;

    public RoReviewEntry(long placeId, string id, long authorId)
    {
        PlaceId = placeId;
        Id = id;
        AuthorId = authorId;
        Rating = new RoReviewRating(placeId, id);
    }

    public long PlaceId { get; }

    public string Id { get; }

    public long AuthorId { get; }

    public RoReviewRating Rating { get; }

    public IReadOnlyDictionary<string, long>? Mentions { get; set; }

    public bool IsActive => IsEditing || IsConfirmingDelete;

    public bool CanModify => IsMine && !IsActive && RoReviewService.IsServerReviewId(Id);

    public string EditLengthText => RoReviewService.FormatLength(EditText);

    public string TimeDetail => UnixTime <= 0 ? string.Empty : LocalTime.ToString("f", Locale.CurrentCulture);

    public string TimeText
    {
        get
        {
            if (UnixTime <= 0)
                return string.Empty;
            DateTimeOffset time = LocalTime;
            DateTimeOffset now = DateTimeOffset.Now;
            TimeSpan age = now - time;
            if (age.TotalMinutes < 2)
                return Strings.Ui_Session_JustNow;
            if (age.TotalHours < 2)
                return string.Format(Locale.CurrentCulture, Strings.Ui_Session_MinutesAgo, (int)age.TotalMinutes);
            if (age.TotalDays < 1)
                return string.Format(Locale.CurrentCulture, Strings.Ui_Session_HoursAgo, (int)age.TotalHours);
            int days = (now.Date - time.Date).Days;
            if (days < 2)
                return Strings.Library_Yesterday;
            return days < 7 ? string.Format(Locale.CurrentCulture, Strings.Stats_Ring_DaysAgo, days) : time.ToString("d", Locale.CurrentCulture);
        }
    }

    private DateTimeOffset LocalTime => DateTimeOffset.FromUnixTimeSeconds(UnixTime).ToLocalTime();

    private bool IsIdle => !IsBusy;

    private bool CanSave => !IsBusy && RoReviewService.IsValidReviewContent(EditText);

    public RoReviewEntry Clone()
    {
        RoReviewEntry copy = new(PlaceId, Id, AuthorId);
        copy.Merge(this);
        return copy;
    }

    public void Merge(RoReviewEntry updated)
    {
        AuthorName = updated.AuthorName;
        if (!string.IsNullOrEmpty(updated.AvatarUrl))
            AvatarUrl = updated.AvatarUrl;
        Content = updated.Content;
        Mentions = updated.Mentions;
        IsEdited = updated.IsEdited;
        UnixTime = updated.UnixTime;
        IsMine = updated.IsMine;
        Rating.Load(updated.Rating);
        RefreshTime();
    }

    public void ApplyEdit(string content, IReadOnlyDictionary<string, long>? mentions)
    {
        Content = content;
        Mentions = mentions;
        IsEdited = true;
    }

    public void SetViewer(long userId)
    {
        IsMine = userId > 0 && userId == AuthorId;
        Rating.RefreshViewer();
        if (userId > 0 && !IsMine && IsActive && !IsBusy)
            Cancel();
    }

    public void RefreshTime()
    {
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(TimeDetail));
    }

    public void ClearErrors()
    {
        ErrorText = string.Empty;
        Rating.ErrorText = string.Empty;
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        ClearErrors();
        if (Rating.IsOutdated)
        {
            RoReviewData? data = await RoReviewService.FetchReviewsAsync(PlaceId, CancellationToken.None);
            if (data?.Reviews.Find(review => review.Id == Id) is not { } current)
            {
                ErrorText = RoReviewResult.Failed().Error;
                return;
            }
            Merge(current);
            if (!CanModify)
                return;
        }
        EditText = Content;
        IsEditing = true;
    }

    [RelayCommand]
    private void AskDelete()
    {
        ClearErrors();
        IsConfirmingDelete = true;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Cancel()
    {
        ErrorText = string.Empty;
        IsEditing = false;
        IsConfirmingDelete = false;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        string content = RoReviewService.NormalizeReviewContent(EditText);
        if (string.Equals(content, Content, StringComparison.Ordinal))
        {
            Cancel();
            return;
        }
        ErrorText = string.Empty;
        IsBusy = true;
        RoReviewResult result = await RoReviewService.EditReviewAsync(this, content);
        IsBusy = false;
        if (!result.Ok)
        {
            ErrorText = result.Error;
            return;
        }
        ApplyEdit(content, Mentions);
        IsEditing = false;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task DeleteAsync()
    {
        ErrorText = string.Empty;
        IsBusy = true;
        RoReviewResult result = await RoReviewService.DeleteReviewAsync(this);
        if (result.Ok)
            return;
        IsBusy = false;
        IsConfirmingDelete = false;
        ErrorText = result.Error;
    }
}
