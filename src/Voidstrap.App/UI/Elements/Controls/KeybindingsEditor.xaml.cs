using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Core.Search;
using Voidstrap.Integrations.Clipper;
using Voidstrap.UI.Elements.ContextMenu;
using Voidstrap.UI.Elements.Overlay;

namespace Voidstrap.UI.Elements.Controls;

public partial class KeybindingsEditor : UserControl
{
    private const string DockId = "Toggle Session Dock";
    private const string ClipperSaveId = "Clipper Save Replay";
    private const string ClipperRecordId = "Clipper Toggle Recording";
    private const string CrosshairId = "Crosshair";

    private static readonly OverlayShortcut DockDefault = new();
    private static readonly OverlayShortcut CrosshairDefault = new() { Modifiers = OverlayShortcut.Alt, Key = 0x58 };

    private readonly List<KeybindingGroup> _groups;
    private KeybindingEntry? _recording;

    public KeybindingsEditor()
    {
        InitializeComponent();
        _groups = BuildGroups();
        Groups.ItemsSource = _groups;
        Unloaded += OnUnloaded;
    }

    private static List<KeybindingGroup> BuildGroups()
    {
        Dictionary<string, OverlayShortcut> saved = App.Settings.Prop.SessionKeybindings ??= [];

        KeybindingEntry Catalog(string id, string textKey)
        {
            saved.TryGetValue(id, out OverlayShortcut? binding);
            return new KeybindingEntry(id, textKey, null, binding);
        }

        return
        [
            new("Ui.OverlayStudio.LayerDock",
            [
                new(DockId, "SessionKeybindings.ToggleSessionDock", DockDefault, App.Settings.Prop.SessionDockShortcut ?? DockDefault),
                Catalog(SessionDock.SearchCommand, "ContextMenu.GameBrowser.Search"),
                Catalog("Chat with friends", "SessionKeybindings.OpenChat"),
                Catalog("Server browser", "SessionKeybindings.OpenServerBrowser"),
                Catalog("Games", "SessionKeybindings.OpenGames"),
                Catalog("Game history", "SessionKeybindings.OpenGameHistory"),
                Catalog("Music", "SessionKeybindings.OpenMusic"),
                Catalog("Server details", "SessionKeybindings.OpenServerDetails"),
                Catalog("Community reviews", "SessionKeybindings.OpenCommunityReviews"),
                Catalog("Browser", "SessionKeybindings.OpenBrowser"),
                Catalog("Copy invite", "SessionKeybindings.CopyInvite"),
            ]),
            new("Ui.Mods.Overlays",
            [
                Catalog("Server location", "SessionKeybindings.ToggleServerLocation"),
                Catalog("Clock", "SessionKeybindings.ToggleClock"),
                new(CrosshairId, "SessionKeybindings.ToggleCrosshair", CrosshairDefault, App.Settings.Prop.CrosshairShortcut ?? CrosshairDefault),
                Catalog("Keystrokes", "SessionKeybindings.ToggleKeystrokes"),
                Catalog(Voidstrap.Integrations.Keystrokes.KeystrokeOverlayWindow.ResetStatisticsCommand, "SessionKeybindings.ResetKeystrokeStatistics"),
                Catalog("Music island", "SessionKeybindings.ToggleMusicIsland"),
                new(ClipperSaveId, "Ui.Clipper.SaveClip", ClipperService.DefaultShortcut, ClipperService.SaveShortcut),
                new(ClipperRecordId, "Ui.Clipper.ToggleRecordingShortcut", ClipperService.DefaultShortcut, ClipperService.RecordShortcut),
            ]),
            new("Ui.OverlayStudio.LayerMusic",
            [
                Catalog("Play / pause", "SessionKeybindings.PlayPause"),
                Catalog("Previous track", "SessionKeybindings.PreviousTrack"),
                Catalog("Next track", "SessionKeybindings.NextTrack"),
                Catalog("Seek backward", "SessionKeybindings.SeekBackward"),
                Catalog("Seek forward", "SessionKeybindings.SeekForward"),
                Catalog("Volume down", "SessionKeybindings.VolumeDown"),
                Catalog("Volume up", "SessionKeybindings.VolumeUp"),
                Catalog("Mute", "SessionKeybindings.Mute"),
                Catalog("Expand / collapse island", "SessionKeybindings.ExpandCollapseIsland"),
                Catalog("Close / hide island", "SessionKeybindings.CloseHideIsland"),
            ]),
        ];
    }

