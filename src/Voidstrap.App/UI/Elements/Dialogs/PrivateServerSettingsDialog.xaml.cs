using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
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

    private bool _busy;

    public bool Changed { get; private set; }

    public PrivateServerSettingsDialog(long serverId, string title)
    {
        _serverId = serverId;
        InitializeComponent();
        if (title.Length > 0)
            Title = title;
        UsersList.ItemsSource = _users;
        Loaded += OnDialogLoaded;
        Closed += OnDialogClosed;
    }

    private async void OnDialogLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnDialogLoaded;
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
        LoadingBar.Visibility = Visibility.Collapsed;
        if (settings == null)
        {
            ShowStatus(Strings.Library_PrivateServers_Settings_LoadFailed);
            return;
        }
        Apply(settings);
        ContentPanel.Visibility = Visibility.Visible;
        SaveButton.IsEnabled = true;
    }

    private void OnDialogClosed(object? sender, EventArgs e)
    {
        Loaded -= OnDialogLoaded;
        Closed -= OnDialogClosed;
        _cts.Cancel();
    }

    private void Apply(PrivateServerSettings settings)
    {
        _settings = settings;
        NameBox.Text = settings.Name;
        ActiveToggle.IsChecked = settings.Active;
        FriendsToggle.IsChecked = settings.FriendsAllowed;
        RenewToggle.IsChecked = settings.RenewActive;
        RenewPanel.Visibility = settings.Price > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenewText.Text = settings.Expires is DateTime expires
            ? string.Format(
                settings.RenewActive ? Strings.PrivateServers_Renews : Strings.PrivateServers_Ends,
                expires.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)
            )
            : string.Empty;
        RenewText.Visibility = RenewText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LinkBox.Text = settings.Link;
        _users.Clear();
        foreach (PrivateServerMember user in settings.Users)
            _users.Add(user);
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        LoadingBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ContentPanel.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy && _settings != null;
    }

    private async void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (LinkBox.Text.Length > 0)
            await ClipboardService.SetTextAsync(LinkBox.Text);
    }

    private async void NewLink_Click(object sender, RoutedEventArgs e)
    {
        PrivateServerSettings? settings = _settings;
        if (settings == null || _busy)
            return;
        SetBusy(true);
        ShowStatus(string.Empty);
        try
        {
            (PrivateServerSettings? updated, string error) = await RobloxServers.UpdatePrivateServerAsync(
                settings.Id,
                settings.Name,
                settings.Active,
                true,
                _cts.Token
            );
            if (updated != null)
            {
                Changed = true;
                LinkBox.Text = updated.Link;
                _settings = settings with { Link = updated.Link };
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
        }
        SetBusy(false);
    }

    private void RemoveUser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PrivateServerMember user })
            _users.Remove(user);
    }

    private void AddUserBox_KeyDown(object sender, KeyEventArgs e)
    {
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
                (PrivateServerSettings? updated, string error) = await RobloxServers.UpdatePrivateServerAsync(settings.Id, name, active, false, _cts.Token);
                if (updated == null)
                    errors.Add(error);
                else
                    Changed = true;
            }
            if (friends != settings.FriendsAllowed || added.Count > 0 || removed.Count > 0)
            {
                string error = await RobloxServers.UpdatePrivateServerPermissionsAsync(settings, friends, added, removed, _cts.Token);
                if (error.Length > 0)
                    errors.Add(error);
                else
                    Changed = true;
            }
            if (settings.Price > 0 && renew != settings.RenewActive)
            {
                string error = await RobloxServers.UpdatePrivateServerRenewalAsync(settings, renew, _cts.Token);
                if (error.Length > 0)
                    errors.Add(error);
                else
                    Changed = true;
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
        Frontend.ShowMessageBox(string.Format(Strings.Library_PrivateServers_Settings_SaveFailed, details).Trim(), MessageBoxImage.Error);
        try
        {
            PrivateServerSettings? fresh = await RobloxServers.GetPrivateServerSettingsAsync(settings.Id, _cts.Token);
            if (fresh != null)
                Apply(fresh);
        }
        catch (OperationCanceledException) { }
    }
}
