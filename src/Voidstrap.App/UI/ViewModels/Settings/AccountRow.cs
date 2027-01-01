using System.Windows;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class AccountRow : NotifyPropertyChangedViewModel
{
    private string? _avatarUrl;
    private string? _avatarPicture;
    private bool _isCurrent;

    internal const string AvatarFolder = "Avatars";

    public AccountRow(SavedAccount model)
    {
        Model = model;
    }

    public event Action<AccountRow>? NoteChanged;

    public SavedAccount Model { get; }

    public string Title => string.IsNullOrWhiteSpace(Model.DisplayName) ? Model.Username : Model.DisplayName;

    public string Handle => "@" + Model.Username;

    public string Note
    {
        get => Model.Note;
        set
        {
            string next = (value ?? "").Trim();
            if (next == Model.Note)
                return;
            Model.Note = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubText));
            NoteChanged?.Invoke(this);
        }
    }

    public string SubText =>
        Model.Expired ? Strings.Accounts_Expired
        : string.IsNullOrEmpty(Model.Note) ? Handle
        : Model.Note;

    public string? AvatarUrl
    {
        get => _avatarUrl;
        set
        {
            if (!SetProperty(ref _avatarUrl, value))
                return;
            _avatarPicture = null;
            OnPropertyChanged(nameof(AvatarPicture));
        }
    }

    public string? AvatarPicture => _avatarUrl == null ? null : _avatarPicture ??= DiskImageCache.Resolve(_avatarUrl, AvatarFolder);

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (SetProperty(ref _isCurrent, value))
                OnPropertyChanged(nameof(CurrentVisibility));
        }
    }

    public Visibility CurrentVisibility => _isCurrent ? Visibility.Visible : Visibility.Collapsed;

    public Visibility PinnedVisibility => Model.Pinned ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ExpiredVisibility => Model.Expired ? Visibility.Visible : Visibility.Collapsed;

    public string PinText => Model.Pinned ? Strings.Accounts_Unpin : Strings.Accounts_Pin;

    public string LastUsedText =>
        Model.LastUsedUtc == default
            ? Strings.Accounts_Never
            : Model.LastUsedUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public string AddedText =>
        Model.AddedUtc == default ? Strings.Accounts_Never : Model.AddedUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);

    public void Update(SavedAccount stored)
    {
        bool noteChanged = Model.Note != stored.Note;
        Model.UserId = stored.UserId;
        Model.Username = stored.Username;
        Model.DisplayName = stored.DisplayName;
        Model.Note = stored.Note;
        Model.Pinned = stored.Pinned;
        Model.Expired = stored.Expired;
        Model.Order = stored.Order;
        Model.AddedUtc = stored.AddedUtc;
        Model.LastUsedUtc = stored.LastUsedUtc;
        if (noteChanged)
            OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(Model));
        OnPropertyChanged(nameof(AddedText));
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Handle));
        OnPropertyChanged(nameof(SubText));
        OnPropertyChanged(nameof(PinnedVisibility));
        OnPropertyChanged(nameof(ExpiredVisibility));
        OnPropertyChanged(nameof(PinText));
        OnPropertyChanged(nameof(LastUsedText));
    }
}
