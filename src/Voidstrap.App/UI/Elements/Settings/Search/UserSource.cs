using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class UserSource
{
    public static SearchEntry Describe(RobloxUser user, string? headshot) =>
        new(
            "User." + user.Id.ToString(CultureInfo.InvariantCulture),
            SearchGroup.Users,
            user.DisplayName,
            SymbolRegular.Person24,
            window => window.ShowUserProfile(user.Id, user.DisplayName)
        )
        {
            Place = "@" + user.Name,
            ImageUrl = headshot,
        };
}
