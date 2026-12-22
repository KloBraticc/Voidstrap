using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Voidstrap.Integrations;
using Voidstrap.UI.Elements.Base;

namespace Voidstrap.UI.Elements.Dialogs;

public partial class PrivateServerSettingsDialog : WpfUiWindow
{
    private const string LOG_IDENT = "PrivateServerSettingsDialog";

    private readonly long _serverId;

    private readonly CancellationTokenSource _cts = new();

    private readonly ObservableCollection<PrivateServerMember> _users = new();

    private PrivateServerSettings? _settings;

    private List<FriendSuggestion> _friends = [];

    private bool _busy;

    public bool Changed { get; private set; }

    public PrivateServerSettings? Settings => _settings;

    public PrivateServerSettingsDialog(long serverId, string title, PrivateServerSettings? known = null)
    {
        _serverId = serverId;
        InitializeComponent();
        if (title.Length > 0)
            Title = title;
        UsersList.ItemsSource = _users;
        if (known != null)
            ShowSettings(known);
        else
            LoadingBar.Visibility = Visibility.Visible;
        Loaded += OnDialogLoaded;
        Closed += OnDialogClosed;
    }

    private async void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnDialogLoaded;
        _ = LoadFriendsAsync();
        PrivateServerSettings? settings = null;
        try
        {
            settings = await RobloxServers.GetPrivateServerSettingsAsync(_serverId, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The private server settings could not be loaded: " + ex.Message);
        }
        if (settings != null && (_settings == null || (!_busy && !HasEdits(_settings))))
            ShowSettings(settings);
        if (!_busy)
            LoadingBar.Visibility = Visibility.Hidden;
        if (_settings == null)
        {
            ShowStatus(Strings.Library_PrivateServers_Settings_LoadFailed);
            return;
        }
        await LoadAvatarsAsync();
    }

    private void ShowSettings(PrivateServerSettings settings)
    {
        Apply(settings);
        ContentScroller.Visibility = Visibility.Visible;
        SaveButton.IsEnabled = !_busy;
    }

    private bool HasEdits(PrivateServerSettings settings) =>
        !string.Equals(NameBox.Text, settings.Name, StringComparison.Ordinal)
        || ActiveToggle.IsChecked != settings.Active
        || FriendsToggle.IsChecked != settings.FriendsAllowed
        || RenewToggle.IsChecked != settings.RenewActive
        || AddUserBox.Text.Length > 0
        || !_users.Select(static user => user.Id).ToHashSet().SetEquals(settings.Users.Select(static user => user.Id));

    private async Task LoadAvatarsAsync()
    {
        try
        {
            CancellationToken token = _cts.Token;
            List<long> missing = _users.Where(static user => user.Avatar == null).Select(static user => user.Id).ToList();
            if (missing.Count == 0)
                return;
            Dictionary<long, string> heads = await Task.Run(() => RobloxChat.GetHeadshotUrlsAsync(missing, token), token);
            for (int i = 0; i < _users.Count; i++)
            {
                if (_users[i].Avatar == null && heads.TryGetValue(_users[i].Id, out string? url) && url.Length > 0)
                    _users[i] = _users[i] with { Avatar = url };
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The player pictures could not be loaded: " + ex.Message);
        }
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        Loaded -= OnDialogLoaded;
        Closed -= OnDialogClosed;
        _cts.Cancel();
        _cts.Dispose();
        SuggestPopup.IsOpen = false;
    }

    private void Apply(PrivateServerSettings settings)
    {
        _settings = settings;
        NameBox.Text = settings.Name;
        ActiveToggle.IsChecked = settings.Active;
        FriendsToggle.IsChecked = settings.FriendsAllowed;
        RenewToggle.IsChecked = settings.RenewActive;
        RenewPanel.Visibility = settings.Price > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowRenewal();
        LinkBox.Text = settings.Link;
        _users.Clear();
        foreach (PrivateServerMember user in settings.Users)
            _users.Add(user);
    }

    private void RenewToggle_Click(object sender, RoutedEventArgs e) => ShowRenewal();

    private void ShowRenewal()
    {
        if (_settings is not PrivateServerSettings settings)
            return;
        List<string> parts = [string.Format(Strings.PrivateServers_MonthlyPrice, settings.Price)];
        if (settings.Expires is DateTime expires)
        {
            string format =
                expires <= DateTime.UtcNow ? Strings.PrivateServers_Ended
                : RenewToggle.IsChecked == true ? Strings.PrivateServers_Renews
                : Strings.PrivateServers_Ends;
            parts.Add(string.Format(format, expires.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)));
        }
        RenewText.Text = string.Join("  •  ", parts);
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        LoadingBar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        ContentPanel.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy && _settings != null;
    }

