using Voidstrap.Integrations;

namespace Voidstrap.UI.ViewModels.Pages;

internal sealed partial class HomePageViewModel
{
    private static readonly TimeSpan SavedContentWait = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan SavedPictureWait = TimeSpan.FromMilliseconds(150);

    private static Task<HomeContent>? _preloaded;

    private Task<HomeContent>? _savedContent;

    private sealed record HomeContent(string HistoryStamp, List<ActivityData>? History, List<DatacenterOption> Datacenters);

    internal static void Preload() => Volatile.Write(ref _preloaded, Task.Run(ReadSavedContentAsync));

    private void ShowSavedContent()
    {
        Task<HomeContent>? preloaded = Interlocked.Exchange(ref _preloaded, null);
        Task<HomeContent> content = Task.Run(() => TakeNewestContentAsync(preloaded));
        if (Task.WaitAny([content], SavedContentWait) == 0 && content.IsCompletedSuccessfully)
            ShowSavedContent(content.Result);
        else
            _savedContent = content;
    }

    private async Task FinishSavedContentAsync()
    {
        if (_savedContent is not { } content)
            return;
        _savedContent = null;
        ShowSavedContent(await content);
    }

    private void ShowSavedContent(HomeContent content)
    {
        ShowDatacenterOptions(content.Datacenters);
        _history = content.History;
        _historyStamp = content.HistoryStamp;
        ShowSavedPicks();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static async Task<HomeContent> TakeNewestContentAsync(Task<HomeContent>? preloaded)
    {
        HomeContent? content = preloaded == null ? null : await preloaded.ConfigureAwait(false);
        HomePageCache.Load();
        if (content == null || content.HistoryStamp != ReadHistoryStamp())
            return await ReadSavedContentAsync().ConfigureAwait(false);
        await PrepareCardsAsync(content.History).ConfigureAwait(false);
        return content;
    }

    private static async Task<HomeContent> ReadSavedContentAsync()
    {
        const string LOG_IDENT = "HomePageViewModel::ReadSavedContentAsync";
        long started = Environment.TickCount64;
        string stamp = ReadHistoryStamp();
        Task<List<ActivityData>?> reading = Task.Run(TryReadHistoryAsync);
        Task<List<DatacenterOption>> datacenters = Task.Run(TryReadDatacenterOptions);
        HomePageCache.Load();
        _ = HomePageCache.LoadPicturesAsync(HomePageCache.Current);
        List<ActivityData>? history = await reading.ConfigureAwait(false);
        HomeContent content = new(stamp, history, await datacenters.ConfigureAwait(false));
        await PrepareCardsAsync(history).ConfigureAwait(false);
        App.Logger.WriteLine(
            LOG_IDENT,
            $"Read the saved homepage with {history?.Count ?? 0} played games in {Environment.TickCount64 - started} ms"
        );
        return content;
    }

    private static async Task<List<ActivityData>?> TryReadHistoryAsync()
    {
        const string LOG_IDENT = "HomePageViewModel::TryReadHistoryAsync";
        try
        {
            return await ReadHistoryAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The play history is read again later: " + ex.Message);
            return null;
        }
    }

    private static List<DatacenterOption> TryReadDatacenterOptions()
    {
        const string LOG_IDENT = "HomePageViewModel::TryReadDatacenterOptions";
        try
        {
            return ReadDatacenterOptions();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
            return [];
        }
    }

    private static Task PrepareCardsAsync(List<ActivityData>? history) =>
        Task.WhenAny(
            Task.WhenAll(
                Task.Run(AiContentDetector.PrepareCache),
                HomePageCache.LoadPicturesAsync(HomePageCache.Current),
                LoadHistoryPicturesAsync(history)
            ),
            Task.Delay(SavedPictureWait)
        );

    private static Task LoadHistoryPicturesAsync(List<ActivityData>? history) =>
        Task.WhenAll(
            (history ?? [])
                .Take(FirstPaintHistoryCards)
                .Select(static session => HomePageCache.LoadHistoryPictureAsync(
                    session.UniverseDetails?.Thumbnail?.ImageUrl ?? FindSavedGame(session.UniverseId)?.ThumbnailUrl
                ))
        );

    internal static async Task<bool> WarmCachesAsync(CancellationToken token)
    {
        const string LOG_IDENT = "HomePageViewModel::WarmCachesAsync";
        try
        {
            if (Volatile.Read(ref _preloaded) is not { } preloaded)
                return false;
            HomeContent content = await preloaded.WaitAsync(token).ConfigureAwait(false);
            List<ActivityData> history = content.History ?? [];
            if (HomePageCache.Current is not { Recommended.Count: > 0 })
                await PrepareFirstPicksAsync(history).ConfigureAwait(false);
            if (history.Count == 0 || HasRecentNetworkData)
                return false;
            await UniverseDetails.FetchForEntriesAsync(history, token).ConfigureAwait(false);
            await LoadHistoryPicturesAsync(history).ConfigureAwait(false);
            if (HasRecentNetworkData)
                return true;
            List<long> universeIds = history.Select(static session => session.UniverseId).Where(static id => id != 0).Distinct().ToList();
            MergeCachedLikes(await FetchLikesAsync(universeIds, token).ConfigureAwait(false));
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The homepage cache could not be warmed: " + ex.Message);
            return false;
        }
    }

    private static async Task PrepareFirstPicksAsync(List<ActivityData> history)
    {
        DiscoverGames games = await RequestDiscoverAsync(history).ConfigureAwait(false);
        if (games.Picks.Count == 0 || HomePageCache.Current is { Recommended.Count: > 0 })
            return;
        HomePageCache.SavePicks(games.Login, games.Picks.ConvertAll(ToSaved));
        if (HomePageCache.Current?.Featured == null && games.Popular.Find(static game => !string.IsNullOrEmpty(game.ThumbnailUrl)) is { } popular)
            HomePageCache.SaveFeatured(games.Login, ToSaved(popular), null);
        await HomePageCache.LoadPicturesAsync(HomePageCache.Current).ConfigureAwait(false);
    }
}
