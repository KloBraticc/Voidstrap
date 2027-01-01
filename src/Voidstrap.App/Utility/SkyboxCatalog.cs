using System.Security.Cryptography;

namespace Voidstrap.Utility;

internal static class SkyboxCatalog
{
    private const string TreeUrl = "https://api.github.com/repos/KloBraticc/SkyboxPackV2/git/trees/main?recursive=1";

    private const string RawBaseUrl = "https://raw.githubusercontent.com/KloBraticc/SkyboxPackV2/main/";

    private const int MaxFaceBytes = 16777216;

    private const int DownloadAttempts = 3;

    private static readonly TimeSpan FaceTimeout = TimeSpan.FromSeconds(60);

    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    private static Dictionary<string, Dictionary<string, string>>? _online;

    private static string CachePath => Path.Combine(Paths.SkyboxPack, "Catalog.json");

    public static bool ListLoaded => _online != null;

    public static string FolderOf(string name) => Path.Combine(Paths.SkyboxPack, name);

    public static bool IsSafeName(string? name)
    {
        return !string.IsNullOrWhiteSpace(name)
            && name.Length <= 128
            && name != "."
            && name != ".."
            && name.IndexOfAny(['/', '\\', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0;
    }

    public static IReadOnlyList<string> SavedNames()
    {
        const string LOG_IDENT = "SkyboxCatalog::SavedNames";

        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            names.UnionWith(LoadSaved().Keys);
            if (Directory.Exists(Paths.SkyboxPack))
                names.UnionWith(
                    Directory
                        .EnumerateDirectories(Paths.SkyboxPack)
                        .Where(directory => App.SkyboxFileNames.All(face => File.Exists(Path.Combine(directory, face))))
                        .Select(directory => Path.GetFileName(directory))
                );
        }
        catch (Exception ex)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The saved skyboxes could not be read: " + ex.Message);
        }
        return Sort(names);
    }

    public static async Task<IReadOnlyList<string>> RefreshAsync(CancellationToken token)
    {
        const string LOG_IDENT = "SkyboxCatalog::Refresh";

        if (_online != null)
            return Sort(_online.Keys);
        Dictionary<string, Dictionary<string, string>> packs = ParseTree(await Http.GetString(TreeUrl, token).ConfigureAwait(false));
        if (packs.Count == 0)
            throw new InvalidDataException("The skybox list is empty");
        _online = packs;
        try
        {
            Directory.CreateDirectory(Paths.SkyboxPack);
            JsonFile.SerializeAtomic(CachePath, packs, JsonOptions.Compact, createBackup: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteWarning(LOG_IDENT, "The skybox list could not be saved: " + ex.Message);
        }
        return Sort(packs.Keys);
    }

    public static async Task<string> EnsurePackAsync(string name, CancellationToken token)
    {
        const string LOG_IDENT = "SkyboxCatalog::EnsurePack";

        if (!IsSafeName(name))
            throw new InvalidDataException("The selected skybox name is invalid");
        string folder = FolderOf(name);
        await DownloadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Dictionary<string, string>? hashes = _online?.GetValueOrDefault(name);
            bool present = SkyboxImageConverter.IsValidPackDirectory(folder);
            if (present && (hashes == null || App.SkyboxFileNames.All(face => IsCurrent(Path.Combine(folder, face), hashes[face]))))
                return folder;
            try
            {
                await DownloadAsync(name, folder, hashes, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (present && !token.IsCancellationRequested)
            {
                App.Logger.WriteWarning(LOG_IDENT, "The " + name + " skybox could not be updated, keeping the saved copy: " + ex.Message);
            }
            return folder;
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    private static Dictionary<string, Dictionary<string, string>> LoadSaved()
    {
        return JsonFile.TryLoad(CachePath, null, out Dictionary<string, Dictionary<string, string>>? saved, out _, out _)
            ? saved!
            : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(Resource.Get("SkyboxCatalog.json")) ?? [];
    }

    private static IReadOnlyList<string> Sort(IEnumerable<string> names) =>
        [.. names.Where(IsSafeName).Order(StringComparer.CurrentCultureIgnoreCase)];

    private static Dictionary<string, Dictionary<string, string>> ParseTree(string json)
    {
        Dictionary<string, Dictionary<string, string>> packs = new(StringComparer.OrdinalIgnoreCase);
        using JsonDocument document = JsonDocument.Parse(json);
        foreach (JsonElement entry in document.RootElement.GetProperty("tree").EnumerateArray())
        {
            if (entry.GetProperty("type").GetString() != "blob")
                continue;
            string[] parts = (entry.GetProperty("path").GetString() ?? string.Empty).Split('/');
            if (
                parts.Length != 2
                || !IsSafeName(parts[0])
                || !App.SkyboxFileNames.Contains(parts[1], StringComparer.Ordinal)
                || entry.GetProperty("size").GetInt64() is <= 0 or > MaxFaceBytes
            )
                continue;
            if (!packs.TryGetValue(parts[0], out Dictionary<string, string>? faces))
                packs[parts[0]] = faces = new(StringComparer.OrdinalIgnoreCase);
            faces[parts[1]] = entry.GetProperty("sha").GetString() ?? string.Empty;
        }
        foreach (string incomplete in packs.Where(pack => pack.Value.Count != App.SkyboxFileNames.Length).Select(pack => pack.Key).ToArray())
            packs.Remove(incomplete);
        return packs;
    }

    private static async Task DownloadAsync(string name, string folder, Dictionary<string, string>? hashes, CancellationToken token)
    {
        const string LOG_IDENT = "SkyboxCatalog::Download";

        string staging = folder + ".new." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(staging);
            await Parallel.ForEachAsync(
                App.SkyboxFileNames,
                new ParallelOptions { MaxDegreeOfParallelism = App.SkyboxFileNames.Length, CancellationToken = token },
                async (face, faceToken) =>
                    await DownloadFaceAsync(name, face, Path.Combine(staging, face), hashes?[face], faceToken).ConfigureAwait(false)
            ).ConfigureAwait(false);
            if (!SkyboxImageConverter.IsValidPackDirectory(staging))
                throw new InvalidDataException("The downloaded skybox is incomplete");
            SkyboxImageConverter.ReplaceDirectory(staging, folder);
            App.Logger.WriteLine(LOG_IDENT, "Downloaded the " + name + " skybox");
        }
        finally
        {
            SkyboxImageConverter.TryDeleteDirectory(staging);
        }
    }

    private static async Task DownloadFaceAsync(string name, string face, string destination, string? hash, CancellationToken token)
    {
        string url = RawBaseUrl + Uri.EscapeDataString(name) + "/" + Uri.EscapeDataString(face);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(FaceTimeout);
                using HttpResponseMessage response = await App.HttpClient
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await Http.DownloadToFileBoundedAsync(response.Content, destination, MaxFaceBytes, timeout.Token).ConfigureAwait(false);
                if (hash != null && !IsCurrent(destination, hash))
                    throw new InvalidDataException("The " + face + " download does not match the skybox list");
                return;
            }
            catch (Exception) when (attempt < DownloadAttempts && !token.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), token).ConfigureAwait(false);
            }
        }
    }

    private static bool IsCurrent(string path, string gitHash)
    {
        byte[] bytes = File.ReadAllBytes(path);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\0"));
        hash.AppendData(bytes);
        return Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(gitHash, StringComparison.OrdinalIgnoreCase);
    }
}
