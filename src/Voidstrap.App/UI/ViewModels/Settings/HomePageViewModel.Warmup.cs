using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Models.Entities;

namespace Voidstrap.UI.ViewModels.Pages;

internal sealed partial class HomePageViewModel
{
    internal static async Task<bool> WarmCachesAsync(CancellationToken token)
    {
        const string LOG_IDENT = "HomePageViewModel::WarmCachesAsync";
        try
        {
            EnsureDiscoverCacheLoaded();
            if (token.IsCancellationRequested)
                return false;

            List<ActivityData> entries = await Task.Run(ReadFromFile, token).ConfigureAwait(false);
            if (entries.Count == 0)
                return false;

            List<ActivityData> known = entries.Where(entry => entry.UniverseId != 0).ToList();
            List<long> universeIds = known
                .Select(entry => entry.UniverseId)
                .Distinct()
                .Take(MaxHistoryEntries)
                .ToList();

            if (universeIds.Count > 0 && !HasRecentNetworkData)
            {
                await UniverseDetails.FetchForEntriesAsync(known, token).ConfigureAwait(false);
                if (!HasRecentNetworkData)
                {
                    Dictionary<long, string> likes = await FetchLikesAsync(universeIds, token).ConfigureAwait(false);
                    if (likes.Count > 0)
                        MergeCachedLikes(likes);
                }
            }

            if (token.IsCancellationRequested)
                return false;
            PrefetchEntries(entries);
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
}
