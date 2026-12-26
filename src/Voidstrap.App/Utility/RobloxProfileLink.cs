namespace Voidstrap.Utility;

internal static partial class RobloxProfileLink
{
    public static string Build(long userId) => "https://www.roblox.com/users/" + userId.ToString(CultureInfo.InvariantCulture) + "/profile";

    public static bool TryRead(string? url, out long userId)
    {
        userId = 0;
        if (
            string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || !IsProfileHost(uri.Host)
        )
            return false;
        Match match = ProfilePath().Match(uri.AbsolutePath);
        return match.Success && long.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out userId) && userId > 0;
    }

    private static bool IsProfileHost(string host) =>
        host.Equals("www.roblox.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("web.roblox.com", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^/(?:[a-z]{2}(?:-[a-z]{2,4})?/)?users/([0-9]{1,19})(?:/profile)?/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProfilePath();
}
