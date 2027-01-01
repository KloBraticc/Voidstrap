using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Voidstrap.Integrations;

namespace Voidstrap.UI.Elements.Controls;

public partial class GameSearchBox : UserControl
{
    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(350);

    private static readonly TimeSpan SearchTimeout = TimeSpan.FromSeconds(15);

    public static readonly DependencyProperty SelectedGameProperty = DependencyProperty.Register(
        nameof(SelectedGame),
        typeof(GameSuggestion),
        typeof(GameSearchBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedGameChanged)
    );

    public static readonly DependencyProperty PlaceholderTextProperty = DependencyProperty.Register(
        nameof(PlaceholderText),
        typeof(string),
        typeof(GameSearchBox),
        new FrameworkPropertyMetadata(string.Empty, OnPlaceholderTextChanged)
    );

    public static readonly DependencyProperty PickCommandProperty = DependencyProperty.Register(
        nameof(PickCommand),
        typeof(ICommand),
        typeof(GameSearchBox)
    );

    private CancellationTokenSource? _searchCts;

    public GameSuggestion? SelectedGame
    {
        get => (GameSuggestion?)GetValue(SelectedGameProperty);
        set => SetValue(SelectedGameProperty, value);
    }

    public string PlaceholderText
    {
        get => (string)GetValue(PlaceholderTextProperty);
        set => SetValue(PlaceholderTextProperty, value);
    }

    public ICommand? PickCommand
    {
        get => (ICommand?)GetValue(PickCommandProperty);
        set => SetValue(PickCommandProperty, value);
    }

    public GameSearchBox()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    private static void OnSelectedGameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((GameSearchBox)d).ShowSelectedGame((GameSuggestion?)e.NewValue);

    private static void OnPlaceholderTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        GameSearchBox control = (GameSearchBox)d;
        string text = (string?)e.NewValue ?? string.Empty;
        control.SearchBox.PlaceholderText = text;
        AutomationProperties.SetName(control.SearchBox, text);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => CloseSuggestions();

    private void ShowSelectedGame(GameSuggestion? game)
    {
        SelectedCard.DataContext = game;
        SelectedCard.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
        CreatorText.Visibility = string.IsNullOrEmpty(game?.Creator) ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Visibility = game == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }

    private void CloseSuggestions()
    {
        CancelSearch();
        SuggestPopup.IsOpen = false;
    }

    private void ShowSuggestions(string status, List<GameSuggestion> games)
    {
        StatusText.Text = status;
        StatusText.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SuggestList.ItemsSource = games;
        SuggestList.SelectedIndex = games.Count > 0 ? 0 : -1;
        SuggestList.Visibility = games.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SuggestPopup.IsOpen = SearchBox.IsVisible;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            CloseSuggestions();
            return;
        }
        CancelSearch();
        SuggestList.SelectedIndex = -1;
        _searchCts = new CancellationTokenSource();
        _ = SearchAsync(query, _searchCts.Token);
    }

    private async Task SearchAsync(string query, CancellationToken token)
    {
        const string LOG_IDENT = "GameSearchBox::SearchAsync";
        try
        {
            await Task.Delay(SearchDelay, token);
            if (SuggestList.Items.Count == 0 || !SuggestPopup.IsOpen)
                ShowSuggestions(Strings.ContextMenu_GameBrowser_Loading, []);
            using CancellationTokenSource request = CancellationTokenSource.CreateLinkedTokenSource(token);
            request.CancelAfter(SearchTimeout);
            CancellationToken requestToken = request.Token;
            List<GameSuggestion> games = await Task.Run(() => GameSuggestionSearch.FindAsync(query, requestToken), requestToken);
            token.ThrowIfCancellationRequested();
            ShowSuggestions(games.Count == 0 ? string.Format(Strings.ContextMenu_GameBrowser_NoResults, query) : string.Empty, games);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The game search failed: " + ex.Message);
            if (!token.IsCancellationRequested)
                ShowSuggestions(Strings.ContextMenu_GameBrowser_Failed, []);
        }
    }

    private void SuggestPopup_Opened(object? sender, EventArgs e)
    {
        Duration duration = new(TimeSpan.FromMilliseconds(160));
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        SuggestCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        SuggestShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, duration) { EasingFunction = ease });
    }

    private void SuggestList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SuggestList, source) is ListBoxItem { DataContext: GameSuggestion game })
            Choose(game);
    }

    private void Choose(GameSuggestion game)
    {
        SearchBox.Text = string.Empty;
        CloseSuggestions();
        if (PickCommand == null)
        {
            SetCurrentValue(SelectedGameProperty, game);
            return;
        }
        PickCommand.Execute(game);
        SearchBox.Focus();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        SetCurrentValue(SelectedGameProperty, null);
        SearchBox.Focus();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (!SuggestPopup.IsOpen)
            return;
        int count = SuggestList.Items.Count;
        switch (e.Key)
        {
            case Key.Escape:
                CloseSuggestions();
                break;
            case Key.Down when count > 0:
                Highlight((SuggestList.SelectedIndex + 1) % count);
                break;
            case Key.Up when count > 0:
                Highlight(SuggestList.SelectedIndex > 0 ? SuggestList.SelectedIndex - 1 : count - 1);
                break;
            case Key.Enter when SuggestList.SelectedItem is GameSuggestion game:
                Choose(game);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void Highlight(int index)
    {
        SuggestList.SelectedIndex = index;
        SuggestList.ScrollIntoView(SuggestList.SelectedItem);
    }
}