    public void ReadBindings()
    {
        Dictionary<string, OverlayShortcut?> current = BuildGroups()
            .SelectMany(static group => group.Entries)
            .ToDictionary(static entry => entry.Id, static entry => entry.Binding);
        foreach (KeybindingEntry entry in AllEntries)
        {
            OverlayShortcut? binding = current[entry.Id];
            if (binding == null ? entry.Binding is { IsSet: true } : !binding.SameAs(entry.Binding))
                entry.Binding = binding;
        }
    }

    public void CancelRecording()
    {
        StopRecording();
        ShowStatus(null);
    }

    private IEnumerable<KeybindingEntry> AllEntries => _groups.SelectMany(static group => group.Entries);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string search = SearchBox.Text.Trim();
        if (search.Length == 0)
        {
            Groups.ItemsSource = _groups;
            return;
        }
        HashSet<KeybindingEntry> found = SearchFilter
            .Apply(
                _groups.SelectMany(static group => group.Entries.Select(entry => (Group: group, Entry: entry))),
                search,
                static item => [item.Entry.Command, item.Group.Title, item.Entry.IsSet ? item.Entry.Binding!.Describe() : null]
            )
            .Select(static item => item.Entry)
            .ToHashSet();
        Groups.ItemsSource = _groups
            .Select(group => new KeybindingGroup(group.TitleKey, group.Entries.Where(found.Contains)))
            .Where(static group => group.Entries.Count > 0)
            .ToList();
    }

    private void Binding_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: KeybindingEntry entry })
            return;
        if (ReferenceEquals(_recording, entry))
        {
            StopRecording();
            return;
        }
        StopRecording();
        _recording = entry;
        entry.IsRecording = true;
        Suspend(entry, true);
        if (Window.GetWindow(this) is { } window)
        {
            _recordingWindow = window;
            window.Deactivated += OnWindowDeactivated;
        }
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxGlobalHotkey.PausePlasmaShortcuts(true);
        ShowStatus(null);
        Focusable = true;
        Focus();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: KeybindingEntry entry })
            return;
        StopRecording();
        entry.Binding = new OverlayShortcut { Key = 0, Modifiers = 0 };
        Save(entry);
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: KeybindingEntry entry })
            return;
        StopRecording();
        entry.Binding = entry.Default ?? new OverlayShortcut { Key = 0, Modifiers = 0 };
        Save(entry);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        StopRecording();
        ShowStatus(null);
        foreach (KeybindingEntry entry in AllEntries.Where(static entry => entry.CanReset))
        {
            entry.Binding = entry.Default ?? new OverlayShortcut { Key = 0, Modifiers = 0 };
            Save(entry);
        }
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (_recording == null)
            return false;
        e.Handled = true;
        Key key = ShortcutInput.KeyOf(e);
        if (key == Key.Escape)
        {
            StopRecording();
            return true;
        }
        if (ShortcutInput.IsModifier(key))
            return true;

        OverlayShortcut candidate = ShortcutInput.Combine(key);
        if (ShortcutInput.Problem(candidate) is { } problem)
        {
            ShowStatus(problem);
            return true;
        }

        KeybindingEntry entry = _recording;
        KeybindingEntry? owner = AllEntries.FirstOrDefault(other => !ReferenceEquals(other, entry) && !(IsClipper(other.Id) && IsClipper(entry.Id)) && other.Binding?.SameAs(candidate) == true);
        if (owner != null)
        {
            ShowStatus(string.Format(Strings.Ui_Keybindings_AssignedHint, candidate.Describe(), owner.Command));
            return true;
        }
        if (
            Voidstrap.Utility.Platform.UsesLinuxHost
            && Voidstrap.Platform.Linux.LinuxGlobalHotkey.FindPlasmaOwner(candidate.Modifiers, candidate.Key) is { } plasmaOwner
        )
        {
            ShowStatus(string.Format(Strings.Ui_Keybindings_AssignedHint, candidate.Describe(), plasmaOwner));
            return true;
        }
        if (IsRegisteredGlobal(entry.Id) && !candidate.SameAs(entry.Binding) && !MenuContainer.TryShortcut(candidate))
        {
            ShowStatus(string.Format(Strings.Ui_Keybindings_UnavailableHint, candidate.Describe()));
            return true;
        }

        StopRecording();
        entry.Binding = candidate;
        Save(entry);
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!HandleKey(e))
            base.OnPreviewKeyDown(e);
    }

    private void StopRecording()
    {
        ReleaseRecordingWindow();
        if (_recording == null)
            return;
        Suspend(_recording, false);
        if (Voidstrap.Utility.Platform.UsesLinuxHost)
            Voidstrap.Platform.Linux.LinuxGlobalHotkey.PausePlasmaShortcuts(false);
        _recording.IsRecording = false;
        _recording = null;
    }

    private Window? _recordingWindow;

    private void ReleaseRecordingWindow()
    {
        if (_recordingWindow != null)
            _recordingWindow.Deactivated -= OnWindowDeactivated;
        _recordingWindow = null;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => StopRecording();

    private void ShowStatus(string? text)
    {
        StatusText.Text = text ?? string.Empty;
        StatusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static bool IsClipper(string id) => id is ClipperSaveId or ClipperRecordId;

    private static bool IsRegisteredGlobal(string id) => id is DockId or CrosshairId || IsClipper(id);

    private static void Suspend(KeybindingEntry entry, bool suspend)
    {
        switch (entry.Id)
        {
            case DockId: MenuContainer.SuspendSessionDockHotkey(suspend); break;
            case ClipperSaveId:
            case ClipperRecordId: MenuContainer.SuspendClipperHotkey(suspend); break;
            case CrosshairId: MenuContainer.SuspendCrosshairHotkey(suspend); break;
        }
    }

    private static void Save(KeybindingEntry entry)
    {
        OverlayShortcut binding = entry.Binding ?? new OverlayShortcut { Key = 0, Modifiers = 0 };
        switch (entry.Id)
        {
            case DockId:
                App.Settings.Prop.SessionDockShortcut = binding;
                MenuContainer.SyncSessionDockHotkey();
                break;
            case ClipperSaveId:
                (ClipperPreferences.FromSettings(App.Settings.Prop) with { SaveShortcut = binding.Copy() }).CopyTo(App.Settings.Prop);
                MenuContainer.SyncClipperHotkey();
                break;
            case ClipperRecordId:
                (ClipperPreferences.FromSettings(App.Settings.Prop) with { RecordShortcut = binding.Copy() }).CopyTo(App.Settings.Prop);
                MenuContainer.SyncClipperHotkey();
                break;
            case CrosshairId:
                App.Settings.Prop.CrosshairShortcut = binding;
                MenuContainer.SyncCrosshairHotkey();
                break;
            default:
                Dictionary<string, OverlayShortcut> saved = App.Settings.Prop.SessionKeybindings ??= [];
                if (binding.IsSet)
                    saved[entry.Id] = binding.Copy();
                else
                    saved.Remove(entry.Id);
                MenuContainer.SyncCatalogHotkeys();
                break;
        }
        App.Settings.SaveDeferred();
        entry.Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopRecording();
    }
}
