using System.Windows;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Dialogs;

namespace Voidstrap.UI.ViewModels.Settings;

internal static class PrivateServerCreator
{
    private const int MaxNameLength = 50;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public static async Task<bool> RunAsync(long placeId, long universeId, Func<bool> stillWanted)
    {
        const string LOG_IDENT = "PrivateServerCreator::RunAsync";
        PrivateServerOffer? offer = null;
        long? robux = null;
        if (placeId > 0)
        {
            try
            {
                using CancellationTokenSource request = new(RequestTimeout);
                Task<PrivateServerOffer?> offerTask = RobloxServers.GetPrivateServerOfferAsync(placeId, request.Token);
                Task<long?> robuxTask = LoadRobuxAsync(request.Token);
                await Task.WhenAll(offerTask, robuxTask);
                offer = await offerTask;
                robux = await robuxTask;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The private server price could not be loaded: " + ex.Message);
            }
        }
        if (!stillWanted())
            return false;
        if (offer == null)
        {
            Frontend.ShowMessageBox(Strings.Library_Servers_PrivateUnavailable, MessageBoxImage.Warning);
            return false;
        }
        if (!offer.CanCreate)
        {
            Frontend.ShowMessageBox(Strings.Library_PrivateServers_Create_NotAllowed, MessageBoxImage.Information);
            return false;
        }
        if (offer.Price > 0 && robux is long balance && balance < offer.Price)
        {
            Frontend.ShowMessageBox(string.Format(Strings.Library_PrivateServers_Create_NotEnough, offer.Price - balance), MessageBoxImage.Warning);
            return false;
        }
        string? name = AskName(offer, robux);
        if (name == null || !ConfirmPurchase(name, offer, robux))
            return false;
        RobloxPrivateServer? server = null;
        string error = string.Empty;
        try
        {
            using CancellationTokenSource request = new(RequestTimeout);
            (server, error) = await RobloxServers.CreatePrivateServerAsync(
                offer.UniverseId > 0 ? offer.UniverseId : universeId,
                name,
                offer.Price,
                request.Token
            );
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The private server could not be created: " + ex.Message);
        }
        if (server == null)
            Frontend.ShowMessageBox(string.Format(Strings.Library_PrivateServers_Create_Failed, error).Trim(), MessageBoxImage.Error);
        return true;
    }

    private static string? AskName(PrivateServerOffer offer, long? robux)
    {
        string prompt = Strings.Library_PrivateServers_Create_Name;
        if (offer.Price > 0)
        {
            prompt = string.Format(Strings.Library_PrivateServers_Create_Price, offer.Price)
                + (robux is long have ? "\n" + string.Format(Strings.Library_PrivateServers_Create_Balance, have) : string.Empty)
                + "\n\n"
                + prompt;
        }
        TextInputDialog dialog = new(prompt, string.Empty)
        {
            Title = Strings.Library_PrivateServers_Create,
            AcceptText = offer.Price > 0 ? string.Format(Strings.Library_PrivateServers_Create_Buy, offer.Price) : Strings.Library_PrivateServers_Create,
            MaxLength = MaxNameLength,
        };
        dialog.ShowOwnedDialog();
        string name = dialog.Value.Trim();
        return dialog.Confirmed && name.Length > 0 ? name : null;
    }

    private static bool ConfirmPurchase(string name, PrivateServerOffer offer, long? robux)
    {
        if (offer.Price <= 0)
            return true;
        string confirm = string.Format(Strings.Library_PrivateServers_Create_Confirm, name, offer.Price);
        if (robux is long current)
            confirm += "\n\n" + string.Format(Strings.Library_PrivateServers_Create_Remaining, current, Math.Max(0, current - offer.Price));
        return Frontend.ShowMessageBox(confirm, MessageBoxImage.Question, MessageBoxButton.YesNo, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private static async Task<long?> LoadRobuxAsync(CancellationToken token)
    {
        RobloxAccount? account = await RobloxCookie.GetAccountAsync(token);
        return account == null ? null : await RobloxEconomy.GetRobuxAsync(account.UserId, token);
    }
}
