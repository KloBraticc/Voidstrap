namespace Voidstrap.UI.Elements.Settings.Search;

internal static class SearchHistory
{
    private const int MaximumEntries = 60;

    private const double FadeDays = 30;

    public static void Remember(string id)
    {
        Dictionary<string, SearchUse> uses = App.State.Prop.SearchUses;
        if (!uses.TryGetValue(id, out SearchUse? use))
            uses[id] = use = new SearchUse();
        use.Count++;
        use.LastUsedUtc = DateTime.UtcNow;
        foreach (string old in uses.OrderByDescending(static item => item.Value.LastUsedUtc).Skip(MaximumEntries).Select(static item => item.Key).ToList())
            uses.Remove(old);
        App.State.SaveDeferred();
    }

    public static IEnumerable<string> Latest() =>
        App.State.Prop.SearchUses.OrderByDescending(static item => item.Value.LastUsedUtc).Select(static item => item.Key);

    public static Dictionary<string, double> Boosts() =>
        App.State.Prop.SearchUses.ToDictionary(static item => item.Key, static item => BoostOf(item.Value), StringComparer.Ordinal);

    private static double BoostOf(SearchUse use)
    {
        double days = Math.Max(0, (DateTime.UtcNow - use.LastUsedUtc).TotalDays);
        return Math.Min(0.15, 0.05 * Math.Log2(1 + use.Count)) * Math.Exp(-days / FadeDays);
    }
}
