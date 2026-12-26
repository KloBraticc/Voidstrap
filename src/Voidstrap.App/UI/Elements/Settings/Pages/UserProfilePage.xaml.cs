using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Integrations;
using Voidstrap.UI.ViewModels.Pages;
using Voidstrap.UI.ViewModels.Settings;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class UserProfilePage : UiPage
{
    private readonly UserProfileViewModel _viewModel;

    public UserProfilePage(long userId, string? name, object? origin, string? originTitle)
    {
        _viewModel = new UserProfileViewModel(userId, name);
        DataContext = _viewModel;
        InitializeComponent();
        OriginType = origin?.GetType();
        OriginUserId = (origin as UserProfilePage)?.UserId ?? 0;
        Origin = origin == null ? null : new WeakReference<object>(origin);
        Breadcrumb.SetRootTitle(this, originTitle);
        Breadcrumb.AddBackRequestedHandler(this, OnBreadcrumbBack);
        ShowName();
    }

    internal long UserId => _viewModel.UserId;

    internal WeakReference<object>? Origin { get; }

    internal Type? OriginType { get; }

    internal long OriginUserId { get; }

    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    internal void Reload() => _ = _viewModel.LoadAsync(true);

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _viewModel.NameChanged -= OnNameChanged;
        _viewModel.NameChanged += OnNameChanged;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
        LocalizedStrings.Instance.PropertyChanged -= OnLanguageChanged;
        LocalizedStrings.Instance.PropertyChanged += OnLanguageChanged;
        SelectPeopleTab();
        _ = _viewModel.LoadAsync(false);
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.NameChanged -= OnNameChanged;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        LocalizedStrings.Instance.PropertyChanged -= OnLanguageChanged;
        _viewModel.Suspend();
    }

    private void OnNameChanged(object? sender, EventArgs e) => ShowName();

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => _viewModel.RefreshText();

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(UserProfileViewModel.PeopleKind))
            SelectPeopleTab();
    }

    private void ShowName() => BreadcrumbHeader.Set(this, _viewModel.DisplayName);

    private void SelectPeopleTab()
    {
        RadioButton tab = TabOf(_viewModel.PeopleKind);
        if (tab.IsChecked != true)
            tab.IsChecked = true;
    }

    private RadioButton TabOf(ProfilePeopleKind kind) =>
        kind switch
        {
            ProfilePeopleKind.Followers => FollowersTab,
            ProfilePeopleKind.Following => FollowingTab,
            _ => FriendsTab,
        };

    private static ProfileTile? TileOf(object sender) => (sender as FrameworkElement)?.Tag as ProfileTile;

    private static bool TryReadKind(object sender, out ProfilePeopleKind kind) =>
        Enum.TryParse((sender as FrameworkElement)?.Tag as string, out kind);

    private void OnBreadcrumbBack(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Host?.LeaveUserProfile(this);
    }

    private void Section_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is FrameworkElement list && (list.Tag ?? list.DataContext) is ProfileSection section)
            section.Fit(e.NewSize.Width);
    }

    private void Avatar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        e.Handled = true;
        Scroller.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = Scroller });
    }

    private void PeopleTab_Checked(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && TryReadKind(sender, out ProfilePeopleKind kind))
            _ = _viewModel.ShowPeopleAsync(kind);
    }

    private void Count_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadKind(sender, out ProfilePeopleKind kind))
            return;
        TabOf(kind).IsChecked = true;
        Scroller.ScrollToVerticalOffset(PeoplePanel.TranslatePoint(new Point(0, 0), (UIElement)Scroller.Content).Y);
    }

    private void ShowMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileSection section })
            _ = _viewModel.ShowMoreAsync(section);
    }

    private void ShowLess_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProfileSection section })
            section.ShowLess();
    }

    private void Person_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is ProfileTile person)
            Host?.ShowUserProfile(person.Id, person.Name);
    }

    private void Game_Click(object sender, RoutedEventArgs e)
    {
        if (TileOf(sender) is ProfileTile game)
            Host?.ShowLibraryGame(game.PlaceId, game.Id, game.Name);
    }

    private void Item_Click(object sender, RoutedEventArgs e) => OpenOnRoblox("catalog", sender);

    private void Community_Click(object sender, RoutedEventArgs e) => OpenOnRoblox("communities", sender);

    private void Badge_Click(object sender, RoutedEventArgs e) => OpenOnRoblox("badges", sender);

    private static void OpenOnRoblox(string area, object sender)
    {
        if (TileOf(sender) is ProfileTile tile)
            Utilities.OpenWebLink("https://www.roblox.com/" + area + "/" + tile.Id.ToString(CultureInfo.InvariantCulture));
    }

    private void AddFriend_Click(object sender, RoutedEventArgs e) => _ = _viewModel.AddFriendAsync();

    private void Accept_Click(object sender, RoutedEventArgs e) => _ = _viewModel.AcceptAsync();

    private void Unfriend_Click(object sender, RoutedEventArgs e)
    {
        if (
            Frontend.ShowMessageBox(
                string.Format(Strings.Ui_Friends_UnfriendConfirm, _viewModel.DisplayName),
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo
            ) == System.Windows.MessageBoxResult.Yes
        )
            _ = _viewModel.UnfriendAsync();
    }

    private void Message_Click(object sender, RoutedEventArgs e) => Host?.ShowFriendChat(UserId);

    private void Alerts_Click(object sender, RoutedEventArgs e) => _ = _viewModel.ToggleAlertsAsync();

    private void Join_Click(object sender, RoutedEventArgs e)
    {
        FriendPresenceInfo presence = _viewModel.Presence;
        if (presence.PlaceId > 0)
            HomePageViewModel.LaunchPlace(presence.PlaceId, presence.GameId.Length > 0 ? presence.GameId : null);
    }

    private void ViewGame_Click(object sender, RoutedEventArgs e)
    {
        FriendPresenceInfo presence = _viewModel.Presence;
        Host?.ShowLibraryGame(presence.PlaceId, presence.UniverseId, presence.LastLocation);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (MoreButton.ContextMenu is not { } menu)
            return;
        menu.PlacementTarget = MoreButton;
        menu.DataContext = _viewModel;
        menu.IsOpen = true;
    }

    private void CopyName_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Name.Length > 0)
            ClipboardService.SetText(_viewModel.Name);
    }

    private void CopyId_Click(object sender, RoutedEventArgs e) => ClipboardService.SetText(_viewModel.UserIdText);

    private void CopyLink_Click(object sender, RoutedEventArgs e) => ClipboardService.SetText(RobloxProfileLink.Build(UserId));

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void Browser_Click(object sender, RoutedEventArgs e) => Utilities.ShellExecute(RobloxProfileLink.Build(UserId));
}
