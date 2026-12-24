using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Controls;

public enum ProfileKind
{
    Settings,
    Global,
}

public partial class ProfilesExpander : UserControl
{
    private bool _busy;

    public ProfilesExpander()
    {
        InitializeComponent();
        BindTitle();
    }

    public ProfileKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            BindTitle();
        }
    }

    private ProfileKind _kind;

    public event EventHandler? Applied;

    private bool IsGlobal => Kind == ProfileKind.Global;

    private string DirectoryPath => IsGlobal ? GlobalSettingsProfiles.DirectoryPath : SettingsProfiles.DirectoryPath;

    private void BindTitle()
    {
        string key = IsGlobal ? nameof(Strings.GlobalProfiles_Title) : nameof(Strings.SettingsProfiles_Title);
        ProfilesRoot.SetBinding(HeaderedContentControl.HeaderProperty, new Binding($"[{key}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay });
    }

    private void OnProfilesExpanded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.OriginalSource) || _busy)
            return;
        try
        {
            RefreshProfiles();
        }
        catch (Exception ex)
        {
            ShowProfileError(ex);
        }
    }

    private void RefreshProfiles(string status = "")
    {
        ProfileList.ItemsSource = SettingsProfiles.List(DirectoryPath);
        ShowStatus(status);
    }

    private void ShowStatus(string status)
    {
        ProfileStatus.Text = status;
        ProfileStatus.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnProfileNameChanged(object sender, TextChangedEventArgs e)
    {
        SaveProfileButton?.IsEnabled = !string.IsNullOrWhiteSpace(ProfileName.Text);
    }

    private void OnProfileNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !SaveProfileButton.IsEnabled)
            return;
        e.Handled = true;
        SaveProfile_Click(sender, e);
    }

    private void SetBusy(bool busy, Window? owner)
    {
        _busy = busy;
        ProfilesPanel.IsEnabled = !busy;
        if (owner != null)
            owner.IsEnabled = !busy;
    }

    private async void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        Window? owner = Window.GetWindow(this);
        try
        {
            string name = ProfileName.Text.Trim();
            string path = SettingsProfiles.GetPath(DirectoryPath, name);
            if (
                File.Exists(path)
                && Frontend.ShowMessageBox(
                    string.Format(Strings.SettingsProfiles_Overwrite, name),
                    MessageBoxImage.Question,
                    MessageBoxButton.YesNo
                ) != MessageBoxResult.Yes
            )
                return;
            SetBusy(true, owner);
            if (IsGlobal)
            {
                if (DataContext is GBSEditorViewModel global)
                    global.Flush();
                GlobalSettingsProfiles.Save(name);
            }
            else
            {
                if (owner?.DataContext is MainWindowViewModel mainViewModel && !await mainViewModel.TrySaveSettingsAsync(false))
                    return;
                App.Settings.RefreshFromDisk();
                SettingsProfiles.Save(name);
            }
            ProfileName.Text = string.Empty;
            RefreshProfiles(string.Format(Strings.SettingsProfiles_SavedStatus, name));
        }
        catch (Exception ex)
        {
            SetBusy(false, owner);
            ShowProfileError(ex);
        }
        finally
        {
            SetBusy(false, owner);
        }
    }

    private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not FrameworkElement { DataContext: string name })
            return;
        Window? owner = Window.GetWindow(this);
        try
        {
            string confirm = IsGlobal ? Strings.GlobalProfiles_ApplyConfirm : Strings.SettingsProfiles_ApplyConfirm;
            if (
                Frontend.ShowMessageBox(string.Format(confirm, name), MessageBoxImage.Question, MessageBoxButton.YesNo)
                != MessageBoxResult.Yes
            )
                return;
            SetBusy(true, owner);
            if (IsGlobal)
                await ApplyGlobalAsync(name);
            else
                await ApplySettingsAsync(name);
        }
        catch (Exception ex)
        {
            SetBusy(false, owner);
            ShowProfileError(ex);
        }
        finally
        {
            SetBusy(false, owner);
        }
    }

    private async Task ApplyGlobalAsync(string name)
    {
        GlobalSettingsProfiles.Profile profile = await Task.Run(() => GlobalSettingsProfiles.Read(name));
        GBSEditorViewModel? global = DataContext as GBSEditorViewModel;
        global?.Flush();
        GlobalSettingsProfiles.Apply(profile);
        global?.Reload();
        Applied?.Invoke(this, EventArgs.Empty);
        ShowStatus(string.Format(Strings.GlobalProfiles_Applied, name));
    }

    private async Task ApplySettingsAsync(string name)
    {
        SettingsProfiles.Profile profile = await Task.Run(() => SettingsProfiles.Read(name));
        if (!IsLoaded)
            return;
        SettingsProfiles.Apply(profile);
        App.PendingSettingTasks.Clear();
        RestartNotificationService.ClearAll();
        Applied?.Invoke(this, EventArgs.Empty);
        if (!App.RestartApplication(["-settings", "-elevatedwait", Environment.ProcessId.ToString()], closeRuntime: false))
        {
            RestartNotificationService.Require(
                "settingsProfile",
                Strings.SettingsProfiles_Title,
                Strings.SettingsProfiles_RestartFailed,
                Strings.SettingsProfiles_Restart,
                RestartTarget.Application
            );
            ShowStatus(Strings.SettingsProfiles_RestartFailed);
        }
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not FrameworkElement { DataContext: string name })
            return;
        try
        {
            if (
                Frontend.ShowMessageBox(
                    string.Format(Strings.SettingsProfiles_DeleteConfirm, name),
                    MessageBoxImage.Question,
                    MessageBoxButton.YesNo
                ) != MessageBoxResult.Yes
            )
                return;
            SettingsProfiles.Delete(DirectoryPath, name);
            RefreshProfiles(string.Format(Strings.SettingsProfiles_Deleted, name));
        }
        catch (Exception ex)
        {
            ShowProfileError(ex);
        }
    }

    private void OpenProfilesFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!PlatformShell.TryOpenFolder(DirectoryPath))
            ShowProfileError(new DirectoryNotFoundException(DirectoryPath));
    }

    private void ShowProfileError(Exception ex)
    {
        App.Logger.WriteException("SettingsProfiles", ex);
        Frontend.ShowMessageBox(string.Format(Strings.SettingsProfiles_Error, ex.Message), MessageBoxImage.Warning);
    }
}
