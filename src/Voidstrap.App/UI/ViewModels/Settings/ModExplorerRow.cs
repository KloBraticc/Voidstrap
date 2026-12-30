using System.Windows.Media;
using Wpf.Ui.Common;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class ModExplorerRow : NotifyPropertyChangedViewModel
{
    private const int ThumbnailSize = 48;

    private static readonly SemaphoreSlim Loading = new(4, 4);

    private bool _thumbnailWanted;

    private ImageSource? _thumbnail;

    private ModExplorerRow(string name, string path)
    {
        Name = name;
        Path = path;
    }

    public string Name { get; }

    public string Path { get; }

    public RobloxClientFile? File { get; private init; }

    public bool IsFolder => File == null;

    public string Subtitle { get; private init; } = "";

    public bool HasSubtitle => Subtitle.Length > 0;

    public string Detail { get; private init; } = "";

    public string Badge { get; private init; } = "";

    public bool HasBadge => Badge.Length > 0;

    public SymbolRegular Icon => File?.Kind switch
    {
        null => SymbolRegular.Folder24,
        RobloxFileKind.Image => SymbolRegular.Image24,
        RobloxFileKind.Sound => SymbolRegular.Speaker224,
        RobloxFileKind.Font => SymbolRegular.TextFont24,
        RobloxFileKind.Model => SymbolRegular.Box24,
        _ => SymbolRegular.Document24,
    };

    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailWanted && File is { IsEditableImage: true } file)
            {
                _thumbnailWanted = true;
                _ = LoadThumbnailAsync(file.ShownPath);
            }
            return _thumbnail;
        }
    }

    public static ModExplorerRow ForFolder(string path, int files, int changed) =>
        new(System.IO.Path.GetFileName(path), path)
        {
            Detail = string.Format(Strings.Ui_ModExplorer_FileCount, files),
            Badge = changed > 0 ? changed.ToString(Locale.CurrentCulture) : "",
        };

    public static ModExplorerRow ForFile(RobloxClientFile file, bool showFolder) =>
        new(file.Name, file.Relative)
        {
            File = file,
            Subtitle = showFolder ? file.Folder : "",
            Detail = Utilities.FormatBytes(file.Size),
            Badge = file.ModName ?? (file.IsReplaced ? Strings.Ui_ModExplorer_Replaced : ""),
        };

    private async Task LoadThumbnailAsync(string path)
    {
        await Loading.WaitAsync();
        try
        {
            _thumbnail = await Task.Run(() => SafeImaging.FromFile(path, ThumbnailSize));
        }
        finally
        {
            Loading.Release();
        }
        OnPropertyChanged(nameof(Thumbnail));
    }
}
