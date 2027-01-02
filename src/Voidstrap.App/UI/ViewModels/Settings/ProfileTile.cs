using System.Windows;
using System.Windows.Media;
using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class ProfileTile : NotifyPropertyChangedViewModel
{
    private readonly Func<string>? _detail;

    private string? _imageUrl;

    private WornPrice? _price;

    private bool _offSale;

    private FriendEntry? _person;

    public ProfileTile(long id, string name, Func<string>? detail = null)
    {
        Id = id;
        Name = name;
        _detail = detail;
    }

    public long Id { get; }

    public string Name { get; }

    public long PlaceId { get; init; }

    public bool Verified { get; init; }

    public Visibility VerifiedVisibility => Verified ? Visibility.Visible : Visibility.Collapsed;

    public string Detail => _detail?.Invoke() ?? string.Empty;

    public string Hint =>
        _price?.Bundle is { Length: > 0 } bundle ? Name + Environment.NewLine + string.Format(Strings.Ui_Profile_InBundle, bundle)
        : Detail.Length > 0 ? Name + Environment.NewLine + Detail
        : Name;

    public bool ImageRequested { get; set; }

    public string? ImageUrl
    {
        get => _imageUrl;
        set
        {
            if (SetProperty(ref _imageUrl, value))
                OnPropertyChanged(nameof(PlaceholderVisibility));
        }
    }

    public Visibility PlaceholderVisibility => string.IsNullOrEmpty(_imageUrl) ? Visibility.Visible : Visibility.Collapsed;

    public string PriceText =>
        _offSale ? Strings.Ui_Profile_OffSale
        : _price == null ? string.Empty
        : _price.Robux == 0 ? Strings.Ui_Mods_StudioPlugins_Free
        : _price.Robux.ToString("N0", CultureInfo.CurrentCulture);

    public Visibility RobuxVisibility => _price?.Robux > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Brush? PresenceBrush => _person?.PresenceBrush;

    public Visibility PresenceVisibility => _person?.IsOnline == true ? Visibility.Visible : Visibility.Collapsed;

    public string PersonHint => _person == null ? Name : Name + Environment.NewLine + _person.Status;

    public int PresenceRank => _person?.Presence.Kind switch
    {
        FriendPresenceKind.InGame => 0,
        FriendPresenceKind.InStudio => 1,
        FriendPresenceKind.Online => 2,
        _ => 3,
    };

    public void SetPrice(WornPrice? price)
    {
        _price = price;
        _offSale = price == null;
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(PriceText));
        OnPropertyChanged(nameof(RobuxVisibility));
    }

    public void SetPresence(FriendPresenceInfo presence)
    {
        _person = new FriendEntry { UserId = Id, Presence = presence };
        OnPropertyChanged(nameof(PresenceBrush));
        OnPropertyChanged(nameof(PresenceVisibility));
        OnPropertyChanged(nameof(PersonHint));
    }

    public void RefreshText() => OnPropertyChanged(string.Empty);
}
