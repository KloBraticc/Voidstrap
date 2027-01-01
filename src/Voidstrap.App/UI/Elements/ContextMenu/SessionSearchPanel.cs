using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Settings.Search;

namespace Voidstrap.UI.Elements.Overlay;

internal sealed class SessionSearchPanel : Window, IDockPanelView
{
    private readonly SessionDock _dock;

    private readonly ActivityWatcher _activity;

    private readonly SearchPalette _palette;

    private readonly CancellationTokenSource _lifetime = new();

    private IReadOnlyList<ActivityData> _recentGames = [];

    private bool _isLoadingGames;

    private bool _isShown;

    public SessionSearchPanel(SessionDock dock, ActivityWatcher activity)
    {
        _dock = dock;
        _activity = activity;
        _palette = new SearchPalette { Catalog = DockSource.CreateCatalog(dock, () => _recentGames) };
        Width = 620;
        Height = 557;
        Content = _palette;
        _palette.EntryChosen += dock.OpenSearchEntry;
        _palette.CloseRequested += dock.CloseSearch;
        _palette.PreviewKeyDown += Palette_PreviewKeyDown;
        Closed += OnClosed;
        _ = _palette.Prepare();
        _ = PortableOverlay.RunAsync(this, LoadGamesAsync);
    }

    public void Preload() => _palette.Open(false);

    public void SetPanelVisible(bool visible)
    {
        if (_isShown == visible)
            return;
        _isShown = visible;
        if (!visible)
        {
            _palette.Stop();
            return;
        }
        _palette.Open(false);
        _ = PortableOverlay.RunAsync(this, LoadGamesAsync);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusBox);
    }

    private async Task LoadGamesAsync()
    {
        const string LOG_IDENT = "SessionSearchPanel::LoadGamesAsync";
        if (_isLoadingGames)
            return;
        _isLoadingGames = true;
        try
        {
            _recentGames = await DockSource.LoadRecentGamesAsync(_activity, _lifetime.Token);
            _palette.Update();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "Recent games could not be loaded: " + ex.Message);
        }
        finally
        {
            _isLoadingGames = false;
        }
    }

    private void FocusBox()
    {
        if (_isShown)
            _palette.FocusBox();
    }

    private void Palette_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.L || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        e.Handled = true;
        _palette.Show(!_palette.IsShowingGames);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isShown = false;
        _lifetime.Cancel();
        _palette.Reset();
        _palette.EntryChosen -= _dock.OpenSearchEntry;
        _palette.CloseRequested -= _dock.CloseSearch;
        _palette.PreviewKeyDown -= Palette_PreviewKeyDown;
        Closed -= OnClosed;
        _lifetime.Dispose();
    }
}
