using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Voidstrap.Extensions;
using Voidstrap.Integrations;
using Voidstrap.Models;
using Voidstrap.Resources;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.Utility;

namespace Voidstrap.UI.ViewModels.Settings;

public class IntegrationsViewModel : NotifyPropertyChangedViewModel, IDisposable
{
    public sealed record LinuxPlayerRuntimeOption(string Key, string Display);

    public class RpcIdleIconOption
    {
        public string Key { get; set; } = "";

        public string Name { get; set; } = "";

        public override string ToString()
        {
            return Name;
        }
    }

    private readonly ActivityWatcher _watcher;
    private readonly bool _ownsWatcher;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private bool _disposed;

    private CustomIntegration? _selectedCustomIntegration;

    public ICommand AddIntegrationCommand => new RelayCommand(AddIntegration);

    public ICommand DeleteIntegrationCommand => new RelayCommand(DeleteIntegration);

    public ICommand BrowseIntegrationLocationCommand => new RelayCommand(BrowseIntegrationLocation);

    public ICommand OpenHistoryWindowCommand { get; }

    public ICommand MusicWindowCommand { get; }

    private IAsyncRelayCommand StartSpotifyEngineCommand { get; }

    private ICommand StopSpotifyEngineCommand { get; }

    public ICommand GrantSnapTapAccessCommand { get; }

    public ICommand AddToSteamCommand { get; }

    private bool _addingToSteam;

    public Visibility SteamShortcutVisibility =>
        Voidstrap.Utility.Platform.IsLinux && Voidstrap.Utility.LinuxSteamIntegration.IsSteamInstalled
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string SteamShortcutDescription =>
        Voidstrap.Platform.Linux.LinuxSteamOS.Current.IsGameMode
            ? Strings.Ui_Integrations_SteamShortcut_GameModeDescription
            : Strings.Ui_Integrations_SteamShortcut_DesktopDescription;

    private Voidstrap.Platform.Linux.LinuxInputAccessState _snapTapAccess = Voidstrap.Platform.Linux.LinuxInputAccessState.Ready;

    private bool _enableSnapTapAfterGrant;

    public Visibility SnapTapAccessVisibility =>
        Voidstrap.Utility.Platform.IsMacOS
        || (Voidstrap.Utility.Platform.UsesLinuxHost && _snapTapAccess != Voidstrap.Platform.Linux.LinuxInputAccessState.Ready)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string SnapTapAccessDescription =>
        Voidstrap.Utility.Platform.IsMacOS
            ? Voidstrap.Platform.MacOS.MacOSInputAccess.IsGrantedWithoutPrompt
                ? Strings.Ui_Integrations_SnapTapAccess_MacGranted
                : Strings.Ui_Integrations_SnapTapAccess_MacDenied
            : string.Format(
                Strings.Ui_Integrations_SnapTapAccess_LinuxHint,
                Voidstrap.KeyRouting.LinuxSnapTap.DescribeAccess(_snapTapAccess));

    private SoberViewModel? _sober;
    private VinegarViewModel? _vinegar;
    private RosemaryViewModel? _rosemary;
    private MocktailViewModel? _mocktail;

    public SoberViewModel Sober => _sober ??= new SoberViewModel();

    public VinegarViewModel Vinegar => _vinegar ??= new VinegarViewModel();

    public RosemaryViewModel Rosemary => _rosemary ??= new RosemaryViewModel();

    public MocktailViewModel Mocktail => _mocktail ??= new MocktailViewModel();

    public IReadOnlyList<LinuxPlayerRuntimeOption> LinuxPlayerRuntimeOptions
    {
        get
        {
            List<LinuxPlayerRuntimeOption> options =
            [
                new(LinuxRuntimeChoice.Sober, Strings.Menu_Sober_Title),
                new(LinuxRuntimeChoice.Rosemary, Strings.Menu_Rosemary_Title),
            ];
            if (Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsSupportedHost)
                options.Add(new(LinuxRuntimeChoice.Mocktail, Strings.Menu_Mocktail_Title));
            return options;
        }
    }

    public string LinuxPlayerRuntime
    {
        get => LinuxRuntimeChoice.PlayerRuntime;
        set
        {
            if (string.Equals(value, LinuxRuntimeChoice.PlayerRuntime, StringComparison.OrdinalIgnoreCase))
                return;
            LinuxRuntimeChoice.Select(Voidstrap.Enums.LaunchMode.Player, value);
            OnPropertyChanged(nameof(LinuxPlayerRuntime));
        }
    }