    private async void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (LinkBox.Text.Length > 0 && await ClipboardService.SetTextAsync(LinkBox.Text))
            ShowStatus(Strings.Menu_FastFlagEditor_JsonCopiedToClipboard);
    }

    private async void NewLink_Click(object sender, RoutedEventArgs e)
    {
        PrivateServerSettings? settings = _settings;
        if (settings == null || _busy)
            return;
        if (
            Frontend.ShowMessageBox(
                Strings.Library_PrivateServers_Settings_NewLink_Confirm,
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo,
                MessageBoxResult.No
            ) != MessageBoxResult.Yes
        )
            return;
        SetBusy(true);
        ShowStatus(string.Empty);
        try
        {
            (string link, string error) = await RobloxServers.RenewPrivateServerLinkAsync(settings, _cts.Token);
            if (link.Length > 0)
            {
                Changed = true;
                LinkBox.Text = link;
                _settings = settings with { Link = link };
            }
            else
                ShowStatus(string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, error).Trim());
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "A new link could not be made: " + ex.Message);
            ShowStatus(string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, string.Empty).Trim());
        }
        SetBusy(false);
    }

    private void RemoveUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PrivateServerMember user })
            _users.Remove(user);
    }

    private async Task LoadFriendsAsync()
    {
        try
        {
            CancellationToken token = _cts.Token;
            RobloxChatResult<long> self = await Task.Run(() => RobloxChat.GetSelfAsync(token), token);
            if (self.Status != RobloxChatStatus.Ready)
                return;
            RobloxChatResult<List<RobloxChatUser>> friends = await Task.Run(() => RobloxChat.GetFriendsAsync(self.Value, token), token);
            if (friends.Status != RobloxChatStatus.Ready || friends.Value == null)
                return;
            List<RobloxChatUser> users = friends.Value;
            _friends = users.Select(static user => new FriendSuggestion(user.Id, user.Name, user.DisplayName, null)).ToList();
            RefreshSuggestions();
            Dictionary<long, string> heads = await Task.Run(() => RobloxChat.GetHeadshotUrlsAsync(users.Select(static user => user.Id).ToList(), token), token);
            _friends = _friends.Select(friend => heads.TryGetValue(friend.Id, out string? url) && url.Length > 0 ? friend with { Avatar = url } : friend).ToList();
            RefreshSuggestions();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The friends list could not be loaded: " + ex.Message);
        }
    }

    private void RefreshSuggestions()
    {
        string query = AddUserBox.Text.Trim().TrimStart('@');
        if (query.Length == 0 || _friends.Count == 0 || !AddUserBox.IsKeyboardFocusWithin)
        {
            SuggestPopup.IsOpen = false;
            return;
        }
        HashSet<long> added = _users.Select(static user => user.Id).ToHashSet();
        List<FriendSuggestion> matches = _friends
            .Where(friend => !added.Contains(friend.Id)
                && (friend.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || friend.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(friend => friend.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase) || friend.DisplayName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ThenBy(static friend => friend.Name, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        if (matches.Count == 0)
        {
            SuggestPopup.IsOpen = false;
            return;
        }
        long? selected = (SuggestList.SelectedItem as FriendSuggestion)?.Id;
        SuggestList.ItemsSource = matches;
        SuggestList.SelectedIndex = Math.Max(0, matches.FindIndex(friend => friend.Id == selected));
        SuggestPopup.IsOpen = true;
    }

    private void SuggestPopup_Opened(object? sender, EventArgs e)
    {
        Duration duration = new(TimeSpan.FromMilliseconds(160));
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        SuggestCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        SuggestShift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, new DoubleAnimation(-6, 0, duration) { EasingFunction = ease });
    }

    private void AddUserBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshSuggestions();
    }

    private void SuggestList_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SuggestList, source) is ListBoxItem { DataContext: FriendSuggestion friend })
            AddFriend(friend);
    }

    private void AddFriend(FriendSuggestion friend)
    {
        SuggestPopup.IsOpen = false;
        if (!_users.Any(user => user.Id == friend.Id))
            _users.Add(new PrivateServerMember(friend.Id, friend.Name, friend.DisplayName, friend.Avatar));
        AddUserBox.Text = string.Empty;
        AddUserBox.Focus();
    }

    private void AddUserBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (SuggestPopup.IsOpen && SuggestList.Items.Count > 0)
        {
            switch (e.Key)
            {
                case Key.Down:
                    SuggestList.SelectedIndex = (SuggestList.SelectedIndex + 1) % SuggestList.Items.Count;
                    SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                    e.Handled = true;
                    return;
                case Key.Up:
                    SuggestList.SelectedIndex = (SuggestList.SelectedIndex - 1 + SuggestList.Items.Count) % SuggestList.Items.Count;
                    SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                    e.Handled = true;
                    return;
                case Key.Escape:
                    SuggestPopup.IsOpen = false;
                    e.Handled = true;
                    return;
                case Key.Enter when SuggestList.SelectedItem is FriendSuggestion friend:
                    e.Handled = true;
                    AddFriend(friend);
                    return;
            }
        }
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        AddUser_Click(sender, e);
    }

    private async void AddUser_Click(object sender, RoutedEventArgs e)
    {
        string name = AddUserBox.Text.Trim().TrimStart('@');
        if (name.Length == 0 || _busy)
            return;
        SetBusy(true);
        ShowStatus(string.Empty);
        try
        {
            long id = await RobloxFriends.FindUserIdAsync(name, _cts.Token);
            if (id <= 0)
                ShowStatus(string.Format(Strings.Ui_Friends_UserNotFound, name));
            else
            {
                if (!_users.Any(user => user.Id == id))
                    _users.Add(new PrivateServerMember(id, name, string.Empty));
                AddUserBox.Text = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "A player could not be found: " + ex.Message);
            ShowStatus(string.Format(Strings.Ui_Friends_UserNotFound, name));
        }
        SetBusy(false);
        AddUserBox.Focus();
        await LoadAvatarsAsync();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        PrivateServerSettings? settings = _settings;
        if (settings == null || _busy)
            return;
        string name = NameBox.Text.Trim();
        if (name.Length == 0)
            name = settings.Name;
        bool active = ActiveToggle.IsChecked == true;
        bool friends = FriendsToggle.IsChecked == true;
        bool renew = RenewToggle.IsChecked == true;
        List<long> added = _users.Select(user => user.Id).Except(settings.Users.Select(user => user.Id)).ToList();
        List<long> removed = settings.Users.Select(user => user.Id).Except(_users.Select(user => user.Id)).ToList();
        SetBusy(true);
        ShowStatus(string.Empty);
        List<string> errors = [];
        try
        {
            if (!string.Equals(name, settings.Name, StringComparison.Ordinal) || active != settings.Active)
            {
                string error = await RobloxServers.UpdatePrivateServerAsync(settings.Id, name, active, _cts.Token);
                if (error.Length > 0)
                    errors.Add(error);
                else
                    Keep((_settings ?? settings) with { Name = name, Active = active });
            }
            if (friends != settings.FriendsAllowed || added.Count > 0 || removed.Count > 0)
            {
                string error = await RobloxServers.UpdatePrivateServerPermissionsAsync(settings, friends, added, removed, _cts.Token);
                if (error.Length > 0)
                    errors.Add(error);
                else
                    Keep((_settings ?? settings) with { FriendsAllowed = friends, Users = [.. _users] });
            }
            if (settings.Price > 0 && renew != settings.RenewActive)
            {
                string error = await RobloxServers.UpdatePrivateServerRenewalAsync(settings, renew, _cts.Token);
                if (error.Length > 0)
                    errors.Add(error);
                else
                    Keep((_settings ?? settings) with { RenewActive = renew });
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The private server settings could not be saved: " + ex.Message);
            errors.Add(string.Empty);
        }
        if (errors.Count == 0)
        {
            Close();
            return;
        }
        SetBusy(false);
        string details = string.Join(" ", errors.Where(error => error.Length > 0).Distinct());
        ShowStatus(string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, details).Trim());
    }

    private void Keep(PrivateServerSettings saved)
    {
        _settings = saved;
        Changed = true;
    }
}
