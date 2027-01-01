using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Voidstrap.Core;
using Voidstrap.Platform;
using Voidstrap.Platform.Linux;
using Voidstrap.Resources;

namespace Voidstrap.UI.ViewModels.Settings;

public sealed class SoberViewModel : NotifyPropertyChangedViewModel
{
    public sealed record Choice<T>(T Value, string Display);

    public IReadOnlyList<Choice<bool?>> BooleanChoices { get; } =
    [
        new Choice<bool?>(null, Strings.Menu_Sober_Default),
        new Choice<bool?>(true, Strings.Menu_Sober_Enabled),
        new Choice<bool?>(false, Strings.Menu_Sober_Disabled)
    ];

    public IReadOnlyList<Choice<SoberGraphicsOptimizationMode?>> GraphicsChoices { get; } =
    [
        new Choice<SoberGraphicsOptimizationMode?>(null, Strings.Menu_Sober_Default),
        new Choice<SoberGraphicsOptimizationMode?>(SoberGraphicsOptimizationMode.Quality, Strings.Menu_Sober_GraphicsMode_Quality),
        new Choice<SoberGraphicsOptimizationMode?>(SoberGraphicsOptimizationMode.Balanced, Strings.Menu_Sober_GraphicsMode_Balanced),
        new Choice<SoberGraphicsOptimizationMode?>(SoberGraphicsOptimizationMode.Performance, Strings.Menu_Sober_GraphicsMode_Performance)
    ];

    public IReadOnlyList<Choice<SoberTouchMode?>> TouchChoices { get; } =
    [
        new Choice<SoberTouchMode?>(null, Strings.Menu_Sober_Default),
        new Choice<SoberTouchMode?>(SoberTouchMode.Off, Strings.Menu_Sober_TouchMode_Off),
        new Choice<SoberTouchMode?>(SoberTouchMode.On, Strings.Menu_Sober_TouchMode_On),
        new Choice<SoberTouchMode?>(SoberTouchMode.FakeOff, Strings.Menu_Sober_TouchMode_FakeOff)
    ];

    private bool _uninstalling;
    private bool _installing;
    private bool _installed;
    private bool _downloadingRoblox;
    private string? _robloxVersion;
    private string _status = Strings.Menu_Sober_Status_CheckingSober;
    private string _robloxStatus = Strings.Menu_Sober_Status_CheckingRoblox;

    public SoberViewModel()
    {
        _ = RefreshInstallationAsync();
    }

    public string InstallationStatus
    {
        get => _status;
        private set
        {
            if (string.Equals(_status, value, StringComparison.Ordinal))
                return;
            _status = value;
            OnPropertyChanged(nameof(InstallationStatus));
        }
    }

    public bool CanRunAction => !_uninstalling && !_installing && !_downloadingRoblox;

    public string ActionLabel => _installing ? Strings.Menu_Sober_Action_Installing : _uninstalling ? Strings.Menu_Sober_Action_Removing : _installed ? Strings.Menu_Sober_Action_Uninstall : Strings.Menu_Sober_Action_Install;

    public Wpf.Ui.Common.ControlAppearance ActionAppearance => _installed
        ? Wpf.Ui.Common.ControlAppearance.Danger
        : Wpf.Ui.Common.ControlAppearance.Primary;

    public ICommand RunActionCommand => new RelayCommand(RunAction);

    private void RunAction()
    {
        if (!CanRunAction)
            return;
        if (_installed)
            UninstallSober();
        else
            _ = InstallSoberAsync(false);
    }

    private async Task<bool> InstallSoberAsync(bool thenDownloadRoblox)
    {
        if (_installing)
            return false;

        _installing = true;
        RefreshUninstallState();
        InstallationStatus = Strings.Menu_Sober_Status_InstallingSober;
        bool installed = false;
        try
        {
            Voidstrap.Platform.OperationResult result = await new Voidstrap.Platform.Linux.LinuxSoberInstaller(new Voidstrap.Core.SystemProcessService())
                .InstallAsync(report: ReportSoberInstall)
                .ConfigureAwait(true);
            installed = result.Succeeded;
            App.Logger.Write(installed ? LogSeverity.Info : LogSeverity.Warning, "SoberViewModel::Install", installed ? "Sober was installed" : "Sober could not be installed: " + result.Failure?.Message);
            if (!installed)
            {
                Frontend.ShowMessageBox(
                    result.Failure?.Message ?? Strings.Menu_Sober_Status_InstallFailed,
                    MessageBoxImage.Error,
                    MessageBoxButton.OK);
            }
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("SoberViewModel::Install", ex);
        }
        finally
        {
            _installing = false;
            await RefreshInstallationAsync().ConfigureAwait(true);
        }

        if (installed && _installed && (thenDownloadRoblox || _robloxVersion is null))
            DownloadRoblox();
        return installed;
    }

