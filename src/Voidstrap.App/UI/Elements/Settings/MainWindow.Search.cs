using System.Windows;
using System.Windows.Threading;
using Voidstrap.Core;
using Voidstrap.UI.Elements.Settings.Search;

namespace Voidstrap.UI.Elements.Settings;

public partial class MainWindow
{
    private bool _commandPaletteOpen;

    private async Task PrepareSearchAsync()
    {
        const string LOG_IDENT = "MainWindow::PrepareSearchAsync";
        long started = Stopwatch.GetTimestamp();
        try
        {
            CommandPalette.EntryChosen += CommandPalette_EntryChosen;
            CommandPalette.CloseRequested += CloseCommandPalette;
            CommandPalette.Edited += CommandPalette_Edited;
            AppSearch search = await CommandPalette.Prepare();
            LinuxUiPerformance.Duration("Settings search indexing", started);
            LinuxUiPerformance.Mark("Settings search ready with " + search.Entries.Count + " entries");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void ReleaseSearch()
    {
        CommandPalette.Reset();
        CommandPalette.EntryChosen -= CommandPalette_EntryChosen;
        CommandPalette.CloseRequested -= CloseCommandPalette;
        CommandPalette.Edited -= CommandPalette_Edited;
    }

    private void TopSearchButton_Click(object sender, RoutedEventArgs e) => ToggleCommandPalette(false);

    internal void ToggleCommandPalette(bool games)
    {
        if (_commandPaletteOpen && CommandPalette.IsShowingGames == games)
        {
            CloseCommandPalette();
            return;
        }
        if (_commandPaletteOpen)
        {
            CommandPalette.Show(games);
            return;
        }
        CloseOverlayPopups();
        ReleaseOpenModals();
        _commandPaletteOpen = true;
        CommandPalette.Open(games);
        OpenModalOverlay(CommandPalettePanel, CommandPalettePanelScale);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusCommandPalette);
    }

    private void FocusCommandPalette()
    {
        if (_commandPaletteOpen)
            CommandPalette.FocusBox();
    }

    private void CloseCommandPalette()
    {
        if (!_commandPaletteOpen)
            return;
        CommandPalette.Stop();
        _commandPaletteOpen = false;
        CloseModalOverlay();
    }

    private void CommandPalette_Edited()
    {
        if (ReferenceEquals(_modalSnapshotPanel, CommandPalettePanel))
            HideModalSnapshot();
    }

    private void CommandPalette_EntryChosen(SearchEntry entry)
    {
        const string LOG_IDENT = "MainWindow::CommandPalette_EntryChosen";
        if (entry.Group != SearchGroup.Users)
            SearchHistory.Remember(entry.Id);
        CloseCommandPalette();
        try
        {
            entry.Open?.Invoke(this);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    internal bool OpenSetting(AppPage page, SettingsCatalogEntry setting) =>
        OpenPage(page, (shown, token) => SettingFinder.ShowAsync(shown, setting, token));

    public bool NavigateToPageByName(string pageName, string? searchQuery = null, bool focusWindow = true)
    {
        if (focusWindow)
        {
            if (WindowState == System.Windows.WindowState.Minimized)
                WindowState = System.Windows.WindowState.Normal;
            Activate();
        }
        if (AppPages.Find(pageName) is not { IsAvailable: true } page)
            return false;
        if (string.IsNullOrWhiteSpace(searchQuery))
            return OpenPage(page);
        return OpenPage(page, (shown, token) => ShowBestSettingAsync(page, shown, searchQuery, token));
    }

    private static async Task ShowBestSettingAsync(AppPage page, FrameworkElement shown, string text, CancellationToken token)
    {
        SearchContext context = SearchContext.Capture();
        SettingsCatalogEntry? setting = await Task.Run(() => SettingSource.FindOn(page, text, context), token);
        if (setting != null)
            await SettingFinder.ShowAsync(shown, setting, token);
    }
}
