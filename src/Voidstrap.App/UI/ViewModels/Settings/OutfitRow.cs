namespace Voidstrap.UI.ViewModels.Settings;

internal sealed class OutfitRow : NotifyPropertyChangedViewModel
{
    private string? _imageUrl;
    private string? _picture;
    private bool _busy;

    public OutfitRow(long id, string name)
    {
        Id = id;
        _name = name;
    }

    public long Id { get; }

    private string _name;

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public string? ImageUrl
    {
        get => _imageUrl;
        set
        {
            if (!SetProperty(ref _imageUrl, value))
                return;
            _picture = null;
            OnPropertyChanged(nameof(Picture));
        }
    }

    public string? Picture => _imageUrl == null ? null : _picture ??= DiskImageCache.Resolve(_imageUrl, "Outfits");

    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }
}