    private void ReportSoberInstall(string message)
    {
        Application.Current?.Dispatcher.BeginInvoke(new Action<string>(SetSoberInstallStatus), message);
    }

    private void SetSoberInstallStatus(string message)
    {
        if (_installing)
            InstallationStatus = message;
    }

    public string RobloxStatus
    {
        get => _robloxStatus;
        private set
        {
            if (string.Equals(_robloxStatus, value, StringComparison.Ordinal))
                return;
            _robloxStatus = value;
            OnPropertyChanged(nameof(RobloxStatus));
        }
    }

    public bool CanDownloadRoblox => !_uninstalling && !_installing && !_downloadingRoblox && _robloxVersion is null;

    public string RobloxActionLabel => _downloadingRoblox ? Strings.Menu_Sober_Action_Downloading : _robloxVersion is not null ? Strings.Menu_Sober_Action_Downloaded : Strings.Menu_Sober_Action_DownloadNow;

    public ICommand DownloadRobloxCommand => new RelayCommand(DownloadRoblox);

    private void RefreshRobloxState()
    {
        _robloxVersion = _installed ? LinuxSoberRuntimeProvider.GetInstalledRobloxVersion() : null;
        if (!_downloadingRoblox)
        {
            RobloxStatus = !_installed
                ? Strings.Menu_Sober_Status_NotInstalledDownload
                : _robloxVersion is not null
                    ? string.Format(Strings.Menu_Sober_Status_RobloxReady, _robloxVersion)
                    : Strings.Menu_Sober_Status_RobloxNotDownloaded;
        }
        OnPropertyChanged(nameof(CanDownloadRoblox));
        OnPropertyChanged(nameof(RobloxActionLabel));
    }

    private void DownloadRoblox()
    {
        if (!CanDownloadRoblox)
            return;
        if (!_installed)
        {
            _ = InstallSoberAsync(true);
            return;
        }
        _downloadingRoblox = true;
        RefreshUninstallState();
        RobloxStatus = Strings.Menu_Sober_Status_OpeningSoberDownload;
        RefreshRobloxState();
        _ = RunRobloxDownloadAsync();
    }

    private async Task RunRobloxDownloadAsync()
    {
        bool downloaded = false;
        try
        {
            downloaded = await LinuxSoberRuntimeProvider.TryDownloadRobloxPackageAsync(CancellationToken.None, ReportRobloxDownload).ConfigureAwait(true);
            App.Logger.Write(downloaded ? LogSeverity.Info : LogSeverity.Warning, "SoberViewModel::RunRobloxDownloadAsync", downloaded ? "Roblox finished downloading in Sober" : "Roblox did not finish downloading in Sober");
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("SoberViewModel::RunRobloxDownloadAsync", ex);
        }
        finally
        {
            _downloadingRoblox = false;
            RefreshUninstallState();
            RefreshRobloxState();
            if (!downloaded && _robloxVersion is null)
                RobloxStatus = Strings.Menu_Sober_Status_DownloadIncomplete;
        }
    }

    private void ReportRobloxDownload(string message)
    {
        Application.Current?.Dispatcher.BeginInvoke(new Action<string>(SetRobloxStatus), message);
    }

    private void SetRobloxStatus(string message)
    {
        if (_downloadingRoblox)
            RobloxStatus = message;
    }

    public string UninstallDescription => InstallationStatus;

    private async Task RefreshInstallationAsync()
    {
        try
        {
            SoberInstallationState state = await Task.Run(() => new Voidstrap.Platform.Linux.LinuxSoberInstaller(new Voidstrap.Core.SystemProcessService())
                .DetectAsync())
                .ConfigureAwait(true);

            _installed = state.Status == SoberInstallationStatus.Installed;
            InstallationStatus = DescribeInstallation(state);
            RefreshRobloxState();
        }
        catch (Exception ex)
        {
            _installed = false;
            InstallationStatus = string.Format(Strings.Menu_Sober_Status_DetectFailed, ex.Message);
        }
        finally
        {
            RefreshUninstallState();
        }
    }

    private static string DescribeInstallation(SoberInstallationState state)
    {
        if (state.Scope is null)
            return state.Message;
        string text = string.Format(
            state.Scope == "--user" ? Strings.Ui_LinuxLaunch_SoberForUser : Strings.Ui_LinuxLaunch_SoberForSystem,
            state.Version is null ? "Sober" : "Sober " + state.Version
        );
        return state.HasSecondCopy ? text + "\n" + Strings.Ui_LinuxLaunch_SoberSecondCopy : text;
    }

