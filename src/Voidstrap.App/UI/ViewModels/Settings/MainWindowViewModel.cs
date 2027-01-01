using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Enums;
using Voidstrap.Models.SettingTasks.Base;
using Voidstrap.Resources;

namespace Voidstrap.UI.ViewModels.Settings;

public class MainWindowViewModel : NotifyPropertyChangedViewModel
{
    public EventHandler? RequestSaveNoticeEvent;

    public EventHandler? RequestSaveLaunchNoticeEvent;

    public EventHandler? RequestCloseWindowEvent;

    public string AppVersion => Assembly.GetExecutingAssembly().GetName().Version!.ToString();

    public ICommand OpenAboutCommand => new RelayCommand(OpenAbout);

    public ICommand SaveSettingsCommand => new AsyncRelayCommand(SaveSettingsAsync);

    public ICommand SaveAndLaunchSettingsCommand => new AsyncRelayCommand(SaveAndLaunchSettingsAsync);

    public ICommand CloseWindowCommand => new RelayCommand(CloseWindow);

    public bool TestModeEnabled
    {
        get
        {
            return App.LaunchSettings.TestModeFlag.Active;
        }
        set
        {
            if (value == App.LaunchSettings.TestModeFlag.Active)
            {
                return;
            }
            if (value && !App.State.Prop.TestModeWarningShown)
            {
                if (Frontend.ShowMessageBox(Strings.Menu_TestMode_Prompt, MessageBoxImage.Asterisk, MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                {
                    RestoreTestModeToggle();
                    return;
                }
                App.State.Prop.TestModeWarningShown = true;
                App.State.Save();
            }
            App.LaunchSettings.TestModeFlag.Active = value;
            App.Logger.WriteLine("MainWindowViewModel::TestMode", value ? "Test mode enabled" : "Test mode disabled");
            OnPropertyChanged(nameof(TestModeEnabled));
        }
    }


    private void RestoreTestModeToggle()
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            OnPropertyChanged(nameof(TestModeEnabled));
            return;
        }
        dispatcher.BeginInvoke(new Action(() => OnPropertyChanged(nameof(TestModeEnabled))), DispatcherPriority.DataBind);
    }