    public bool DuckRobloxAudio
    {
        get { return App.Settings.Prop.DuckRobloxAudioOnUnfocus; }
        set
        {
            if (App.Settings.Prop.DuckRobloxAudioOnUnfocus == value)
            {
                return;
            }
            SettingChangeResult result = SettingChangeNotifier.Try(
                "IntegrationsViewModel::DuckRobloxAudio",
                "The Roblox audio setting could not be changed.",
                () =>
                {
                    if (value)
                    {
                        if (!Integrations.AudioDucker.Start())
                        {
                            throw new InvalidOperationException("Audio ducking could not start");
                        }
                    }
                    else
                    {
                        Integrations.AudioDucker.Stop();
                        Integrations.AudioDucker.MarkResetOnNextLaunch();
                    }
                }
            );
            if (!result.Success)
            {
                OnPropertyChanged(nameof(DuckRobloxAudio));
                return;
            }
            App.Settings.Prop.DuckRobloxAudioOnUnfocus = value;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(DuckRobloxAudio));
        }
    }

    public bool HeadsetLoudness
    {
        get { return App.Settings.Prop.EnableHeadsetLoudness; }
        set
        {
            if (App.Settings.Prop.EnableHeadsetLoudness == value)
            {
                return;
            }
            SettingChangeResult result = SettingChangeNotifier.Try(
                "IntegrationsViewModel::HeadsetLoudness",
                "The headset audio setting could not be changed.",
                () =>
                {
                    if (value)
                    {
                        if (!Integrations.HeadsetAudio.Start())
                        {
                            throw new InvalidOperationException("Headset audio could not start");
                        }
                    }
                    else
                    {
                        Integrations.HeadsetAudio.Stop();
                    }
                }
            );
            if (!result.Success)
            {
                OnPropertyChanged(nameof(HeadsetLoudness));
                return;
            }
            App.Settings.Prop.EnableHeadsetLoudness = value;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(HeadsetLoudness));
        }
    }

    public bool MusicDucking
    {
        get => App.Settings.Prop.MusicDucking;
        set
        {
            if (App.Settings.Prop.MusicDucking == value)
                return;
            App.Settings.Prop.MusicDucking = value;
            SaveAppSetting(nameof(MusicDucking));
        }
    }

    public bool MusicDuckingLinuxNotice =>
        Voidstrap.Utility.Platform.UsesLinuxHost && !Voidstrap.Platform.Linux.LinuxAudioLevelMeter.IsAvailable;

    public IReadOnlyList<ChoiceOption<MusicDuckingMode>> MusicDuckingModes { get; } =
        [
            new(MusicDuckingMode.Lower, () => Strings.Ui_MusicDucking_Lower),
            new(MusicDuckingMode.Raise, () => Strings.Ui_MusicDucking_Raise),
        ];

    public MusicDuckingMode MusicDuckingMode
    {
        get => App.Settings.Prop.MusicDuckingMode;
        set
        {
            if (App.Settings.Prop.MusicDuckingMode == value)
                return;
            App.Settings.Prop.MusicDuckingMode = value;
            SaveAppSetting(nameof(MusicDuckingMode));
        }
    }

    public int MusicDuckingAmount
    {
        get => App.Settings.Prop.MusicDuckingAmount;
        set
        {
            value = Math.Clamp(value, 10, 100);
            if (App.Settings.Prop.MusicDuckingAmount == value)
                return;
            App.Settings.Prop.MusicDuckingAmount = value;
            SaveAppSetting(nameof(MusicDuckingAmount));
        }
    }

    public int MusicDuckingSensitivity
    {
        get => App.Settings.Prop.MusicDuckingSensitivity;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (App.Settings.Prop.MusicDuckingSensitivity == value)
                return;
            App.Settings.Prop.MusicDuckingSensitivity = value;
            SaveAppSetting(nameof(MusicDuckingSensitivity));
        }
    }

    public Visibility SpotifyEngineVisibility => SpotifyEngine.IsSupported ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SpotifySectionVisibility => SpotifyEngine.IsSupported || !Voidstrap.Utility.Platform.IsMacOS ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<ChoiceOption<SpotifyEngineStartTrigger>> SpotifyStartTriggers { get; } =
        [
            new(SpotifyEngineStartTrigger.Manual, static () => Strings.Ui_Spotify_EngineStartManual),
            new(SpotifyEngineStartTrigger.WhenSpotifyTabOpens, static () => Strings.Ui_Spotify_EngineStartTab),
            new(SpotifyEngineStartTrigger.WhenMusicPlayerOpens, static () => Strings.Ui_Spotify_EngineStartPlayer),
            new(SpotifyEngineStartTrigger.WhenVoidstrapStarts, static () => Strings.Ui_Spotify_EngineStartApp),
        ];

    public SpotifyEngineStartTrigger SpotifyStartTrigger
    {
        get => App.Settings.Prop.SpotifyEngineStartTrigger;
        set
        {
            if (App.Settings.Prop.SpotifyEngineStartTrigger == value)
                return;
            App.Settings.Prop.SpotifyEngineStartTrigger = value;
            SaveAppSetting(nameof(SpotifyStartTrigger));
            SpotifyEngine.Shared.OnStartupTriggerChanged();
        }
    }

    private static bool SpotifyEngineActive => SpotifyEngine.Shared.State != SpotifyEngineState.Stopped;

    public ICommand SpotifyEngineCommand => SpotifyEngineActive ? StopSpotifyEngineCommand : StartSpotifyEngineCommand;

    public string SpotifyEngineActionText => SpotifyEngineActive ? Strings.Ui_Spotify_EngineStop : Strings.Ui_Spotify_EngineStartAction;

    public Wpf.Ui.Common.ControlAppearance SpotifyEngineAppearance => SpotifyEngineActive
        ? Wpf.Ui.Common.ControlAppearance.Danger
        : Wpf.Ui.Common.ControlAppearance.Secondary;

    public ObservableCollection<RobloxAudioOutput> AudioOutputs { get; } = new();

    public IAsyncRelayCommand RefreshAudioOutputsCommand { get; }

    public Visibility AudioOutputVisibility => RobloxAudioRouting.SupportsOutputDevice ? Visibility.Visible : Visibility.Collapsed;

    public Visibility EqualizerVisibility => RobloxAudioRouting.SupportsEqualizer ? Visibility.Visible : Visibility.Collapsed;

    public RobloxAudioOutput? SelectedAudioOutput
    {
        get
        {
            string selected = App.Settings.Prop.RobloxAudioOutputDevice ?? "";
            return AudioOutputs.FirstOrDefault(output => output.Id == selected);
        }
        set
        {
            if (value == null || value.Id == (App.Settings.Prop.RobloxAudioOutputDevice ?? ""))
            {
                return;
            }
            App.Settings.Prop.RobloxAudioOutputDevice = value.Id;
            App.Settings.SaveDeferred();
            SettingChangeNotifier.Try(
                "IntegrationsViewModel::SelectedAudioOutput",
                "The Roblox output device could not be changed.",
                RobloxAudioRouting.ApplyFromSettings
            );
            OnPropertyChanged(nameof(SelectedAudioOutput));
        }
    }

    public IReadOnlyList<string> EqualizerPresets =>
        new[]
        {
            Strings.Ui_Sound_Equalizer_Off,
            Strings.Ui_Sound_Equalizer_BassBoost,
            Strings.Ui_Sound_Equalizer_Footsteps,
            Strings.Ui_Sound_Equalizer_Voice,
            Strings.Ui_Sound_Equalizer_Treble,
        };

    public int EqualizerPreset
    {
        get { return Math.Clamp(App.Settings.Prop.RobloxAudioEqualizer, 0, RobloxAudioRouting.EqualizerPresetCount - 1); }
        set
        {
            value = Math.Clamp(value, 0, RobloxAudioRouting.EqualizerPresetCount - 1);
            if (App.Settings.Prop.RobloxAudioEqualizer == value)
            {
                return;
            }
            App.Settings.Prop.RobloxAudioEqualizer = value;
            App.Settings.SaveDeferred();
            SettingChangeNotifier.Try(
                "IntegrationsViewModel::EqualizerPreset",
                "The Roblox equalizer could not be changed.",
                RobloxAudioRouting.ApplyFromSettings
            );
            OnPropertyChanged(nameof(EqualizerPreset));
        }
    }

    private async Task RefreshAudioOutputsAsync()
    {
        try
        {
            IReadOnlyList<RobloxAudioOutput> outputs = await RobloxAudioRouting.GetOutputsAsync(_lifetimeCts.SafeToken());
            if (!_disposed)
            {
                ResetAudioOutputs(outputs);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ResetAudioOutputs(IReadOnlyList<RobloxAudioOutput> outputs)
    {
        string selected = App.Settings.Prop.RobloxAudioOutputDevice ?? "";
        AudioOutputs.Clear();
        AudioOutputs.Add(new RobloxAudioOutput("", Strings.Ui_Sound_SystemDefault));
        foreach (RobloxAudioOutput output in outputs)
        {
            AudioOutputs.Add(output);
        }
        if (selected.Length > 0 && outputs.All(output => output.Id != selected))
        {
            AudioOutputs.Add(new RobloxAudioOutput(selected, Strings.Ui_Sound_DeviceUnavailable));
        }
        OnPropertyChanged(nameof(SelectedAudioOutput));
    }

    public bool SnapTapEnabled
    {
        get { return App.Settings.Prop.SnapTapEnabled; }
        set
        {
            if (App.Settings.Prop.SnapTapEnabled == value)
            {
                return;
            }
            if (value && Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                RefreshSnapTapAccess();
                if (_snapTapAccess != Voidstrap.Platform.Linux.LinuxInputAccessState.Ready)
                {
                    OnPropertyChanged(nameof(SnapTapEnabled));
                    MessageBoxResult answer = Frontend.ShowMessageBox(
                        SnapTapAccessDescription + "\n\n" + Strings.Ui_Integrations_SnapTapAccess_LinuxQuestion,
                        MessageBoxImage.Question,
                        MessageBoxButton.YesNo
                    );
                    if (answer == MessageBoxResult.Yes)
                    {
                        _enableSnapTapAfterGrant = true;
                        GrantSnapTapAccessCommand.Execute(null);
                    }
                    return;
                }
            }
            if (value && Voidstrap.Utility.Platform.IsMacOS && !Voidstrap.Platform.MacOS.MacOSInputAccess.IsGranted)
            {
                OnPropertyChanged(nameof(SnapTapEnabled));
                GrantSnapTapAccessCommand.Execute(null);
                return;
            }
            App.Settings.Prop.SnapTapEnabled = value;
            App.Settings.Save();
            SettingChangeResult result = SettingChangeNotifier.Try(
                "IntegrationsViewModel::SnapTapEnabled",
                "Snap Tap could not be changed.",
                () =>
                {
                    if (!value)
                    {
                        Voidstrap.KeyRouting.SnapTapHook.Stop();
                    }
                    else if (!Voidstrap.KeyRouting.SnapTapHook.Start())
                    {
                        throw new InvalidOperationException("Snap Tap could not start");
                    }
                }
            );
            if (!result.Success && value)
            {
                App.Settings.Prop.SnapTapEnabled = false;
                App.Settings.Save();
            }
            OnPropertyChanged(nameof(SnapTapEnabled));
            OnPropertyChanged(nameof(SnapTapAccessDescription));
        }
    }

    public IReadOnlyList<string> SnapTapModes =>
        [
            Strings.Ui_Integrations_SnapTapMode_LastKeyWins,
            Strings.Ui_Integrations_SnapTapMode_Neutral,
            Strings.Ui_Integrations_SnapTapMode_FirstKeyWins,
            Strings.Ui_Integrations_SnapTapMode_FirstPressed
        ];

    public int SnapTapMode
    {
        get { return Math.Clamp(App.Settings.Prop.SnapTapMode, 0, SnapTapModes.Count - 1); }
        set
        {
            if (value < 0 || App.Settings.Prop.SnapTapMode == value)
            {
                return;
            }
            App.Settings.Prop.SnapTapMode = value;
            App.Settings.SaveDeferred();
            if (App.Settings.Prop.SnapTapEnabled)
            {
                Voidstrap.KeyRouting.SnapTapHook.Start();
            }
            OnPropertyChanged(nameof(SnapTapMode));
        }
    }

    public string SnapTapKeys
    {
        get
        {
            List<int[]> groups = Voidstrap.KeyRouting.OpposingKeyResolver.ParseGroups(App.Settings.Prop.SnapTapKeys);
            return Voidstrap.KeyRouting.OpposingKeyResolver.FormatGroups(Voidstrap.KeyRouting.SnapTapHook.ToKeyboardLayout(groups));
        }
        set
        {
            List<string> rejected = [];
            List<int[]> groups = Voidstrap.KeyRouting.OpposingKeyResolver.ParseGroups(value, rejected);
            string normalized = Voidstrap.KeyRouting.OpposingKeyResolver.FormatGroups(Voidstrap.KeyRouting.SnapTapHook.FromKeyboardLayout(groups));
            if (rejected.Count > 0)
            {
                Frontend.ShowMessageBox(
                    string.Format(Strings.Ui_Integrations_SnapTapKeysRejected, string.Join(" ", rejected)),
                    MessageBoxImage.Warning
                );
            }
            if (groups.Count == 0)
            {
                normalized = rejected.Count > 0 ? App.Settings.Prop.SnapTapKeys : Voidstrap.KeyRouting.OpposingKeyResolver.DefaultKeys;
            }
            if (App.Settings.Prop.SnapTapKeys != normalized)
            {
                App.Settings.Prop.SnapTapKeys = normalized;
                App.Settings.SaveDeferred();
                if (App.Settings.Prop.SnapTapEnabled)
                {
                    Voidstrap.KeyRouting.SnapTapHook.Start();
                }
            }
            OnPropertyChanged(nameof(SnapTapKeys));
        }
    }

    public IReadOnlyList<string> RobloxThemeOptions => new[] { Strings.Common_Default, Strings.Enums_Theme_Dark, Strings.Enums_Theme_Light };

    public int RobloxThemeIndex
    {
        get => App.Settings.Prop.RobloxTheme switch { "dark" => 1, "light" => 2, _ => 0 };
        set
        {
            string theme = value switch { 1 => "dark", 2 => "light", _ => "" };
            if (App.Settings.Prop.RobloxTheme == theme)
                return;
            App.Settings.Prop.RobloxTheme = theme;
            App.Settings.Save();
            RobloxAppStorage.Apply();
            OnPropertyChanged(nameof(RobloxThemeIndex));
        }
    }

    public bool RobloxSystemTray
    {
        get { return App.Settings.Prop.RobloxMinimizeToTray; }
        set
        {
            if (App.Settings.Prop.RobloxMinimizeToTray == value)
            {
                return;
            }
            ApplyAppStorage(
                nameof(RobloxSystemTray),
                "The Roblox system tray setting could not be saved.",
                value,
                App.Settings.Prop.RobloxLaunchAtStartup
            );
        }
    }

    public bool LaunchStartup
    {
        get { return App.Settings.Prop.RobloxLaunchAtStartup; }
        set
        {
            if (App.Settings.Prop.RobloxLaunchAtStartup == value)
            {
                return;
            }
            ApplyAppStorage(
                nameof(LaunchStartup),
                "The Roblox startup setting could not be saved.",
                App.Settings.Prop.RobloxMinimizeToTray,
                value
            );
        }
    }

    private void ApplyAppStorage(string propertyName, string failureMessage, bool minimizeToTray, bool launchAtStartup)
    {
        SettingChangeResult result = SettingChangeNotifier.Try(
            "IntegrationsViewModel::" + propertyName,
            failureMessage,
            () =>
            {
                if (!RobloxAppStorage.Apply(minimizeToTray, launchAtStartup))
                {
                    throw new InvalidOperationException("The Roblox app storage file could not be written");
                }
            }
        );
        if (result.Success)
        {
            App.Settings.Prop.RobloxMinimizeToTray = minimizeToTray;
            App.Settings.Prop.RobloxLaunchAtStartup = launchAtStartup;
            App.Settings.SaveDeferred();
        }
        OnPropertyChanged(propertyName);
    }

    public bool ActivityTrackingEnabled
    {
        get { return App.Settings.Prop.EnableActivityTracking; }
        set
        {
            if (App.Settings.Prop.EnableActivityTracking == value)
            {
                return;
            }
            App.Settings.Prop.EnableActivityTracking = value;
            SaveAppSetting(nameof(ActivityTrackingEnabled));
            OnPropertyChanged(nameof(ShowServerDetailsEnabled));
            OnPropertyChanged(nameof(DisableAppPatchEnabled));
            OnPropertyChanged(nameof(DiscordActivityEnabled));
            OnPropertyChanged(nameof(DiscordActivityJoinEnabled));
            OnPropertyChanged(nameof(WindowControlActive));
        }
    }

    public bool ShowServerDetailsEnabled
    {
        get { return App.Settings.Prop.ShowServerDetails; }
        set
        {
            if (App.Settings.Prop.ShowServerDetails == value)
            {
                return;
            }
            App.Settings.Prop.ShowServerDetails = value;
            SaveAppSetting(nameof(ShowServerDetailsEnabled));
        }
    }

    public bool LibraryShowRobloxFavorites
    {
        get { return App.Settings.Prop.LibraryShowRobloxFavorites; }
        set
        {
            if (App.Settings.Prop.LibraryShowRobloxFavorites == value)
            {
                return;
            }
            App.Settings.Prop.LibraryShowRobloxFavorites = value;
            SaveAppSetting(nameof(LibraryShowRobloxFavorites));
        }
    }

    public bool FavoriteUpdateAlerts
    {
        get { return App.Settings.Prop.FavoriteUpdateAlerts; }
        set
        {
            if (App.Settings.Prop.FavoriteUpdateAlerts == value)
            {
                return;
            }
            App.Settings.Prop.FavoriteUpdateAlerts = value;
            SaveAppSetting(nameof(FavoriteUpdateAlerts));
        }
    }

    public bool joinGameNotify
    {
        get { return App.Settings.Prop.NotificationWindowShow; }
        set
        {
            if (App.Settings.Prop.NotificationWindowShow == value)
            {
                return;
            }
            App.Settings.Prop.NotificationWindowShow = value;
            SaveAppSetting(nameof(joinGameNotify));
        }
    }

    public bool FriendNotifications
    {
        get => App.Settings.Prop.NotifyFriends;
        set
        {
            if (App.Settings.Prop.NotifyFriends == value)
                return;
            App.Settings.Prop.NotifyFriends = value;
            SaveAppSetting(nameof(FriendNotifications));
        }
    }

    public bool ExitOnDissy
    {
        get { return App.Settings.Prop.ExitOnDissy; }
        set
        {
            if (App.Settings.Prop.ExitOnDissy == value)
            {
                return;
            }
            App.Settings.Prop.ExitOnDissy = value;
            SaveAppSetting(nameof(ExitOnDissy));
        }
    }

    public string gamename
    {
        get { return App.Settings.Prop.CustomGameName; }
        set
        {
            if (App.Settings.Prop.CustomGameName == value)
            {
                return;
            }
            App.Settings.Prop.CustomGameName = value;
            SaveAppSetting(nameof(gamename));
        }
    }

    public bool GameWIP
    {
        get { return App.Settings.Prop.GameWIP; }
        set
        {
            if (App.Settings.Prop.GameWIP == value)
            {
                return;
            }
            App.Settings.Prop.GameWIP = value;
            SaveAppSetting(nameof(GameWIP));
        }
    }

    public bool FFlagAmountRPC
    {
        get { return App.Settings.Prop.FFlagRPCDisplayer; }
        set
        {
            if (App.Settings.Prop.FFlagRPCDisplayer == value)
            {
                return;
            }
            App.Settings.Prop.FFlagRPCDisplayer = value;
            SaveAppSetting(nameof(FFlagAmountRPC));
        }
    }

    public bool ServerUptimeBetterBLOXcuzitsbetterXD
    {
        get { return App.Settings.Prop.ServerUptimeBetterBLOXcuzitsbetterXD; }
        set
        {
            if (App.Settings.Prop.ServerUptimeBetterBLOXcuzitsbetterXD == value)
            {
                return;
            }
            App.Settings.Prop.ServerUptimeBetterBLOXcuzitsbetterXD = value;
            SaveAppSetting(nameof(ServerUptimeBetterBLOXcuzitsbetterXD));
        }
    }

    public string gameimage
    {
        get { return App.Settings.Prop.UseCustomIcon; }
        set
        {
            if (App.Settings.Prop.UseCustomIcon == value)
            {
                return;
            }
            App.Settings.Prop.UseCustomIcon = value;
            SaveAppSetting(nameof(gameimage));
        }
    }

    public bool DiscordActivityEnabled
    {
        get { return App.Settings.Prop.UseDiscordRichPresence; }
        set
        {
            if (App.Settings.Prop.UseDiscordRichPresence == value)
            {
                return;
            }
            App.Settings.Prop.UseDiscordRichPresence = value;
            SaveAppSetting(nameof(DiscordActivityEnabled));
            OnPropertyChanged(nameof(DiscordActivityJoinEnabled));
            OnPropertyChanged(nameof(DiscordAccountOnProfile));
            OnPropertyChanged(nameof(GameIconChecked));
            OnPropertyChanged(nameof(ServerLocationGame));
        }
    }

    public bool UncapFPS
    {
        get
        {
            if (Voidstrap.Utility.Platform.IsMacOS)
                return App.Settings.Prop.MacVirtualDisplayEnabled;
            return App.Settings.Prop.FpsUnlockerEnabled ?? App.GlobalSettings.GetInt("FramerateCap", 0) > 240;
        }
        set
        {
            if (Voidstrap.Utility.Platform.IsMacOS)
            {
                if (App.Settings.Prop.MacVirtualDisplayEnabled == value)
                    return;
                App.Settings.Prop.MacVirtualDisplayEnabled = value;
            }
            else
                App.Settings.Prop.FpsUnlockerEnabled = value;
            App.Settings.SaveDeferred();
            if (App.GlobalSettings.SetProperty("FramerateCap", value ? 9999 : 240))
                App.GlobalSettings.Save();
            if (Voidstrap.Utility.Platform.UsesLinuxHost && Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesMocktail)
                _ = SyncMocktailUncapFpsAsync(value);
            OnPropertyChanged(nameof(UncapFPS));
        }
    }

    private async Task SyncMocktailUncapFpsAsync(bool enabled)
    {
        await Voidstrap.Utility.MocktailConfiguration.ApplyUncapFpsPreferenceAsync(enabled).ConfigureAwait(true);
        _mocktail?.RefreshFromDisk();
    }

    public string UncapFpsDescription =>
        Voidstrap.Utility.Platform.IsMacOS
            ? string.Format(Strings.Ui_Integrations_MacVirtualDisplay_Description, Voidstrap.Utility.MacVirtualDisplaySession.CurrentRefreshRate)
            : Strings.Ui_Integrations_UncapFps_Description;

    public IReadOnlyList<string> LinuxX11CompositorModes { get; } =
        new[]
        {
            Strings.Ui_Integrations_X11Compositor_Off,
            Strings.Ui_Integrations_X11Compositor_PerWindowBypass,
            Strings.Ui_Integrations_X11Compositor_DisableWhilePlaying
        };

    public int LinuxX11CompositorModeIndex
    {
        get => Math.Clamp(App.Settings.Prop.LinuxX11CompositorMode, 0, LinuxX11CompositorModes.Count - 1);
        set
        {
            int clamped = Math.Clamp(value, 0, LinuxX11CompositorModes.Count - 1);
            if (App.Settings.Prop.LinuxX11CompositorMode == clamped)
                return;
            App.Settings.Prop.LinuxX11CompositorMode = clamped;
            App.Settings.SaveDeferred();
            OnPropertyChanged(nameof(LinuxX11CompositorModeIndex));
        }
    }

    public IReadOnlyList<int> MacVirtualDisplayRefreshRates { get; } = new[] { 60, 75, 90, 100, 120, 144, 165, 180, 200, 240, 280, 300, 360, 480 };

    public int MacVirtualDisplayRefreshRate
    {
        get => Voidstrap.Utility.MacVirtualDisplaySession.CurrentRefreshRate;
        set
        {
            int rate = Math.Clamp(value, App.MacVirtualDisplayMinRefreshRate, App.MacVirtualDisplayMaxRefreshRate);
            if (App.Settings.Prop.MacVirtualDisplayRefreshRate == rate)
                return;
            App.Settings.Prop.MacVirtualDisplayRefreshRate = rate;
            App.Settings.SaveDeferred();
            App.Logger.WriteLine("IntegrationsViewModel::MacVirtualDisplayRefreshRate", "Virtual display refresh rate set to " + rate + " Hz");
            OnPropertyChanged(nameof(MacVirtualDisplayRefreshRate));
            OnPropertyChanged(nameof(UncapFpsDescription));
        }
    }

    public bool DiscordActivityJoinEnabled
    {
        get { return !App.Settings.Prop.HideRPCButtons; }
        set
        {
            if (App.Settings.Prop.HideRPCButtons == !value)
            {
                return;
            }
            App.Settings.Prop.HideRPCButtons = !value;
            SaveAppSetting(nameof(DiscordActivityJoinEnabled));
        }
    }

    public bool DiscordPartySizeEnabled
    {
        get { return App.Settings.Prop.ShowDiscordPartySize; }
        set
        {
            if (App.Settings.Prop.ShowDiscordPartySize == value)
            {
                return;
            }
            App.Settings.Prop.ShowDiscordPartySize = value;
            SaveAppSetting(nameof(DiscordPartySizeEnabled));
        }
    }

    public bool WindowControlEnabled
    {
        get { return App.Settings.Prop.WindowControlEnabled; }
        set
        {
            if (App.Settings.Prop.WindowControlEnabled == value)
            {
                return;
            }
            App.Settings.Prop.WindowControlEnabled = value;
            SaveAppSetting(nameof(WindowControlEnabled));
            OnPropertyChanged(nameof(WindowControlActive));
        }
    }

    public bool WindowControlActive => ActivityTrackingEnabled && WindowControlEnabled;

    public bool WindowControlMove
    {
        get { return App.Settings.Prop.WindowControlMove; }
        set
        {
            if (App.Settings.Prop.WindowControlMove == value)
            {
                return;
            }
            App.Settings.Prop.WindowControlMove = value;
            SaveAppSetting(nameof(WindowControlMove));
        }
    }

    public bool WindowControlTitle
    {
        get { return App.Settings.Prop.WindowControlTitle; }
        set
        {
            if (App.Settings.Prop.WindowControlTitle == value)
            {
                return;
            }
            App.Settings.Prop.WindowControlTitle = value;
            SaveAppSetting(nameof(WindowControlTitle));
        }
    }

    public bool WindowControlTransparency
    {
        get { return App.Settings.Prop.WindowControlTransparency; }
        set
        {
            if (App.Settings.Prop.WindowControlTransparency == value)
            {
                return;
            }
            App.Settings.Prop.WindowControlTransparency = value;
            SaveAppSetting(nameof(WindowControlTransparency));
        }
    }

    public bool DiscordInvitesEnabled
    {
        get { return App.Settings.Prop.AllowDiscordInvites; }
        set
        {
            if (App.Settings.Prop.AllowDiscordInvites == value)
            {
                return;
            }
            App.Settings.Prop.AllowDiscordInvites = value;
            SaveAppSetting(nameof(DiscordInvitesEnabled));
        }
    }

    public bool DiscordAccountOnProfile
    {
        get { return App.Settings.Prop.ShowAccountOnRichPresence; }
        set
        {
            if (App.Settings.Prop.ShowAccountOnRichPresence == value)
            {
                return;
            }
            App.Settings.Prop.ShowAccountOnRichPresence = value;
            SaveAppSetting(nameof(DiscordAccountOnProfile));
        }
    }

    public bool GameIconChecked
    {
        get { return App.Settings.Prop.GameIconChecked; }
        set
        {
            if (App.Settings.Prop.GameIconChecked == value)
            {
                return;
            }
            App.Settings.Prop.GameIconChecked = value;
            SaveAppSetting(nameof(GameIconChecked));
        }
    }

    public IReadOnlyList<RpcIdleIconOption> RpcIdleIconOptions { get; } =
        DiscordRichPresence
            .IdleIconPresets.Select<KeyValuePair<string, (string, string)>, RpcIdleIconOption>(
                (KeyValuePair<string, (string Name, string Url)> kvp) => new RpcIdleIconOption { Key = kvp.Key, Name = kvp.Value.Name }
            )
            .ToList();

    public RpcIdleIconOption SelectedRpcIdleIcon
    {
        get
        {
            string key = App.Settings.Prop.RpcIdleIcon ?? "blue";
            return RpcIdleIconOptions.FirstOrDefault((RpcIdleIconOption x) => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? RpcIdleIconOptions[0];
        }
        set
        {
            if (value != null && !string.Equals(App.Settings.Prop.RpcIdleIcon, value.Key, StringComparison.OrdinalIgnoreCase))
            {
                App.Settings.Prop.RpcIdleIcon = value.Key;
                App.Settings.SaveDeferred();
                OnPropertyChanged(nameof(SelectedRpcIdleIcon));
            }
        }
    }

    public bool GameNameChecked
    {
        get { return App.Settings.Prop.GameNameChecked; }
        set
        {
            if (App.Settings.Prop.GameNameChecked == value)
            {
                return;
            }
            App.Settings.Prop.GameNameChecked = value;
            SaveAppSetting(nameof(GameNameChecked));
        }
    }

    public bool GameCreatorChecked
    {
        get { return App.Settings.Prop.GameCreatorChecked; }
        set
        {
            if (App.Settings.Prop.GameCreatorChecked == value)
            {
                return;
            }
            App.Settings.Prop.GameCreatorChecked = value;
            SaveAppSetting(nameof(GameCreatorChecked));
        }
    }

    public bool GameStatusChecked
    {
        get { return App.Settings.Prop.GameStatusChecked; }
        set
        {
            if (App.Settings.Prop.GameStatusChecked == value)
            {
                return;
            }
            App.Settings.Prop.GameStatusChecked = value;
            SaveAppSetting(nameof(GameStatusChecked));
        }
    }

    public bool ServerLocationGame
    {
        get { return App.Settings.Prop.ServerLocationGame; }
        set
        {
            if (App.Settings.Prop.ServerLocationGame == value)
            {
                return;
            }
            App.Settings.Prop.ServerLocationGame = value;
            SaveAppSetting(nameof(ServerLocationGame));
        }
    }

    public bool DisableAppPatchEnabled
    {
        get { return App.Settings.Prop.UseDisableAppPatch; }
        set
        {
            if (App.Settings.Prop.UseDisableAppPatch == value)
            {
                return;
            }
            App.Settings.Prop.UseDisableAppPatch = value;
            SaveAppSetting(nameof(DisableAppPatchEnabled));
        }
    }

    public ObservableCollection<CustomIntegration> CustomIntegrations
    {
        get { return App.Settings.Prop.CustomIntegrations; }
        set
        {
            if (ReferenceEquals(App.Settings.Prop.CustomIntegrations, value))
            {
                return;
            }
            App.Settings.Prop.CustomIntegrations = value;
            SaveAppSetting(nameof(CustomIntegrations));
        }
    }

    public CustomIntegration? SelectedCustomIntegration
    {
        get { return _selectedCustomIntegration; }
        set
        {
            if (_selectedCustomIntegration != value)
            {
                _selectedCustomIntegration = value;
                OnPropertyChanged(nameof(SelectedCustomIntegration));
                OnPropertyChanged(nameof(IsCustomIntegrationSelected));
            }
        }
    }

    public int SelectedCustomIntegrationIndex { get; set; }

    public bool IsCustomIntegrationSelected => SelectedCustomIntegration != null;

    public string CustomIntegrationLocationPlaceholder =>
        Voidstrap.Utility.Platform.UsesLinuxHost ? "/usr/bin/obs"
        : Voidstrap.Utility.Platform.IsMacOS ? "/Applications/OBS.app"
        : @"C:\Windows\System32\cmd.exe";

    public IntegrationsViewModel(ActivityWatcher watcher, bool ownsWatcher = false)
    {
        _watcher = watcher;
        _ownsWatcher = ownsWatcher;
        OpenHistoryWindowCommand = new RelayCommand(OpenHistoryWindow);
        MusicWindowCommand = new RelayCommand(MusicPlayerWindow);
        StartSpotifyEngineCommand = new AsyncRelayCommand(StartSpotifyEngineAsync);
        StopSpotifyEngineCommand = new RelayCommand(StopSpotifyEngine);
        SpotifyEngine.Shared.EngineStateChanged += OnSpotifyEngineStateChanged;
        GrantSnapTapAccessCommand = new AsyncRelayCommand(GrantSnapTapAccessAsync);
        AddToSteamCommand = new AsyncRelayCommand(AddToSteamAsync);
        RefreshAudioOutputsCommand = new AsyncRelayCommand(RefreshAudioOutputsAsync);
        ResetAudioOutputs([]);
        PropertyChangedEventManager.AddHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        if (RobloxAudioRouting.SupportsOutputDevice)
        {
            _ = RefreshAudioOutputsAsync();
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            _snapTapAccess = Voidstrap.KeyRouting.LinuxSnapTap.Access;
        }
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SnapTapModes));
        OnPropertyChanged(nameof(SnapTapMode));
        OnPropertyChanged(nameof(SnapTapAccessDescription));
        foreach (ChoiceOption<MusicDuckingMode> option in MusicDuckingModes)
            option.Refresh();
        foreach (ChoiceOption<SpotifyEngineStartTrigger> option in SpotifyStartTriggers)
            option.Refresh();
        OnPropertyChanged(nameof(SpotifyEngineActionText));
    }

    private void OnSpotifyEngineStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(SpotifyEngineCommand));
        OnPropertyChanged(nameof(SpotifyEngineActionText));
        OnPropertyChanged(nameof(SpotifyEngineAppearance));
    }

    private async Task StartSpotifyEngineAsync()
    {
        await Voidstrap.UI.PortableOverlay.RunAsync(System.Windows.Application.Current, SpotifyEngine.Shared.StartExplicitAsync);
        OnSpotifyEngineStateChanged(this, EventArgs.Empty);
    }

    private void StopSpotifyEngine()
    {
        SpotifyEngine.Shared.Stop();
        OnSpotifyEngineStateChanged(this, EventArgs.Empty);
    }

    private void RefreshSnapTapAccess()
    {
        if (!Voidstrap.Utility.Platform.UsesLinuxHost)
        {
            return;
        }
        _snapTapAccess = Voidstrap.KeyRouting.LinuxSnapTap.Access;
        OnPropertyChanged(nameof(SnapTapAccessVisibility));
        OnPropertyChanged(nameof(SnapTapAccessDescription));
    }

    private async Task GrantSnapTapAccessAsync()
    {
        if (Voidstrap.Utility.Platform.IsMacOS)
        {
            SettingChangeNotifier.Try(
                "IntegrationsViewModel::GrantSnapTapAccess",
                "Accessibility settings could not be opened.",
                Voidstrap.Platform.MacOS.MacOSInputAccess.Request
            );
            OnPropertyChanged(nameof(SnapTapAccessDescription));
            return;
        }
        Voidstrap.Platform.Linux.LinuxInputAccessResult result = await Voidstrap.Platform.Linux.LinuxInputAccess.GrantAsync();
        RefreshSnapTapAccess();
        bool enable = _enableSnapTapAfterGrant;
        _enableSnapTapAfterGrant = false;
        if (!result.Success)
        {
            Frontend.ShowMessageBox(result.Message, MessageBoxImage.Warning);
            return;
        }
        if (result.RestartRequired)
        {
            Frontend.ShowMessageBox(result.Message, MessageBoxImage.Information);
        }
        if (_snapTapAccess == Voidstrap.Platform.Linux.LinuxInputAccessState.Ready && (enable || App.Settings.Prop.SnapTapEnabled))
        {
            if (App.Settings.Prop.SnapTapEnabled)
            {
                Voidstrap.KeyRouting.SnapTapHook.Start();
            }
            else
            {
                SnapTapEnabled = true;
            }
        }
    }

    private async Task AddToSteamAsync()
    {
        if (_addingToSteam)
            return;
        if (Voidstrap.Platform.Linux.LinuxSteamOS.Current.IsGameMode)
        {
            Frontend.ShowMessageBox(
                "Switch to Desktop Mode first. Steam has to close for a moment while Voidstrap updates its library, and Game Mode cannot run without Steam.",
                MessageBoxImage.Information
            );
            return;
        }
        bool closeSteam = false;
        if (Voidstrap.Platform.Linux.LinuxSteamLibrary.IsSteamRunning())
        {
            MessageBoxResult answer = Frontend.ShowMessageBox(
                "Steam has to close for a moment while Voidstrap adds Roblox and Voidstrap to your library. Close Steam now and open it again afterwards?",
                MessageBoxImage.Question,
                MessageBoxButton.YesNo
            );
            if (answer != MessageBoxResult.Yes)
                return;
            closeSteam = true;
        }
        _addingToSteam = true;
        try
        {
            byte[]? icon = Voidstrap.Utility.LinuxDesktopEntry.ReadIconPng();
            string message = await Task.Run(() =>
                Voidstrap.Utility.LinuxSteamIntegration.AddToSteamAsync(icon, closeSteam, _lifetimeCts.SafeToken())
            );
            Frontend.ShowMessageBox(message, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _addingToSteam = false;
        }
    }

    private void AddIntegration()
    {
        CustomIntegrations.Add(new CustomIntegration { Name = Strings.Menu_Integrations_Custom_NewIntegration });
        SelectedCustomIntegrationIndex = CustomIntegrations.Count - 1;
        OnPropertyChanged(nameof(SelectedCustomIntegrationIndex));
        OnPropertyChanged(nameof(IsCustomIntegrationSelected));
    }

    private void SaveAppSetting(string propertyName)
    {
        App.Settings.SaveDeferred();
        OnPropertyChanged(propertyName);
    }

    private void OpenHistoryWindow()
    {
        ServerHistory? existing = Application.Current.Windows.OfType<ServerHistory>().FirstOrDefault();
        if (existing != null)
        {
            if (existing.WindowState == System.Windows.WindowState.Minimized)
                existing.WindowState = System.Windows.WindowState.Normal;
            existing.Activate();
        }
        else
        {
            new ServerHistory(_watcher).Show();
        }
    }

    private void MusicPlayerWindow()
    {
        MusicPlayer? existing = Application.Current.Windows.OfType<MusicPlayer>().FirstOrDefault(window => window.IsVisible);
        if (existing != null)
        {
            if (existing.WindowState == System.Windows.WindowState.Minimized)
                existing.WindowState = System.Windows.WindowState.Normal;
            existing.Activate();
        }
        else
            new MusicPlayer(_watcher).Show();
    }

    private void DeleteIntegration()
    {
        if (SelectedCustomIntegration != null)
        {
            CustomIntegrations.Remove(SelectedCustomIntegration);
            if (CustomIntegrations.Count > 0)
            {
                SelectedCustomIntegrationIndex = CustomIntegrations.Count - 1;
                OnPropertyChanged(nameof(SelectedCustomIntegrationIndex));
            }
            OnPropertyChanged(nameof(IsCustomIntegrationSelected));
        }
    }

    private void BrowseIntegrationLocation()
    {
        if (SelectedCustomIntegration != null)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog { Filter = Strings.Menu_AllFiles + "|*.*" };
            if (openFileDialog.ShowDialog() == true)
            {
                SelectedCustomIntegration.Name = openFileDialog.SafeFileName;
                SelectedCustomIntegration.Location = openFileDialog.FileName;
                OnPropertyChanged(nameof(SelectedCustomIntegration));
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        PropertyChangedEventManager.RemoveHandler(LocalizedStrings.Instance, OnLanguageChanged, string.Empty);
        SpotifyEngine.Shared.EngineStateChanged -= OnSpotifyEngineStateChanged;
        _lifetimeCts.Cancel();
        if (_ownsWatcher)
        {
            _watcher.Dispose();
        }
        _lifetimeCts.Dispose();
        GC.SuppressFinalize(this);
    }
}
