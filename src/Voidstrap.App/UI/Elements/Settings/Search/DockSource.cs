using Voidstrap.Core;
using Voidstrap.Core.Search;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Overlay;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class DockSource
{
    private const double FeatureBoost = 0.12;

    private const double ActionBoost = 0.06;

    private const int RecentGames = 24;

    private const int GamesAtStart = 6;

    private static readonly Lazy<IReadOnlyList<SettingsCatalogEntry>> OverlaySettings = new(
        static () => [.. SettingsCatalog.LoadOverlayStudio().Where(SettingSource.IsAvailable)],
        LazyThreadSafetyMode.PublicationOnly
    );

    private static readonly (string Key, string TitleKey, SymbolRegular Icon)[] Toggles =
    [
        ("location", nameof(Strings.SessionKeybindings_ToggleServerLocation), SymbolRegular.Location24),
        ("clock", nameof(Strings.SessionKeybindings_ToggleClock), SymbolRegular.Clock24),
        ("crosshair", nameof(Strings.SessionKeybindings_ToggleCrosshair), SymbolRegular.Add24),
        ("keystrokes", nameof(Strings.SessionKeybindings_ToggleKeystrokes), SymbolRegular.Keyboard24),
        ("music", nameof(Strings.SessionKeybindings_ToggleMusicIsland), SymbolRegular.MusicNote224),
    ];

    private static readonly (string Command, string TitleKey, SymbolRegular Icon)[] MusicCommands =
    [
        ("Play / pause", nameof(Strings.SessionKeybindings_PlayPause), SymbolRegular.Play24),
        ("Next track", nameof(Strings.SessionKeybindings_NextTrack), SymbolRegular.Next24),
        ("Previous track", nameof(Strings.SessionKeybindings_PreviousTrack), SymbolRegular.Previous24),
        ("Volume up", nameof(Strings.SessionKeybindings_VolumeUp), SymbolRegular.Speaker224),
        ("Volume down", nameof(Strings.SessionKeybindings_VolumeDown), SymbolRegular.Speaker124),
        ("Mute", nameof(Strings.SessionKeybindings_Mute), SymbolRegular.SpeakerMute24),
    ];

    public static SearchCatalog CreateCatalog(SessionDock dock, Func<IReadOnlyList<ActivityData>> recentGames) =>
        new(() => BuildAsync(dock, recentGames()), static () => Strings.Ui_Main_SearchPlaceholder, [SearchGroup.Games]);

    public static async Task<IReadOnlyList<ActivityData>> LoadRecentGamesAsync(ActivityWatcher activity, CancellationToken token)
    {
        long current = activity.InGame ? activity.Data.PlaceId : 0;
        List<ActivityData> games = await SessionGameBrowser.LoadRecentEntriesAsync(activity, RecentGames, token).ConfigureAwait(false);
        games.RemoveAll(game => game.PlaceId == current);
        await UniverseDetails.FetchForEntriesAsync(games, token).ConfigureAwait(false);
        return games;
    }

    private static Task<AppSearch> BuildAsync(SessionDock dock, IReadOnlyList<ActivityData> recentGames)
    {
        SearchContext context = SearchContext.Capture();
        List<SearchEntry> features = [.. ReadFeatures(dock, context)];
        List<SearchEntry> actions = [.. ReadActions(dock, context)];
        return Task.Run(() => AppSearch.Build([_ => features, _ => ReadGames(recentGames, context), _ => actions, ReadSettings], context));
    }

    private static IEnumerable<SearchEntry> ReadFeatures(SessionDock dock, SearchContext context)
    {
        foreach (SessionDockActionDefinition action in SessionDock.DockActionDefinitions)
        {
            if (action.Key != SessionDock.SearchKey && SessionDock.IsDockActionAvailable(action.Key))
                yield return Feature(action.Key, action.TitleKey, Enum.Parse<SymbolRegular>(action.DefaultSymbol), opened => opened.OpenAction(action.Key), KeywordsOf(action.Key));
        }
        yield return Feature("profile", nameof(Strings.Ui_Session_YourProfile), SymbolRegular.Person24, static opened => opened.ShowProfile(), nameof(Strings.Ui_Session_Account));
        yield return Feature("server", nameof(Strings.Ui_Session_GameAndServer), SymbolRegular.Server24, static opened => opened.ShowServer(), nameof(Strings.Ui_Session_FriendsInThisServer));
        if (dock.HasRobuxPurchases)
            yield return Feature("robux", nameof(Strings.Ui_Session_Robux_PurchasesTitle), SymbolRegular.Receipt24, static opened => opened.ShowRobuxPurchases(), nameof(Strings.Accounts_Robux));
        yield return Feature("news", nameof(Strings.Ui_Nav_News), SymbolRegular.News24, static opened => opened.OpenAction(SessionDock.HubKey));
        yield return Feature("keybindings", nameof(Strings.Ui_Keybindings_Title), SymbolRegular.Keyboard24, static opened => opened.OpenAction("keybindings"), nameof(Strings.Ui_SessionNotify_OverlayShortcut));

        SearchEntry Feature(string key, string titleKey, SymbolRegular icon, Action<SessionDock> open, params string[] keywords) =>
            Describe("Dock." + key, SearchGroup.Dock, titleKey, icon, open, SessionDock.ShortcutOf(key), context, keywords) with
            {
                StartSection = Strings.Ui_OverlayStudio_LayerDock,
                Boost = FeatureBoost,
            };
    }

    private static string[] KeywordsOf(string action) => action switch
    {
        "details" => [nameof(Strings.ContextMenu_ServerInformation_Title)],
        "reviews" => [nameof(Strings.SessionKeybindings_OpenCommunityReviews)],
        "games" => [nameof(Strings.ContextMenu_GameBrowser_Favorites)],
        "clips" => [nameof(Strings.Ui_Clipper_SavedClips), nameof(Strings.Ui_Clipper_StartRecording)],
        _ => [],
    };

    private static IEnumerable<SearchEntry> ReadActions(SessionDock dock, SearchContext context)
    {
        if (dock.CanCopyInvite)
            yield return Action("invite", nameof(Strings.SessionKeybindings_CopyInvite), SymbolRegular.Link24, static opened => opened.OpenAction("invite"), "invite");
        foreach ((string key, string titleKey, SymbolRegular icon) in Toggles)
        {
            if (key != "music" || !Voidstrap.Utility.Platform.IsMacOS)
                yield return Action("quick:" + key, titleKey, icon, opened => opened.RunToggle(key), "quick:" + key) with
                {
                    Detail = SessionDock.IsToggleOn(key) ? Strings.Menu_Sober_TouchMode_On : Strings.Menu_Sober_TouchMode_Off,
                };
        }
        if (!Voidstrap.Utility.Platform.IsMacOS)
        {
            foreach ((string command, string titleKey, SymbolRegular icon) in MusicCommands)
                yield return Action(command, titleKey, icon, opened => opened.RunCatalogKeybinding(command), command) with { Place = context.Text.Show(nameof(Strings.Ui_Session_Music)) };
        }
        yield return Action("close", nameof(Strings.SessionKeybindings_ToggleSessionDock), SymbolRegular.Dismiss24, static opened => opened.CloseDock(), "close");

        SearchEntry Action(string key, string titleKey, SymbolRegular icon, Action<SessionDock> run, string shortcut) =>
            Describe("DockAction." + key, SearchGroup.Actions, titleKey, icon, run, SessionDock.ShortcutOf(shortcut), context) with
            {
                StartSection = Strings.Ui_OverlayStudio_Section_Actions,
                Boost = ActionBoost,
            };
    }

    private static SearchEntry Describe(string id, SearchGroup group, string titleKey, SymbolRegular icon, Action<SessionDock> open, string? shortcut, SearchContext context, params string[] keywords) =>
        new(id, group, context.Text.Show(titleKey), icon)
        {
            OpenInDock = open,
            Shortcut = shortcut ?? "",
            Parts = [.. context.Text.Describe(SearchField.Title, titleKey), .. keywords.SelectMany(key => context.Text.Describe(SearchField.Keyword, key))],
        };

    private static IEnumerable<SearchEntry> ReadSettings(SearchContext context)
    {
        SearchText text = context.Text;
        foreach (SettingsCatalogEntry setting in OverlaySettings.Value)
        {
            string tabKey = "Ui_OverlayStudio_Layer" + setting.Source;
            yield return new SearchEntry(setting.Id, SearchGroup.Settings, text.Show(setting.Title), SettingSource.IconOf(setting.Kind))
            {
                OpenInDock = dock => dock.ShowOverlaySetting(setting),
                Place = string.Join(SearchText.PlaceSeparator, setting.Containers.Select(text.Show).Prepend(text.Show(tabKey)).Prepend(text.Show(nameof(Strings.Ui_OverlayStudio_Title))).Distinct()),
                Boost = SettingSource.BoostOf(setting),
                Parts = [.. SettingSource.PartsOf(setting, text), .. text.Describe(SearchField.Place, tabKey), .. text.Describe(SearchField.Place, nameof(Strings.Ui_OverlayStudio_Title))],
            };
        }
    }

    private static IEnumerable<SearchEntry> ReadGames(IReadOnlyList<ActivityData> recentGames, SearchContext context)
    {
        IEnumerable<SearchEntry> recent = recentGames
            .Where(static game => game.UniverseDetails?.Data?.Name is { Length: > 0 })
            .Select((game, index) => Describe(game.UniverseDetails!, game.PlaceId, index < GamesAtStart, context));
        return recent.Concat(GameSource.Read(context)).DistinctBy(static game => game.Id);
    }

    private static SearchEntry Describe(UniverseDetails game, long placeId, bool isAtStart, SearchContext context) =>
        GameSource.Describe(game.Data.RootPlaceId > 0 ? game.Data.RootPlaceId : placeId, game.Data.Name, game.Data.Creator?.Name, game.Thumbnail?.ImageUrl, context) with
        {
            Detail = Strings.ContextMenu_GameBrowser_Continue,
            StartSection = isAtStart ? Strings.ContextMenu_GameBrowser_Continue : "",
        };
}
