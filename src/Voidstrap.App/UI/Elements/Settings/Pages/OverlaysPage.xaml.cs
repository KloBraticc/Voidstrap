using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Voidstrap.Integrations.Keystrokes;
using Voidstrap.Integrations.Overlays;
using Voidstrap.UI.Elements.ContextMenu;
using Wpf.Ui.Controls;
using Voidstrap.UI.ViewModels.Settings;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class OverlaysPage : UiPage, ISubPageHost
{
    private static readonly OverlayShortcut DefaultCrosshairShortcut = new() { Modifiers = OverlayShortcut.Alt, Key = 0x58 };

    private bool _recordingCrosshairKey;

    private readonly KeystrokesViewModel _keystrokes = new();

    private readonly ClipperViewModel _clipper = new();

    private readonly ClipperSettingsViewModel _clipperSettings = ClipperSettingsViewModel.Instance;

    private bool _keystrokePadQueued;

    private Window? _macHost;

    private Wpf.Ui.Controls.Button? _crosshairKeyBox;

    private System.Windows.Controls.TextBlock? _crosshairKeyStatus;

    private void OpenKeybindings_Click(object sender, RoutedEventArgs e) => OpenSubPage(typeof(KeybindingsPage));

    public void OpenSubPage(Type pageType)
    {
        if (pageType == typeof(KeybindingsPage))
            NavigationService?.Navigate(new KeybindingsPage());
    }

    private void OnClipperKeybindRequested(object? sender, EventArgs e) => OpenKeybindings_Click(this, new RoutedEventArgs());

    public OverlaysPage()
    {
        DataContext = new ModsViewModel();
        InitializeComponent();
        HomepageCard.DataContext = new HomepageBackgroundViewModel();
        ClipperCard.DataContext = _clipper;
        ClipperInlineSettings.DataContext = _clipperSettings;
        KeystrokesCard.DataContext = _keystrokes;
        Loaded += OnOverlaysPageLoaded;
        Unloaded += OnOverlaysPageUnloaded;
    }

    public OverlaysPage(ModsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        HomepageCard.DataContext = new HomepageBackgroundViewModel();
        ClipperCard.DataContext = _clipper;
        ClipperInlineSettings.DataContext = _clipperSettings;
        KeystrokesCard.DataContext = _keystrokes;
        Loaded += OnOverlaysPageLoaded;
        Unloaded += OnOverlaysPageUnloaded;
    }

    private void OnOverlaysPageLoaded(object sender, RoutedEventArgs e)
    {
        DataContext ??= new ModsViewModel();
        CrosshairPresetStore.Instance.SettingsChanged -= OnCrosshairSettingsChanged;
        CrosshairPresetStore.Instance.SettingsChanged += OnCrosshairSettingsChanged;
        KeystrokeThemeManager.ActiveThemeChanged -= OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ActiveThemeChanged += OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ThemesChanged -= OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ThemesChanged += OnKeystrokeThemeChanged;
        if (DataContext is ModsViewModel crosshairViewModel && !crosshairViewModel.IsApplyingCrosshair)
            crosshairViewModel.ReloadCrosshairFromSettings();
        _keystrokes.Refresh();
        _keystrokes.PropertyChanged -= OnKeystrokesChanged;
        _keystrokes.PropertyChanged += OnKeystrokesChanged;
        _clipper.Activate();
        _ = _clipperSettings.ReloadAsync();
        _ = Task.Run(static () => ClockDisplay.Options);
        ClipperInlineSettings.KeybindRequested -= OnClipperKeybindRequested;
        ClipperInlineSettings.KeybindRequested += OnClipperKeybindRequested;
        ShowCrosshairKey(null);
        if (Voidstrap.Utility.Platform.IsMacOS && Window.GetWindow(this) is { } host)
        {
            _macHost = host;
            host.Activated -= OnMacHostActivated;
            host.Activated += OnMacHostActivated;
            OnMacHostActivated(host, EventArgs.Empty);
        }
        if (Voidstrap.Integrations.VoidEditLauncher.IsAvailable)
            _ = RefreshVoidEditStateAsync();
    }

    private Voidstrap.Integrations.VoidEditLauncher.InstallState _voidEditState = Voidstrap.Integrations.VoidEditLauncher.InstallState.NotInstalled;

    private async void VoidEditCard_Click(object sender, RoutedEventArgs e)
    {
        VoidEditCard.IsEnabled = false;
        try
        {
            if (_voidEditState == Voidstrap.Integrations.VoidEditLauncher.InstallState.Installed)
                await Voidstrap.Integrations.VoidEditLauncher.OpenAsync();
            else
                await Voidstrap.Integrations.VoidEditLauncher.InstallAsync();
        }
        finally
        {
            await RefreshVoidEditStateAsync();
        }
    }

    private async System.Threading.Tasks.Task RefreshVoidEditStateAsync()
    {
        _voidEditState = await Voidstrap.Integrations.VoidEditLauncher.GetStateAsync();
        VoidEditCardStatus.Text = _voidEditState switch
        {
            Voidstrap.Integrations.VoidEditLauncher.InstallState.Installed => Strings.Ui_VoidEdit_Card_Open,
            Voidstrap.Integrations.VoidEditLauncher.InstallState.UpdateAvailable => Strings.Ui_VoidEdit_Card_Update,
            _ => Strings.Ui_VoidEdit_Card_Install,
        };
        VoidEditCard.IsEnabled = true;
    }

    private void OnMacHostActivated(object? sender, EventArgs e) => _keystrokes.RefreshMacInputNotice();

    private void OnKeystrokesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_keystrokePadQueued || !KeystrokePad.IsVisible)
            return;
        _keystrokePadQueued = true;
        Dispatcher.BeginInvoke(ShowKeystrokePad);
    }

    private void OnKeystrokePadVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (KeystrokePad.IsVisible)
            ShowKeystrokePad();
    }

    private void ShowKeystrokePad()
    {
        _keystrokePadQueued = false;
        KeystrokePad.ShowConfigured();
    }

    private void OnOverlaysPageUnloaded(object sender, RoutedEventArgs e)
    {
        CrosshairPresetStore.Instance.SettingsChanged -= OnCrosshairSettingsChanged;
        KeystrokeThemeManager.ActiveThemeChanged -= OnKeystrokeThemeChanged;
        KeystrokeThemeManager.ThemesChanged -= OnKeystrokeThemeChanged;
        _keystrokes.PropertyChanged -= OnKeystrokesChanged;
        _clipper.Deactivate();
        ClipperInlineSettings.KeybindRequested -= OnClipperKeybindRequested;
        if (_macHost != null)
        {
            _macHost.Activated -= OnMacHostActivated;
            _macHost = null;
        }
        StopCrosshairKeyRecording();
    }

    private void OnCrosshairSettingsChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnCrosshairSettingsChanged));
            return;
        }
        if (DataContext is ModsViewModel viewModel && !viewModel.IsApplyingCrosshair)
            viewModel.ReloadCrosshairFromSettings();
    }

    private void OnKeystrokeThemeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnKeystrokeThemeChanged));
            return;
        }
        if (!IsLoaded)
            return;
        _keystrokes.Refresh();
        SyncKeystrokeThemeSelector();
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(SyncKeystrokeThemeSelector));
    }

    private void SyncKeystrokeThemeSelector()
    {
        if (KeystrokeThemeSelector is not { } picker)
            return;
        string selected = _keystrokes.SelectedTheme;
        if (picker.SelectedIndex >= 0 && string.Equals(picker.SelectedItem as string, selected, StringComparison.Ordinal))
            return;
        int index = picker.Items.IndexOf(selected);
        if (index >= 0)
            picker.SelectedIndex = index;
    }

    private void SaveCrosshairPreset_Click(object sender, RoutedEventArgs e)
    {
        CrosshairPresetPickerViewModel.Instance.SavePresetFromDialog();
    }

    private void RemoveCrosshairPreset_Click(object sender, RoutedEventArgs e)
    {
        CrosshairPresetPickerViewModel.Instance.RemoveSelectedPreset();
    }

    private void CrosshairFillSwatch_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ModsViewModel viewModel)
            viewModel.PickCursorColorCommand.Execute(null);
    }

    private void CrosshairOutlineSwatch_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is ModsViewModel viewModel)
            viewModel.PickOutlineColorCommand.Execute(null);
    }

    private void CrosshairKeyBox_Loaded(object sender, RoutedEventArgs e)
    {
        _crosshairKeyBox = sender as Wpf.Ui.Controls.Button;
        ShowCrosshairKey(null);
    }

    private void CrosshairKeyStatus_Loaded(object sender, RoutedEventArgs e)
    {
        _crosshairKeyStatus = sender as System.Windows.Controls.TextBlock;
    }

    private void SetCrosshairKeyText(string text)
    {
        if (_crosshairKeyBox?.Content is System.Windows.Controls.TextBlock label)
            label.Text = text;
    }

    private void SetCrosshairKeyStatus(string? status)
    {
        if (_crosshairKeyStatus == null)
            return;
        _crosshairKeyStatus.Text = status ?? string.Empty;
        _crosshairKeyStatus.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowCrosshairKey(string? status)
    {
        OverlayShortcut shortcut = App.Settings.Prop.CrosshairShortcut ??= DefaultCrosshairShortcut.Copy();
        SetCrosshairKeyText(shortcut.Describe());
        _crosshairKeyBox?.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        SetCrosshairKeyStatus(status);
    }

    private void CrosshairKeyBox_Click(object sender, RoutedEventArgs e)
    {
        if (_recordingCrosshairKey || _crosshairKeyBox == null)
            return;
        _recordingCrosshairKey = true;
        MenuContainer.SuspendCrosshairHotkey(true);
        SetCrosshairKeyText(Strings.Ui_RiShade_OverlayKey_Press);
        _crosshairKeyBox.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentFillColorDefaultBrush");
        _crosshairKeyBox.Focus();
        Keyboard.Focus(_crosshairKeyBox);
    }

    private void CrosshairKeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (!_recordingCrosshairKey)
            return;
        e.Handled = true;
        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key
        };
        if (key == Key.Escape)
        {
            StopCrosshairKeyRecording();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;
        ModifierKeys held = Keyboard.Modifiers;
        uint modifiers = 0;
        if (held.HasFlag(ModifierKeys.Control))
            modifiers |= OverlayShortcut.Control;
        if (held.HasFlag(ModifierKeys.Alt))
            modifiers |= OverlayShortcut.Alt;
        if (held.HasFlag(ModifierKeys.Shift))
            modifiers |= OverlayShortcut.Shift;
        uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0)
            return;
        OverlayShortcut candidate = new() { Modifiers = modifiers, Key = virtualKey };
        if (!MenuContainer.TryShortcut(candidate))
        {
            SetCrosshairKeyStatus(string.Format(Strings.Ui_RiShade_OverlayKey_InUse, candidate.Describe()));
            return;
        }
        _recordingCrosshairKey = false;
        SaveCrosshairShortcut(candidate);
    }

    private void CrosshairKeyBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => StopCrosshairKeyRecording();

    private void StopCrosshairKeyRecording()
    {
        if (!_recordingCrosshairKey)
            return;
        _recordingCrosshairKey = false;
        MenuContainer.SuspendCrosshairHotkey(false);
        ShowCrosshairKey(null);
    }

    private void CrosshairKeyReset_Click(object sender, RoutedEventArgs e)
    {
        _recordingCrosshairKey = false;
        SaveCrosshairShortcut(DefaultCrosshairShortcut.Copy());
    }

    private void SaveCrosshairShortcut(OverlayShortcut shortcut)
    {
        App.Settings.Prop.CrosshairShortcut = shortcut;
        App.Settings.SaveDeferred();
        MenuContainer.SuspendCrosshairHotkey(false);
        App.Logger.WriteLine("OverlaysPage", "Crosshair shortcut set to " + shortcut.Describe());
        ShowCrosshairKey(string.Format(Strings.Ui_Mods_CrosshairShortcut_Saved, shortcut.Describe()));
    }
}
