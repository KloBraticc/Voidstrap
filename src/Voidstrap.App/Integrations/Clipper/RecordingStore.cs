namespace Voidstrap.Integrations.Clipper;

internal static class RecordingStore
{
    private sealed class StoreData
    {
        public List<string> Favorites { get; set; } = [];

        public List<RecordingCollection> Collections { get; set; } = [];

        public List<string> Order { get; set; } = [];

        public int Sort { get; set; }
    }

    private const int MaxNameLength = 40;

    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    private static readonly object Gate = new();

    private static StoreData? _data;

    private static bool _canSave = true;

    private static string FilePath => Path.Combine(Paths.Library, "Recordings.json");

    private static StoreData Data => _data ??= Load();

    public static IReadOnlyList<RecordingCollection> Collections
    {
        get
        {
            lock (Gate)
                return [.. Data.Collections];
        }
    }

    public static IReadOnlyList<string> Order
    {
        get
        {
            lock (Gate)
                return [.. Data.Order];
        }
    }

    public static int Sort
    {
        get
        {
            lock (Gate)
                return Data.Sort;
        }
        set => Change(data => data.Sort = value);
    }

    public static bool IsFavorite(string path)
    {
        lock (Gate)
            return Data.Favorites.Contains(path, PathComparer);
    }

    public static void SetFavorite(IReadOnlyList<string> paths, bool favorite) =>
        Change(data => SetListed(data.Favorites, paths, favorite));

    public static void SetInCollection(string name, IReadOnlyList<string> paths, bool included) =>
        Change(data =>
        {
            if (Find(data, name) is { } collection)
                SetListed(collection.Items, paths, included);
        });

    public static string AddCollection(string name)
    {
        string added = "";
        Change(data =>
        {
            added = FreeName(data, name, null);
            data.Collections.Add(new RecordingCollection { Name = added });
        });
        return added;
    }

    public static string RenameCollection(string name, string newName)
    {
        string renamed = name;
        Change(data =>
        {
            if (Find(data, name) is { } collection)
                collection.Name = renamed = FreeName(data, newName, collection);
        });
        return renamed;
    }

    public static void DeleteCollection(string name) => Change(data => data.Collections.RemoveAll(collection => PathComparer.Equals(collection.Name, name)));

    public static void SetOrder(IReadOnlyList<string> paths) => Change(data => data.Order = [.. paths]);

    public static void Renamed(string path, string newPath) =>
        Change(data =>
        {
            foreach (List<string> list in Lists(data))
            {
                for (int index = 0; index < list.Count; index++)
                {
                    if (PathComparer.Equals(list[index], path))
                        list[index] = newPath;
                }
            }
        });

    public static void Forget(IReadOnlyList<string> paths) =>
        Change(data =>
        {
            foreach (List<string> list in Lists(data))
                list.RemoveAll(item => paths.Contains(item, PathComparer));
        });

    private static IEnumerable<List<string>> Lists(StoreData data) => [data.Favorites, data.Order, .. data.Collections.Select(static collection => collection.Items)];

    private static RecordingCollection? Find(StoreData data, string name) => data.Collections.Find(collection => PathComparer.Equals(collection.Name, name));

    private static string FreeName(StoreData data, string name, RecordingCollection? owner)
    {
        string wanted = name.Trim();
        if (wanted.Length > MaxNameLength)
            wanted = wanted[..MaxNameLength].Trim();
        string free = wanted;
        for (int number = 2; Find(data, free) is { } taken && taken != owner; number++)
            free = $"{wanted} ({number})";
        return free;
    }

    private static void SetListed(List<string> list, IReadOnlyList<string> paths, bool listed)
    {
        list.RemoveAll(item => paths.Contains(item, PathComparer));
        if (listed)
            list.AddRange(paths);
    }

    private static void Change(Action<StoreData> change)
    {
        const string LOG_IDENT = "RecordingStore::Change";
        lock (Gate)
        {
            change(Data);
            if (!_canSave)
                return;
            try
            {
                Directory.CreateDirectory(Paths.Library);
                JsonFile.SerializeAtomic(FilePath, Data, JsonOptions.Indented);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The recording collections could not be saved: " + ex.Message);
            }
        }
    }

    private static StoreData Load()
    {
        const string LOG_IDENT = "RecordingStore::Load";
        if (JsonFile.TryLoad(FilePath, JsonOptions.Tolerant, out StoreData? stored, out _, out Exception? failure) && stored != null)
            return stored;
        if (failure is IOException or UnauthorizedAccessException && File.Exists(FilePath))
        {
            _canSave = false;
            App.Logger.WriteWarning(LOG_IDENT, "The recording collections could not be read, so they are left untouched: " + failure.Message);
        }
        return new StoreData();
    }
}
