namespace Voidstrap.Integrations;

internal static class LaunchServerStatus
{
    private const string PartSeparator = "  \u00B7  ";

    public static string Joining(string? game) => string.Format(Strings.Bootstrapper_Status_JoiningGame, string.IsNullOrEmpty(game) ? "Roblox" : game);

    public static string Describe(MatchmakerSearch search) =>
        search.Found is { } server ? WithPing(string.Format(Strings.Matchmaker_Launch_Found, server.Datacenter?.City), server.EstimatedPingMs)
        : search.WantedCity.Length > 0 ? string.Format(Strings.Matchmaker_Launch_City, search.WantedCity)
        : Strings.Matchmaker_Launch_Closest;

    public static string? DescribeMove()
    {
        if (!App.LaunchSettings.MatchmakerRejoinFlag.Active || App.LaunchSettings.MatchmakerTargetFlag.Data?.Trim() is not { Length: > 0 } city)
            return null;
        _ = int.TryParse(App.LaunchSettings.MatchmakerPingFlag.Data, NumberStyles.None, CultureInfo.InvariantCulture, out int ping);
        return WithPing(string.Format(Strings.Matchmaker_Launch_City, city), ping);
    }

    private static string WithPing(string text, int ping) => ping > 0 ? text + PartSeparator + ping.ToString(CultureInfo.CurrentCulture) + " ms" : text;
}
