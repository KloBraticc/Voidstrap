using Voidstrap.Core.Search;
using Voidstrap.UI.Elements.Settings.Pages;
using Wpf.Ui.Common;

namespace Voidstrap.UI.Elements.Settings.Search;

internal static class AccountSource
{
    public static IEnumerable<SearchEntry> Read(SearchContext context)
    {
        AppPage page = AppPages.Find(typeof(AccountsPage))!;
        foreach (SavedAccount account in SavedAccounts.ReadLaunchAccounts().Where(static account => account.UserId > 0))
        {
            string title = account.DisplayName.Length > 0 ? account.DisplayName : account.Username;
            string id = account.UserId.ToString(CultureInfo.InvariantCulture);
            yield return new SearchEntry("Account." + id, SearchGroup.Accounts, title, SymbolRegular.Person24, window => window.OpenPage(page, (shown, _) => ((AccountsPage)shown).ShowAccountAsync(account.UserId)))
            {
                Place = "@" + account.Username,
                Parts =
                [
                    new SearchPart(SearchField.Title, title),
                    new SearchPart(SearchField.Translation, account.Username),
                    new SearchPart(SearchField.Keyword, account.Note),
                    new SearchPart(SearchField.Code, id),
                    .. context.Text.Describe(SearchField.Place, page.TitleKey),
                ],
            };
        }
    }
}
