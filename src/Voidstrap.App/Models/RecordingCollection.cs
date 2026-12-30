namespace Voidstrap.Models;

public sealed class RecordingCollection
{
    public string Name { get; set; } = "";

    public List<string> Items { get; set; } = [];

    public bool Contains(string path) => Items.Contains(path, StringComparer.OrdinalIgnoreCase);
}
