using System.Collections.ObjectModel;

namespace Voidstrap.Models;

public sealed class KeybindingGroup
{
    public KeybindingGroup(string titleKey, IEnumerable<KeybindingEntry> entries)
    {
        TitleKey = titleKey;
        Entries = new ObservableCollection<KeybindingEntry>(entries);
    }

    public string TitleKey { get; }

    public string Title => Strings.ResourceManager.GetString(TitleKey, Strings.Culture) ?? TitleKey;

    public ObservableCollection<KeybindingEntry> Entries { get; }
}
