using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Voidstrap.Models.Persistable;
using Voidstrap.UI.Elements.ContextMenu;
using Wpf.Ui.Controls;

namespace Voidstrap.UI.Elements.Settings.Pages;

public partial class KeybindingsPage : UiPage
{
    private readonly ObservableCollection<KeybindingEntry> _entries;
    private KeybindingEntry? _recordingEntry;

    public KeybindingsPage()
    {
        InitializeComponent();
        _entries = new ObservableCollection<KeybindingEntry>(BuildEntries());
        Rows.ItemsSource = _entries;
        PreviewKeyDown += OnPreviewKeyDown;
        Unloaded += OnUnloaded;
    }

    private static IReadOnlyList<KeybindingEntry> BuildEntries()
    {
        OverlayShortcut dock = App.Settings.Prop.SessionDockShortcut ?? new OverlayShortcut();
        OverlayShortcut clipper = App.Settings.Prop.ClipperShortcut ?? new OverlayShortcut { Modifiers = OverlayShortcut.Alt, Key = 0x79 };
        OverlayShortcut crosshair = App.Settings.Prop.CrosshairShortcut ?? new OverlayShortcut { Modifiers = OverlayShortcut.Alt, Key = 0x58 };
        Dictionary<string, OverlayShortcut> saved = App.Settings.Prop.SessionKeybindings ??= [];

        KeybindingEntry Catalog(string command, string source)
        {
            saved.TryGetValue(command, out OverlayShortcut? savedBinding);
            return new KeybindingEntry(command, source, null, savedBinding?.Copy(), true);
        }

        return new List<KeybindingEntry>
        {
            new("Toggle Session Dock", "Session Dock", new OverlayShortcut(), dock, true),
            new("Close dock / active panel", "Session Dock", new OverlayShortcut { Key = 0x1B }, new OverlayShortcut { Key = 0x1B }, false),
            Catalog("Chat with friends", "Session Dock"),
            Catalog("Server browser", "Session Dock"),
            Catalog("Games", "Session Dock"),
            Catalog("Game history", "Session Dock"),
            Catalog("Music", "Session Dock"),
            Catalog("Server details", "Session Dock"),
            Catalog("Community reviews", "Session Dock"),
            Catalog("Browser", "Session Dock"),
            Catalog("Copy invite", "Session Dock"),
            Catalog("Server location", "Quick toggles"),
            Catalog("Clock", "Quick toggles"),
            new("Crosshair", "Crosshair", new OverlayShortcut { Modifiers = OverlayShortcut.Alt, Key = 0x58 }, crosshair, true),
            Catalog("Keystrokes", "Quick toggles"),
            Catalog("Music island", "Quick toggles"),
            new("Clipper", "Clipper", new OverlayShortcut { Modifiers = OverlayShortcut.Alt, Key = 0x79 }, clipper, true),
            Catalog("Previous track", "Music Island"),
            Catalog("Play / pause", "Music Island"),
            Catalog("Next track", "Music Island"),
            Catalog("Seek backward", "Music Island"),
            Catalog("Seek forward", "Music Island"),
            Catalog("Volume down", "Music Island"),
            Catalog("Volume up", "Music Island"),
            Catalog("Mute", "Music Island"),
            Catalog("Expand / collapse island", "Music Island"),
            Catalog("Close / hide island", "Music Island"),
        }.OrderBy(SourceRank).ThenBy(entry => entry.Command, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static int SourceRank(KeybindingEntry entry) => entry.Source switch
    {
        "Session Dock" => 0,
        "Quick toggles" => 1,
        "Crosshair" => 2,
        "Clipper" => 3,
        "Music Island" => 4,
        _ => 5,
    };

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        string search = SearchBox.Text.Trim();
        Rows.ItemsSource = string.IsNullOrEmpty(search)
            ? new ObservableCollection<KeybindingEntry>(_entries.OrderBy(SourceRank).ThenBy(entry => entry.Command, StringComparer.OrdinalIgnoreCase))
            : new ObservableCollection<KeybindingEntry>(_entries.Where(entry =>
                entry.Command.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.Source.Contains(search, StringComparison.OrdinalIgnoreCase)));
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: KeybindingEntry entry })
            StartRecording(entry);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: KeybindingEntry entry })
            StartRecording(entry);
    }

    private void Keybinding_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: KeybindingEntry entry } && entry.Configurable)
            StartRecording(entry);
    }

    private void CancelRecording_Click(object sender, RoutedEventArgs e) => CancelRecording();

    private void StartRecording(KeybindingEntry entry)
    {
        if (!entry.Configurable)
            return;
        _recordingEntry = entry;
        RecordingHint.Text = "Press a combination";
        CancelRecordingButton.Visibility = Visibility.Visible;
    }

    private void CancelRecording()
    {
        _recordingEntry = null;
        RecordingHint.Text = "";
        CancelRecordingButton.Visibility = Visibility.Collapsed;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_recordingEntry == null)
            return;
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            CancelRecording();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;
        ModifierKeys held = Keyboard.Modifiers;
        uint modifiers = 0;
        if (held.HasFlag(ModifierKeys.Control)) modifiers |= OverlayShortcut.Control;
        if (held.HasFlag(ModifierKeys.Alt)) modifiers |= OverlayShortcut.Alt;
        if (held.HasFlag(ModifierKeys.Shift)) modifiers |= OverlayShortcut.Shift;
        if (held.HasFlag(ModifierKeys.Windows)) modifiers |= OverlayShortcut.Windows;
        int modifierCount = (held.HasFlag(ModifierKeys.Control) ? 1 : 0) + (held.HasFlag(ModifierKeys.Alt) ? 1 : 0)
            + (held.HasFlag(ModifierKeys.Shift) ? 1 : 0) + (held.HasFlag(ModifierKeys.Windows) ? 1 : 0);
        if (modifierCount > 2)
        {
            RecordingHint.Text = "Maximum three keys";
            return;
        }
        OverlayShortcut candidate = new() { Modifiers = modifiers, Key = (uint)KeyInterop.VirtualKeyFromKey(key) };
        if (!candidate.IsSet)
        {
            RecordingHint.Text = "Use a modifier and another key";
            return;
        }
        KeybindingEntry entry = _recordingEntry;
        entry.Binding = candidate;
        entry.IsManuallySet = true;
        Save(entry);
        CancelRecording();
        RecordingHint.Text = "Saved";
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: KeybindingEntry entry })
            return;
        entry.Binding = entry.Default?.Copy();
        entry.IsManuallySet = false;
        Save(entry);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: KeybindingEntry entry })
            return;
        entry.Binding = new OverlayShortcut { Key = 0, Modifiers = 0 };
        entry.IsManuallySet = false;
        Save(entry);
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (KeybindingEntry entry in _entries.Where(static entry => entry.Configurable))
        {
            entry.Binding = entry.Default?.Copy();
            entry.IsManuallySet = false;
            Save(entry);
        }
    }

    private static void Save(KeybindingEntry entry)
    {
        OverlayShortcut binding = entry.Binding ?? new OverlayShortcut { Key = 0, Modifiers = 0 };
        if (entry.Id == "Toggle Session Dock")
        {
            App.Settings.Prop.SessionDockShortcut = binding;
            MenuContainer.SyncSessionDockHotkey();
        }
        else if (entry.Id == "Clipper")
        {
            App.Settings.Prop.ClipperShortcut = binding;
            MenuContainer.SyncClipperHotkey();
        }
        else if (entry.Id == "Crosshair")
        {
            App.Settings.Prop.CrosshairShortcut = binding;
            MenuContainer.SyncCrosshairHotkey();
        }
        else
        {
            Dictionary<string, OverlayShortcut> keybindings = App.Settings.Prop.SessionKeybindings ??= [];
            if (binding.IsSet) keybindings[entry.Id] = binding.Copy();
            else keybindings.Remove(entry.Id);
        }
        App.Settings.SaveDeferred();
        if (entry.Id != "Toggle Session Dock" && entry.Id != "Clipper" && entry.Id != "Crosshair")
            MenuContainer.SyncCatalogHotkeys();
        entry.Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        PreviewKeyDown -= OnPreviewKeyDown;
        Unloaded -= OnUnloaded;
    }

    public sealed class KeybindingEntry : INotifyPropertyChanged
    {
        private OverlayShortcut? _binding;
        private bool _isManuallySet;

        public KeybindingEntry(string id, string source, OverlayShortcut? defaultBinding, OverlayShortcut? binding, bool configurable)
        {
            Id = id;
            Command = id;
            Source = source;
            Default = defaultBinding?.Copy();
            _binding = binding?.Copy();
            Configurable = configurable;
            _isManuallySet = binding != null && !binding.SameAs(defaultBinding);
            Refresh();
        }

        public string Id { get; }
        public string Command { get; }
        public string Source { get; }
        public OverlayShortcut? Default { get; }
        public bool Configurable { get; }
        public ObservableCollection<string> KeyParts { get; } = new();
        public OverlayShortcut? Binding
        {
            get => _binding;
            set { _binding = value?.Copy(); Refresh(); }
        }
        public bool IsManuallySet
        {
            get => _isManuallySet;
            set { _isManuallySet = value; Refresh(); }
        }
        public bool CanEdit => Configurable && Binding?.IsSet == true;
        public bool CanAdd => Configurable && Binding?.IsSet != true;
        public bool CanReset => Configurable && Binding?.SameAs(Default) != true;
        public bool CanDelete => Configurable && Binding?.IsSet == true;
        public Visibility EmptyBindingVisibility => KeyParts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EditVisibility => CanEdit ? Visibility.Visible : Visibility.Collapsed;
        public Visibility AddVisibility => CanAdd ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ResetVisibility => Configurable ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DeleteVisibility => CanDelete ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NotConfigurableVisibility => Configurable ? Visibility.Collapsed : Visibility.Visible;

        public void Refresh()
        {
            KeyParts.Clear();
            if (Binding?.IsSet == true)
                foreach (string part in Binding.Describe().Split(new[] { " + " }, StringSplitOptions.None))
                    KeyParts.Add(part);
            Raise(nameof(CanEdit));
            Raise(nameof(CanAdd));
            Raise(nameof(CanReset));
            Raise(nameof(CanDelete));
            Raise(nameof(EditVisibility));
            Raise(nameof(AddVisibility));
            Raise(nameof(ResetVisibility));
            Raise(nameof(DeleteVisibility));
            Raise(nameof(EmptyBindingVisibility));
            Raise(nameof(NotConfigurableVisibility));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string name, [CallerMemberName] string? _ = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
