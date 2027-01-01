using System.Windows;
using Voidstrap.Core;
using Voidstrap.Integrations.Overlays;
using Voidstrap.UI.Elements.Settings.Search;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionDock
{
    internal const string SearchKey = "search";

    internal const string SearchCommand = "Dock search";

    internal bool HasRobuxPurchases => RobuxCard.Visibility == Visibility.Visible;

    internal bool CanCopyInvite => InviteButton.Visibility == Visibility.Visible;

    internal void OpenSearchEntry(SearchEntry entry)
    {
        const string LOG_IDENT = "SessionDock::OpenSearchEntry";
        SearchHistory.Remember(entry.Id);
        try
        {
            entry.OpenInDock?.Invoke(this);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
        CloseSearch();
    }

    internal void CloseSearch()
    {
        if (!_panels.TryGetValue(SearchKey, out SessionPanelWindow? panel) || !panel.IsRequested)
            return;
        if (panel.IsActive)
            ReturnFocusToGame();
        panel.HideForSession();
        UpdateActiveButtons();
    }

    internal void JoinGame(long placeId)
    {
        CloseSearch();
        if (placeId > 0 && !_launchingDeckGame)
            _ = PortableOverlay.RunAsync(this, () => LaunchDeckGameAsync(placeId));
    }

    internal void ShowProfile() => ShowPopout(PopoutView.Profile);

    internal void ShowServer() => ShowPopout(PopoutView.Server);

    internal void ShowRobuxPurchases() => ShowPopout(PopoutView.Robux);

    internal void ShowOverlaySetting(SettingsCatalogEntry setting)
    {
        OpenAction("layout");
        SessionOverlayLayoutEditor.ShowSettingForActive(setting);
    }

    internal void RunToggle(string key) => RunQuickToggle(QuickPrefix + key);

    internal static bool IsToggleOn(string key) => QuickState(key);

    private void ShowPopout(PopoutView view)
    {
        if (!PopoutOpen || _popoutView != view)
            TogglePopout(view);
    }

    private void ReturnFocusToGame()
    {
        IntPtr game = RobloxWindowTracker.Current.Hwnd;
        if (PortableOverlay.Active && game == IntPtr.Zero && _opened)
        {
            PortableOverlay.Focus(this);
            RaiseAboveDimmer();
        }
        else if (PortableOverlay.Active)
            ReturnFocusFromPanel();
        else if (game != IntPtr.Zero)
            SetForegroundWindow(game);
    }
}