    private void RefreshUninstallState()
    {
        OnPropertyChanged(nameof(CanRunAction));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(ActionAppearance));
        OnPropertyChanged(nameof(UninstallDescription));
        OnPropertyChanged(nameof(CanDownloadRoblox));
    }

    private void UninstallSober()
    {
        if (_uninstalling)
            return;

        MessageBoxResult answer = Frontend.ShowMessageBox(
            Strings.Menu_Sober_Status_ConfirmRemove,
            MessageBoxImage.Warning,
            MessageBoxButton.YesNo);

        if (answer != MessageBoxResult.Yes)
            return;

        _uninstalling = true;
        RefreshUninstallState();
        InstallationStatus = Strings.Menu_Sober_Status_RemovingSober;

        _ = RunUninstallAsync();
    }

    private async Task RunUninstallAsync()
    {
        try
        {
            Voidstrap.Platform.OperationResult result = await new Voidstrap.Platform.Linux.LinuxSoberInstaller(new Voidstrap.Core.SystemProcessService())
                .UninstallAsync()
                .ConfigureAwait(true);

            Frontend.ShowMessageBox(
                result.Succeeded ? Strings.Menu_Sober_Status_Removed : result.Failure?.Message ?? Strings.Menu_Sober_Status_RemoveFailed,
                result.Succeeded ? MessageBoxImage.Information : MessageBoxImage.Error,
                MessageBoxButton.OK);
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("SoberViewModel::Uninstall", ex);
        }
        finally
        {
            _uninstalling = false;
            await RefreshInstallationAsync().ConfigureAwait(true);
        }
    }

    public bool AutoFullscreen
    {
        get => App.Settings.Prop.SoberAutoFullscreen;
        set
        {
            if (App.Settings.Prop.SoberAutoFullscreen == value)
                return;

            App.Settings.Prop.SoberAutoFullscreen = value;
            OnPropertyChanged(nameof(AutoFullscreen));
        }
    }

    public bool PreferXWayland
    {
        get => App.Settings.Prop.SoberPreferXWayland;
        set
        {
            if (App.Settings.Prop.SoberPreferXWayland == value)
                return;

            App.Settings.Prop.SoberPreferXWayland = value;
            OnPropertyChanged(nameof(PreferXWayland));
        }
    }

    public string Launcher
    {
        get => App.Settings.Prop.SoberLauncher;
        set
        {
            string resolved = (value ?? string.Empty).Trim();
            if (string.Equals(App.Settings.Prop.SoberLauncher, resolved, StringComparison.Ordinal))
                return;

            App.Settings.Prop.SoberLauncher = resolved;
            OnPropertyChanged(nameof(Launcher));
        }
    }

    public IReadOnlyList<Choice<int>> SharpnessChoices { get; } =
    [
        new Choice<int>(0, Strings.Menu_Mocktail_Choice_Off),
        new Choice<int>(30, Strings.Menu_Mocktail_Sharpness_Light),
        new Choice<int>(50, Strings.Menu_Mocktail_Sharpness_Medium),
        new Choice<int>(75, Strings.Menu_Mocktail_Sharpness_Strong),
        new Choice<int>(100, Strings.Menu_Mocktail_Sharpness_Maximum)
    ];

    public Choice<int> SharpnessChoice
    {
        get
        {
            int current = App.Settings.Prop.SoberSharpness;

            foreach (Choice<int> choice in SharpnessChoices)
            {
                if (choice.Value == current)
                    return choice;
            }

            return SharpnessChoices[0];
        }
        set
        {
            int resolved = value?.Value ?? 0;

            if (App.Settings.Prop.SoberSharpness == resolved)
                return;

            App.Settings.Prop.SoberSharpness = resolved;
            OnPropertyChanged(nameof(SharpnessChoice));
        }
    }

    public Choice<bool?> AllowGamepadPermissionChoice
    {
        get => ResolveChoice(BooleanChoices, AllowGamepadPermission);
        set => AllowGamepadPermission = value?.Value;
    }

    public Choice<bool?> CloseOnLeaveChoice
    {
        get => ResolveChoice(BooleanChoices, CloseOnLeave);
        set => CloseOnLeave = value?.Value;
    }



    public Choice<bool?> EnableGameModeChoice
    {
        get => ResolveChoice(BooleanChoices, EnableGameMode);
        set => EnableGameMode = value?.Value;
    }

    public Choice<bool?> EnableHiDpiChoice
    {
        get => ResolveChoice(BooleanChoices, EnableHiDpi);
        set => EnableHiDpi = value?.Value;
    }

    public Choice<bool?> EnableMobileHomeScreenChoice
    {
        get => ResolveChoice(BooleanChoices, EnableMobileHomeScreen);
        set => EnableMobileHomeScreen = value?.Value;
    }

    public Choice<SoberGraphicsOptimizationMode?> GraphicsOptimizationModeChoice
    {
        get => ResolveChoice(GraphicsChoices, GraphicsOptimizationMode);
        set => GraphicsOptimizationMode = value?.Value;
    }


    public Choice<SoberTouchMode?> TouchModeChoice
    {
        get => ResolveChoice(TouchChoices, TouchMode);
        set => TouchMode = value?.Value;
    }

    public Choice<bool?> UseConsoleExperienceChoice
    {
        get => ResolveChoice(BooleanChoices, UseConsoleExperience);
        set => UseConsoleExperience = value?.Value;
    }

    public Choice<bool?> UseLibsecretChoice
    {
        get => ResolveChoice(BooleanChoices, UseLibsecret);
        set => UseLibsecret = value?.Value;
    }

    public Choice<bool?> UseOpenGlChoice
    {
        get => ResolveChoice(BooleanChoices, UseOpenGl);
        set => UseOpenGl = value?.Value;
    }

    private static Choice<T> ResolveChoice<T>(IReadOnlyList<Choice<T>> choices, T value)
    {
        foreach (Choice<T> choice in choices)
        {
            if (EqualityComparer<T>.Default.Equals(choice.Value, value))
                return choice;
        }

        return choices[0];
    }

    public bool? AllowGamepadPermission
    {
        get => App.Settings.Prop.SoberAllowGamepadPermission;
        set => SetValue(App.Settings.Prop.SoberAllowGamepadPermission, value, updated => App.Settings.Prop.SoberAllowGamepadPermission = updated);
    }

    public bool? CloseOnLeave
    {
        get => App.Settings.Prop.SoberCloseOnLeave;
        set => SetValue(App.Settings.Prop.SoberCloseOnLeave, value, updated => App.Settings.Prop.SoberCloseOnLeave = updated);
    }



    public bool? EnableGameMode
    {
        get => App.Settings.Prop.SoberEnableGameMode;
        set => SetValue(App.Settings.Prop.SoberEnableGameMode, value, updated => App.Settings.Prop.SoberEnableGameMode = updated);
    }

    public bool? EnableHiDpi
    {
        get => App.Settings.Prop.SoberEnableHiDpi;
        set => SetValue(App.Settings.Prop.SoberEnableHiDpi, value, updated => App.Settings.Prop.SoberEnableHiDpi = updated);
    }

    public bool? EnableMobileHomeScreen
    {
        get => App.Settings.Prop.SoberEnableMobileHomeScreen;
        set => SetValue(App.Settings.Prop.SoberEnableMobileHomeScreen, value, updated => App.Settings.Prop.SoberEnableMobileHomeScreen = updated);
    }

    public SoberGraphicsOptimizationMode? GraphicsOptimizationMode
    {
        get => App.Settings.Prop.SoberGraphicsOptimizationMode;
        set => SetValue(App.Settings.Prop.SoberGraphicsOptimizationMode, value, updated => App.Settings.Prop.SoberGraphicsOptimizationMode = updated);
    }


    public SoberTouchMode? TouchMode
    {
        get => App.Settings.Prop.SoberTouchMode;
        set => SetValue(App.Settings.Prop.SoberTouchMode, value, updated => App.Settings.Prop.SoberTouchMode = updated);
    }

    public bool? UseConsoleExperience
    {
        get => App.Settings.Prop.SoberUseConsoleExperience;
        set => SetValue(App.Settings.Prop.SoberUseConsoleExperience, value, updated => App.Settings.Prop.SoberUseConsoleExperience = updated);
    }

    public bool? UseLibsecret
    {
        get => App.Settings.Prop.SoberUseLibsecret;
        set => SetValue(App.Settings.Prop.SoberUseLibsecret, value, updated => App.Settings.Prop.SoberUseLibsecret = updated);
    }

    public bool? UseOpenGl
    {
        get => App.Settings.Prop.SoberUseOpenGl;
        set => SetValue(App.Settings.Prop.SoberUseOpenGl, value, updated => App.Settings.Prop.SoberUseOpenGl = updated);
    }

    private void SetValue<T>(T current, T value, Action<T> apply, [System.Runtime.CompilerServices.CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        apply(value);
        App.Settings.SaveDeferred();
        OnPropertyChanged(propertyName);
    }
}
