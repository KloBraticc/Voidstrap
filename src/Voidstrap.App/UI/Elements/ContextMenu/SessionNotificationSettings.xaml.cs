using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Voidstrap.Models.Persistable;
using Voidstrap.UI.Elements.ContextMenu;

namespace Voidstrap.UI.Elements.Overlay;

public partial class SessionNotificationSettings : Window
{
    private const string ShortcutHintText = "The key combination that opens the overlay.";
    private bool _ready;
    private bool _closed;
    private bool _recording;
    private bool _panelVisible;
    internal bool IsRecordingShortcut => _recording;

    public SessionNotificationSettings(Func<ImageSource?> iconSource, string? gameName, Action? sendTest = null)
        : this(iconSource(), gameName, sendTest, iconSource)
    {
    }

    public SessionNotificationSettings(ImageSource? gameIcon, string? gameName, Action? sendTest = null)
        : this(gameIcon, gameName, sendTest, null)
    {
    }

    private SessionNotificationSettings(
        ImageSource? gameIcon,
        string? gameName,
        Action? sendTest,
        Func<ImageSource?>? iconSource
    )
    {
        InitializeComponent();
        SettingsPanel.Initialize(iconSource, gameIcon, sendTest);
        _ready = true;
        ShowShortcut();
        RefreshClipperToggle();
        Closed += OnClosed;
        IsVisibleChanged += OnVisibleChanged;
    }

    internal void SetPanelVisible(bool visible)
    {
        if (_closed || _panelVisible == visible)
            return;
        _panelVisible = visible;
        if (!visible)
            StopRecording(false);
        else
            RefreshClipperToggle();
        SettingsPanel.SetPanelVisible(visible);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        Closed -= OnClosed;
        IsVisibleChanged -= OnVisibleChanged;
        StopRecording(false);
        GC.SuppressFinalize(this);
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_closed || !IsVisible)
            return;
        ShowShortcut();
        RefreshClipperToggle();
    }

    private void RefreshClipperToggle() => ClipperInlineToggle.IsChecked = App.Settings.Prop.ClipperEnabled;

    private void OpenOverlayStudio_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.OpenAction("layout");
    }

    private void OpenVideoClipper_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.OpenAction("clips");
    }

    private void OpenKeybindings_Click(object sender, RoutedEventArgs e)
    {
        SessionDock.ActiveInstance?.OpenAction("keybindings");
    }

    private void ClipperInlineToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready)
            return;
        App.Settings.Prop.ClipperEnabled = ClipperInlineToggle.IsChecked == true;
        App.Settings.SaveDeferred();
        MenuContainer.SyncClipperHotkey();
        Voidstrap.Integrations.Clipper.ClipperService.ApplySettings();
    }

    private void ShowShortcut(string? hint = null)
    {
        OverlayShortcut shortcut = App.Settings.Prop.SessionDockShortcut ??= new OverlayShortcut();
        ShortcutText.Text = shortcut.IsSet ? shortcut.Describe() : "None";
        ShortcutClear.IsEnabled = shortcut.IsSet;
        ShortcutHint.Text =
            hint
            ?? (
                shortcut.IsSet
                    ? ShortcutHintText
                    : "No shortcut, so the overlay cannot be opened. Set one here, or use Reset shortcut on the Mods page in Voidstrap settings."
            );
        ShortcutBox.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
    }

    private void ShortcutBox_Click(object sender, MouseButtonEventArgs e)
    {
        if (_recording)
            return;
        _recording = true;
        MenuContainer.SuspendSessionDockHotkey(true);
        ShortcutText.Text = "Press a combination";
        ShortcutHint.Text = "Hold Ctrl or Alt and press a key. Esc cancels.";
        ShortcutBox.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
        ShortcutBox.Focus();
        Keyboard.Focus(ShortcutBox);
    }

    private void ShortcutBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (!_recording)
            return;
        e.Handled = true;
        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };
        if (key == Key.Escape)
        {
            StopRecording(false);
            return;
        }
        ModifierKeys held = Keyboard.Modifiers;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            ShortcutText.Text = Describe(held) + "…";
            return;
        }
        uint modifiers = 0;
        if (held.HasFlag(ModifierKeys.Control))
            modifiers |= OverlayShortcut.Control;
        if (held.HasFlag(ModifierKeys.Alt))
            modifiers |= OverlayShortcut.Alt;
        if (held.HasFlag(ModifierKeys.Shift))
            modifiers |= OverlayShortcut.Shift;
        if (held.HasFlag(ModifierKeys.Windows))
            modifiers |= OverlayShortcut.Windows;
        uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        OverlayShortcut candidate = new() { Modifiers = modifiers, Key = virtualKey };
        if (!candidate.IsSet || virtualKey == 0)
        {
            ShortcutHint.Text = "Use Ctrl or Alt together with a key.";
            return;
        }
        if (!MenuContainer.TryShortcut(candidate))
        {
            ShortcutHint.Text = candidate.Describe() + " is already used by another app.";
            return;
        }
        App.Settings.Prop.SessionDockShortcut = candidate;
        App.Settings.SaveDeferred();
        StopRecording(true);
    }

    private static string Describe(ModifierKeys held)
    {
        string text = string.Empty;
        if (held.HasFlag(ModifierKeys.Control))
            text += Voidstrap.Utility.Platform.IsMacOS ? "Command + " : "Ctrl + ";
        if (held.HasFlag(ModifierKeys.Alt))
            text += Voidstrap.Utility.Platform.IsMacOS ? "Option + " : "Alt + ";
        if (held.HasFlag(ModifierKeys.Shift))
            text += "Shift + ";
        if (held.HasFlag(ModifierKeys.Windows))
            text +=
                Voidstrap.Utility.Platform.IsMacOS ? "Command + "
                : Voidstrap.Utility.Platform.UsesLinuxHost ? "Super + "
                : "Win + ";
        return text;
    }

    private void ShortcutBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => StopRecording(false);

    private void StopRecording(bool saved)
    {
        if (!_recording)
            return;
        _recording = false;
        MenuContainer.SuspendSessionDockHotkey(false);
        if (!_closed)
            ShowShortcut(saved ? "Saved. " + ShortcutHintText : null);
    }

    private void ShortcutClear_Click(object sender, RoutedEventArgs e)
    {
        StopRecording(false);
        App.Settings.Prop.SessionDockShortcut = new OverlayShortcut { Key = 0, Modifiers = 0 };
        App.Settings.SaveDeferred();
        MenuContainer.SyncSessionDockHotkey();
        ShowShortcut();
    }
}
