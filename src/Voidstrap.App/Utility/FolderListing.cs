using System.Buffers;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Voidstrap.Utility;

internal readonly record struct ListedFile(long Length, long WrittenTicks, long CreatedTicks);

internal sealed class FolderListing
{
    private readonly Dictionary<string, ListedFile> _files = new(Paths.PathComparer);

    public FolderListing(string folder, bool skipInaccessible = false)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!Directory.Exists(Root))
            return;
        FileSystemEnumerable<(string Path, ListedFile File)> found = new(
            Root,
            static (ref FileSystemEntry entry) =>
                (entry.ToFullPath(), new ListedFile(entry.Length, entry.LastWriteTimeUtc.UtcTicks, entry.CreationTimeUtc.UtcTicks)),
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = skipInaccessible, AttributesToSkip = 0 }
        )
        {
            ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory,
        };
        foreach ((string path, ListedFile file) in found)
            _files[path[(Root.Length + 1)..]] = file;
    }

    public string Root { get; }

    public int Count => _files.Count;

    public IEnumerable<string> RelativePaths => _files.Keys;

    public bool Contains(string relative) => _files.ContainsKey(relative);

    public bool TryGet(string relative, out ListedFile file) => _files.TryGetValue(relative, out file);

    public string Fingerprint()
    {
        ArrayBufferWriter<byte> content = new(_files.Count * 192 + 64);
        foreach ((string path, ListedFile file) in _files)
        {
            content.Write(MemoryMarshal.AsBytes(path.AsSpan()));
            content.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<ListedFile>(in file)));
        }
        return Convert.ToHexString(SHA256.HashData(content.WrittenSpan));
    }
}
