using System.Windows;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class AccountRow : NotifyPropertyChangedViewModel
{
    private string? _avatarUrl;
    private bool _isCurrent;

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
        set => SetProperty(ref _avatarUrl, value);
    }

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
