using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Settings;
using Voidstrap.UI.ViewModels.Chat;

namespace Voidstrap.UI.Elements.Chat;

public partial class ChatView : UserControl
{
    private const double PersonHeight = 62;

    private const double SideWidth = 272;

    private const double NarrowSideWidth = 86;

    private const double NarrowBelow = 640;

    private const double EndDistance = 24;

    private const double PlainMargin = 16;

    private const long StillAfterMs = 120;

    private static readonly TimeSpan RestAfter = TimeSpan.FromSeconds(30);

    private readonly ChatViewModel _model = new();

    private readonly DispatcherTimer _rest;

    private Window? _window;

    private bool _atEnd = true;

    private bool _isSearching;

    private double? _heldFromEnd;

    private long _scrolledAt;

    public ChatView()
    {
        InitializeComponent();
        DataContext = _model;
        _model.Spoke += OnSpoke;
        _model.PropertyChanged += OnModelChanged;
        _rest = new DispatcherTimer(DispatcherPriority.Background) { Interval = RestAfter };
        _rest.Tick += OnRest;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private MainWindow? Host => _window as MainWindow;

    public void Preload() => Run(_model.ShowKnownAsync);

    public void SetActive(bool active)
    {
        _rest.Stop();
        if (!active)
        {
            _model.StopWatching();
            _rest.Start();
            return;
        }
        Friend.Return();
        Me.Return();
        Run(_model.WatchAsync);
    }

    private void OnRest(object? sender, EventArgs e)
    {
        _rest.Stop();
        Friend.Rest();
        Me.Rest();
        AvatarFigures.Release();
    }

    public void OpenWith(long userId) =>
        Run(async () =>
        {
            await _model.OpenWithAsync(userId);
            FocusWords();
        });

    public void Release()
    {
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
        _model.Spoke -= OnSpoke;
        _model.PropertyChanged -= OnModelChanged;
        _rest.Stop();
        _rest.Tick -= OnRest;
        AvatarFigures.Release();
        FollowWindow(null);
        _model.Dispose();
    }

    private void Run(Func<Task> action) => _ = PortableOverlay.RunAsync(this, () => GuardAsync(action));

    private static async Task GuardAsync(Func<Task> action)
    {
        const string LOG_IDENT = "ChatView::GuardAsync";
        try
        {
            await action();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteException(LOG_IDENT, ex);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FollowWindow(Window.GetWindow(this));
        bool opensProfiles = Host != null;
        Partner.Cursor = opensProfiles ? Cursors.Hand : null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => FollowWindow(null);

    private void FollowWindow(Window? window)
    {
        if (_window != null)
        {
            _window.Activated -= OnWindowChanged;
            _window.Deactivated -= OnWindowChanged;
            _window.StateChanged -= OnWindowChanged;
        }
        _window = window;
        if (window == null)
            return;
        window.Activated += OnWindowChanged;
        window.Deactivated += OnWindowChanged;
        window.StateChanged += OnWindowChanged;
        OnWindowChanged(window, EventArgs.Empty);
    }

    private void OnWindowChanged(object? sender, EventArgs e)
    {
        _model.IsPaused = Friend.IsPaused = Me.IsPaused = _window?.WindowState == System.Windows.WindowState.Minimized;
        _model.IsAttentive = !_model.IsPaused && (Host == null || Host.IsActive);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.Open))
            PeopleList.SelectedItem = _model.Open;
    }

    private void OnSpoke(long userId, ChatMood mood)
    {
        if (userId == _model.SelfId)
            Me.React(mood);
        else if (userId == _model.SpeakerId)
            Friend.React(mood);
    }

    private void View_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeSide();

    private void ArrangeSide()
    {
        bool isNarrow = ActualWidth < NarrowBelow && !_isSearching;
        SideColumn.Width = new GridLength(isNarrow ? NarrowSideWidth : SideWidth);
        PeopleList.ItemTemplate = (DataTemplate)Resources[isNarrow ? "PersonFace" : "Person"];
        SearchButton.Visibility = isNarrow ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.Visibility = isNarrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        _isSearching = true;
        ArrangeSide();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
    }

    private void Search_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_isSearching || _model.Search.Length > 0)
            return;
        _isSearching = false;
        ArrangeSide();
    }

    private void People_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is ChatRow row && row != _model.Open)
            Run(() => _model.OpenAsync(row));
    }

    private void People_Click(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(PeopleList, (DependencyObject)e.OriginalSource) is ListBoxItem)
            FocusWords();
    }

    private void People_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        FocusWords();
    }

    private void FocusWords() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => Words.Focus());

    private void People_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (PeopleList.Template.FindName("Viewer", PeopleList) is not ScrollViewer viewer)
            return;
        int lines = SystemParameters.WheelScrollLines;
        double step = lines > 0 ? lines * PersonHeight : viewer.ViewportHeight;
        viewer.ScrollToVerticalOffset(viewer.VerticalOffset - step * e.Delta / Mouse.MouseWheelDeltaForOneLine);
        e.Handled = true;
    }

    private void People_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange > 0)
            Run(() => _model.LoadMorePeopleAsync((int)((e.VerticalOffset + e.ViewportHeight) / PersonHeight)));
    }

    private void Talk_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            if (_atEnd)
                TalkScroll.ScrollToEnd();
            else if (_heldFromEnd is { } fromEnd && e.ExtentHeightChange > 0)
                TalkScroll.ScrollToVerticalOffset(e.ExtentHeight - fromEnd);
            _heldFromEnd = null;
            return;
        }
        _scrolledAt = Environment.TickCount64;
        SetAtEnd(TalkScroll.ScrollableHeight - e.VerticalOffset < EndDistance);
        if (e.VerticalChange < 0 && e.VerticalOffset < e.ViewportHeight)
            Run(ShowOlderAsync);
    }

    private async Task ShowOlderAsync()
    {
        if (!await _model.LoadOlderAsync(HoldPlaceAsync))
            _heldFromEnd = null;
    }

    private void SetAtEnd(bool atEnd)
    {
        _atEnd = _model.IsAtEnd = atEnd;
        Newest.Visibility = atEnd ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task HoldPlaceAsync()
    {
        while (Environment.TickCount64 - _scrolledAt < StillAfterMs)
            await Task.Delay(TimeSpan.FromMilliseconds(StillAfterMs / 2));
        _heldFromEnd = TalkScroll.ExtentHeight - TalkScroll.VerticalOffset;
    }

    private void Newest_Click(object sender, RoutedEventArgs e)
    {
        SetAtEnd(true);
        TalkScroll.ScrollToEnd();
    }

    private void Talk_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double share =
            e.NewSize is { Width: >= 600, Height: >= 400 } ? 1
            : e.NewSize is { Width: >= 420, Height: >= 300 } ? 0.68
            : 0;
        Friend.SizeShare = Me.SizeShare = share;
        double side = share > 0 ? Friend.Width + Friend.Margin.Left : PlainMargin;
        LineList.Margin = new Thickness(side, 0, side, LineList.Margin.Bottom);
    }

    private void Line_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: ChatLine line })
            Run(() => _model.RetryAsync(line));
    }

    private void Words_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            return;
        e.Handled = true;
        SendWords();
    }

    private void Words_Changed(object sender, TextChangedEventArgs e)
    {
        bool hasWords = !string.IsNullOrWhiteSpace(Words.Text);
        Send.Visibility = hasWords ? Visibility.Visible : Visibility.Collapsed;
        if (hasWords && Words.IsKeyboardFocused)
            Run(_model.NoteTypingAsync);
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        SendWords();
        FocusWords();
    }

    private void SendWords()
    {
        SetAtEnd(true);
        Run(_model.SendAsync);
    }

    private void Join_Click(object sender, RoutedEventArgs e) => Run(_model.JoinAsync);

    private void Status_Click(object sender, MouseButtonEventArgs e)
    {
        if (Host == null || _model.Partner is not { CanViewGame: true, Presence: { } game })
            return;
        e.Handled = true;
        Host.ShowLibraryGame(game.PlaceId, game.UniverseId, game.LastLocation);
    }

    private void Partner_Click(object sender, MouseButtonEventArgs e) => ShowProfile(_model.Open?.Chat?.IsGroup == true ? 0 : _model.Open?.UserId ?? 0);

    private void Talk_Click(object sender, MouseButtonEventArgs e) => ShowProfile(FigureAt(e));

    private void Talk_QueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (Host == null || FigureAt(e) == 0)
            return;
        e.Cursor = Cursors.Hand;
        e.Handled = true;
    }

    private long FigureAt(MouseEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: ChatLine })
            return 0;
        foreach (ChatFigure figure in new[] { Friend, Me })
        {
            if (new Rect(figure.RenderSize).Contains(e.GetPosition(figure)))
                return figure.UserId;
        }
        return 0;
    }

    private void ShowProfile(long userId)
    {
        if (userId > 0)
            Host?.ShowUserProfile(userId, ChatViewModel.NameOf(userId));
    }
}
