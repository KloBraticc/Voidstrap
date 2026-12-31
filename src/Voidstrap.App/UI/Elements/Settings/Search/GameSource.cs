using Voidstrap.Core.Search;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class GameSource
{
    private const double GameBoost = -0.05;

    private const int MaximumSnapshotBytes = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions SnapshotOptions = new() { IgnoreReadOnlyProperties = true };

    public static IEnumerable<SearchEntry> Read(SearchContext context)
    {
        IEnumerable<SearchEntry> pinned = context.LibraryPins
            .Where(static pin => pin.Pinned)
            .Select(pin => Describe(pin.PlaceId, pin.Name, pin.CreatorName, pin.IconUrl, context));
        return pinned
            .Concat(ReadSnapshot().Select(game => Describe(game.PlaceId, game.Name, game.CreatorName, game.IconUrl, context)))
            .Where(static entry => entry.Title.Length > 0)
            .DistinctBy(static entry => entry.Id);
    }

    public static SearchEntry Describe(RobloxGame game, string? icon) =>
        new("Game." + game.PlaceId.ToString(CultureInfo.InvariantCulture), SearchGroup.Games, game.Name, SymbolRegular.Games24, _ => Launch(game.PlaceId))
        {
            Place = game.Creator,
            OpenInDock = dock => dock.JoinGame(game.PlaceId),
            Detail = game.Players > 0 ? string.Format(Strings.Ui_Main_PalettePlaying, game.Players) : "",
            ImageUrl = icon,
        };

    public static SearchEntry Describe(long placeId, string? name, string? creator, string? icon, SearchContext context) =>
        new("Game." + placeId.ToString(CultureInfo.InvariantCulture), SearchGroup.Games, name ?? "", SymbolRegular.Games24, _ => Launch(placeId))
        {
            Place = creator ?? "",
            OpenInDock = dock => dock.JoinGame(placeId),
            Detail = context.Text.Show("Ui_Pages_Library"),
            ImageUrl = string.IsNullOrEmpty(icon) ? null : icon,
            Boost = GameBoost,
            Parts = [new SearchPart(SearchField.Title, name), new SearchPart(SearchField.Place, creator)],
        };

    private static List<LibraryGameEntry> ReadSnapshot()
    {
        string path = LibraryStore.SnapshotPath;
        return File.Exists(path) ? JsonFile.Deserialize<List<LibraryGameEntry>>(path, SnapshotOptions, MaximumSnapshotBytes) ?? [] : [];
    }

    private static void Launch(long placeId)
    {
        if (placeId > 0)
            LibraryViewModel.TryLaunchPlayer(LaunchInterceptor.BuildExperienceUri(placeId));
    }
}
