using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;

namespace Voidstrap.Models;

public sealed class KeybindingEntry : INotifyPropertyChanged
{
    private OverlayShortcut? _binding;
    private bool _isRecording;

    public KeybindingEntry(string id, string textKey, OverlayShortcut? defaultBinding, OverlayShortcut? binding)
    {
        Id = id;
        TextKey = textKey;
        Default = defaultBinding?.Copy();
        _binding = binding?.Copy();
        Refresh();
    }

    public string Id { get; }

    public string TextKey { get; }

    public string Command => Strings.ResourceManager.GetString(TextKey, Strings.Culture) ?? Id;

    public OverlayShortcut? Default { get; }

    public ObservableCollection<string> KeyParts { get; } = new();

    public OverlayShortcut? Binding
    {
        get => _binding;
        set
        {
            _binding = value?.Copy();
            Refresh();
        }
    }

    public bool IsRecording
    {
        get => _isRecording;
        set
        {
            _isRecording = value;
            Raise(nameof(IsRecording));
            Raise(nameof(KeysVisibility));
            Raise(nameof(NoneVisibility));
            Raise(nameof(RecordingVisibility));
        }
    }

    public bool IsSet => Binding?.IsSet == true;

    public bool CanReset => Binding?.IsSet == true ? Binding.SameAs(Default) != true : Default?.IsSet == true;

    public Visibility KeysVisibility => IsSet && !IsRecording ? Visibility.Visible : Visibility.Collapsed;

    public Visibility NoneVisibility => !IsSet && !IsRecording ? Visibility.Visible : Visibility.Collapsed;

    public Visibility RecordingVisibility => IsRecording ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ClearVisibility => IsSet ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ResetVisibility => CanReset ? Visibility.Visible : Visibility.Collapsed;

    public void Refresh()
    {
        KeyParts.Clear();
        if (Binding?.IsSet == true)
        {
            foreach (string part in Binding.Describe().Split(" + "))
                KeyParts.Add(part);
        }
        Raise(nameof(Command));
        Raise(nameof(IsSet));
        Raise(nameof(CanReset));
        Raise(nameof(KeysVisibility));
        Raise(nameof(NoneVisibility));
        Raise(nameof(ClearVisibility));
        Raise(nameof(ResetVisibility));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
