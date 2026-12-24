using System.Windows.Media;

namespace Voidstrap.UI.ViewModels.ContextMenu;

public sealed class ClipItemViewModel(SavedClipInfo clip) : NotifyPropertyChangedViewModel
{
    public const int ShortestClipMs = 500;

    private ImageSource? _thumbnail;

    public SavedClipInfo Clip => clip;

    public string Details => $"{clip.FormattedDate} • {clip.FormattedSize}";

    public bool CanTrim => clip.DurationMs > ShortestClipMs;

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }
}