    public bool LaunchDropdownOnRight
    {
        get => App.Settings.Prop.LaunchDropdownOnRight;
        set
        {
            if (App.Settings.Prop.LaunchDropdownOnRight == value)
                return;
            App.Settings.Prop.LaunchDropdownOnRight = value;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(LaunchDropdownOnRight));
        }
    }

    public int SelectedLaunchModeIndex
    {
        get
        {
            return (App.Settings.Prop.LaunchSelectionIndex == 1) ? 1 : 0;
        }
        set
        {
            int num = ((value == 1) ? 1 : 0);
            if (App.Settings.Prop.LaunchSelectionIndex != num)
            {
                App.Settings.Prop.LaunchSelectionIndex = num;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(SelectedLaunchModeIndex));
                OnPropertyChanged(nameof(SelectedLaunchTargetName));
            }
        }
    }

    public string SelectedLaunchClient
    {
        get
        {
            return StoredLaunchClient;
        }
        set
        {
            string newValue = value ?? "";
            if ((App.Settings.Prop.LaunchSelectedClient ?? "") != newValue)
            {
                App.Settings.Prop.LaunchSelectedClient = newValue;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(SelectedLaunchClient));
                OnPropertyChanged(nameof(SelectedLaunchTargetName));
            }
        }
    }

    public static string StoredLaunchClient => App.Settings.Prop.LaunchSelectedClient ?? "";

    public string SelectedLaunchTargetName
    {
        get
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                Voidstrap.Enums.LaunchMode mode = SelectedLaunchModeIndex == 1
                    ? Voidstrap.Enums.LaunchMode.Studio
                    : Voidstrap.Enums.LaunchMode.Player;
                if (Voidstrap.Utility.LinuxRuntimeChoice.UsesRosemary(mode))
                    return "Rosemary";
                if (Voidstrap.Utility.LinuxRuntimeChoice.UsesMocktail(mode))
                    return "Mocktail";
                return SelectedLaunchModeIndex == 1 ? "Vinegar" : "Sober";
            }
            string code = SelectedLaunchClient;
            if (IsSteamVrSelection(code))
                return Strings.Vr_Title;
            if (SelectedLaunchModeIndex == 1)
                return "Roblox Studio";
            return App.Settings.Prop.UseVng && Voidstrap.Utility.Platform.IsWindows ? Strings.Vng_Title : "Roblox";
        }
    }

    public void RefreshLaunchTargetName() => OnPropertyChanged(nameof(SelectedLaunchTargetName));

    public new event PropertyChangedEventHandler? PropertyChanged;

    private void OpenAbout()
    {
        new Voidstrap.UI.Elements.About.MainWindow().ShowOwnedDialog();
    }

    private void CloseWindow()
    {
        RequestCloseWindowEvent?.Invoke(this, EventArgs.Empty);
    }

    private async Task SaveSettingsAsync()
    {
        await TrySaveSettingsAsync(true);
    }

    public async Task<bool> TrySaveSettingsAsync(bool showNotice, bool showErrors = true)
    {
        try
        {
            App.Settings.SaveDeferred();
            App.State.Save();
            App.FastFlags.SaveDeferred();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MainWindowViewModel::SaveSettings", ex);
            if (showErrors)
            {
                Frontend.ShowMessageBox("Settings could not be saved. Check the logs and try again.", MessageBoxImage.Warning);
            }
            return false;
        }
        int failedTasks = 0;
        foreach (KeyValuePair<string, BaseTask> pendingSettingTask in App.PendingSettingTasks.ToArray())
        {
            BaseTask value = pendingSettingTask.Value;
            if (!value.Changed)
            {
                App.PendingSettingTasks.Remove(pendingSettingTask.Key);
                continue;
            }
            try
            {
                App.Logger.WriteLine("MainWindowViewModel::SaveSettings", $"Executing pending task '{value}'");
                await Task.Run(value.ExecuteAsync);
                App.PendingSettingTasks.Remove(pendingSettingTask.Key);
            }
            catch (Exception ex)
            {
                failedTasks++;
                App.Logger.WriteException("MainWindowViewModel::SaveSettings", ex);
            }
        }
        if (failedTasks > 0)
        {
            if (showErrors)
            {
                Frontend.ShowMessageBox("Some settings could not be saved. Check the logs and try again.", MessageBoxImage.Warning);
            }
            return false;
        }
        if (showNotice)
        {
            RequestSaveNoticeEvent?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    public async Task SaveAndLaunchSettingsAsync()
    {
        if (!await TrySaveSettingsAsync(false))
            return;
        RequestSaveLaunchNoticeEvent?.Invoke(this, EventArgs.Empty);
        if (!IsSteamVrSelection(SelectedLaunchClient))
        {
            LaunchMode mode = SelectedLaunchModeIndex == 1 ? LaunchMode.Studio : LaunchMode.Player;
            await Voidstrap.Utility.LaunchTargetUpdates.UpdateFlatpakIfNeededAsync(mode);
            Voidstrap.Utility.LaunchTargetUpdates.Clear(mode);
        }
        LaunchSelectedTarget();
    }

    public async Task LaunchForTestModeAsync()
    {
        if (!await TrySaveSettingsAsync(false, false))
        {
            App.Logger.WriteWarning("MainWindowViewModel::LaunchForTestMode", "Settings could not be saved, continuing the test mode launch with what was stored");
        }
        try
        {
            App.Settings.FlushDeferred();
            App.State.FlushDeferred();
            App.FastFlags.FlushDeferred();
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("MainWindowViewModel::LaunchForTestMode", ex);
        }
        LaunchSelectedTarget();
    }

    private void LaunchSelectedTarget()
    {
        LaunchTarget(SelectedLaunchClient, SelectedLaunchModeIndex == 1);
    }

    public static void LaunchTarget(string code, bool studio)
    {
        if (IsSteamVrSelection(code))
        {
            LaunchSteamVr();
            return;
        }
        if (!studio)
            Voidstrap.Integrations.SteamVr.RestoreDesktop();
        LaunchHandler.LaunchRoblox(studio ? LaunchMode.Studio : LaunchMode.Player);
    }

    private static bool IsSteamVrSelection(string code)
    {
        return Voidstrap.Integrations.SteamVr.IsSupported && string.Equals(code, App.SteamVrLaunchClientCode, StringComparison.Ordinal);
    }

    private static void LaunchSteamVr()
    {
        const string LOG_IDENT = "MainWindowViewModel::LaunchSteamVr";
        Voidstrap.Integrations.SteamVr.Install? install = Voidstrap.Integrations.SteamVr.Find();
        if (install == null)
        {
            Frontend.ShowMessageBox(Strings.Vr_NotInstalled, MessageBoxImage.Warning);
            return;
        }
        if (
            Voidstrap.Integrations.SteamVr.PrefersVulkan()
            && Frontend.ShowMessageBox(Strings.Vr_VulkanWarning, MessageBoxImage.Warning, MessageBoxButton.YesNo) != MessageBoxResult.Yes
        )
            return;
        if (!Voidstrap.Integrations.SteamVr.PrepareLaunch(install))
            App.Logger.WriteLine(LOG_IDENT, "Continuing without starting SteamVR first");
        LaunchHandler.LaunchRoblox(LaunchMode.Player);
    }

    protected new bool SetProperty<T>(ref T field, T newValue, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, newValue))
        {
            return false;
        }
        field = newValue;
        this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName ?? throw new ArgumentNullException(nameof(propertyName))));
        return true;
    }
}
