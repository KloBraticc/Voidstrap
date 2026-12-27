using Voidstrap.Utility;
using Wpf.Ui.Common;

namespace Voidstrap.Integrations.TextureSwaps;

// One kind of Roblox texture that can be replaced: its texts, its options and how the new files are made. To add another
// one, derive from this class and put it into TextureSwaps.All. The page, the search, the launch, the reset button and the
// crash guard all go through that list. The texts are names from Strings.resx, the first style keeps what Roblox ships.
internal abstract class TextureSwap(string title, string description, SymbolRegular icon, params string[] styles)
{
    // Every preview has this size
    protected const int PreviewWidth = 240;

    protected const int PreviewHeight = 160;

    public string Title { get; } = title;

    public string Description { get; } = description;

    public SymbolRegular Icon { get; } = icon;

    public IReadOnlyList<string> Styles { get; } = styles;

    public virtual IReadOnlyList<SwapOption> Options => [];

    public abstract void SetStyle(AppSettings settings, int style);

    protected abstract int GetStyle(AppSettings settings);

    // The files it works on, picked from what this Roblox really has
    public abstract IEnumerable<string> FindFiles(RobloxFiles roblox);

    // Makes the new files from the ones of Roblox. A file that is left out stays the way Roblox ships it.
    public abstract Dictionary<string, byte[]> Build(IReadOnlyDictionary<string, byte[]> originals, AppSettings settings, CancellationToken token);

    public virtual bool HasPreview => true;

    // Shows what is inside the files, more than one picture is played as an animation
    public virtual IReadOnlyList<Raster> Preview(IReadOnlyDictionary<string, byte[]> files) => [];

    // Null if this Roblox doesn't have such files, or if one of them can't be found the way Roblox ships it
    public async Task<Dictionary<string, byte[]>?> ReadOriginalsAsync(RobloxFiles roblox, CancellationToken token)
    {
        string[] paths = [.. FindFiles(roblox)];
        Dictionary<string, byte[]> originals = await roblox.ReadAsync(paths, token).ConfigureAwait(false);
        return paths.Length > 0 && originals.Count == paths.Length ? originals : null;
    }

    public int Style(AppSettings settings) => GetStyle(settings) is int style && style > 0 && style < Styles.Count ? style : 0;

    public bool IsOn(AppSettings settings) => Style(settings) > 0;

    public string Describe(AppSettings settings) =>
        Title + "=" + Style(settings) + string.Concat(Options.Where(option => option.IsShown(settings)).Select(option => "," + option.Describe(settings)));
}
