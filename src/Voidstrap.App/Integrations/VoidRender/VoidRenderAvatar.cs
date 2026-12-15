using System.Security.Cryptography;

namespace Voidstrap.Integrations.VoidRender;

internal sealed record VoidRenderAvatarFiles(string ObjPath, string MtlPath);

internal static class VoidRenderAvatar
{
    private const long MaxAssetBytes = 32L * 1024 * 1024;

    private const int MaxPollAttempts = 12;

    private const int MaxTextures = 64;

    private const string ObjFileName = "avatar.obj";

    private const string MtlFileName = "avatar.mtl";

    private static readonly TimeSpan PollDelay = TimeSpan.FromSeconds(2);

    public static string CdnUrl(string hash)
    {
        int value = 31;
        foreach (char character in hash)
            value ^= character;
        return "https://t" + (value % 8).ToString(CultureInfo.InvariantCulture) + ".rbxcdn.com/" + hash;
    }

    public static async Task<VoidRenderAvatarFiles?> FetchAsync(long userId, CancellationToken token)
    {
        const string LOG_IDENT = "VoidRenderAvatar::FetchAsync";
        if (userId <= 0)
            return null;
        try
        {
            string? manifestUrl = await ResolveManifestUrlAsync(userId, token).ConfigureAwait(false);
            if (manifestUrl == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "The 3D avatar was not ready in time");
                return null;
            }
            string version = VersionKey(manifestUrl);
            string root = UserDirectory(userId);
            string directory = Path.Combine(root, version);
            VoidRenderAvatarFiles? cached = Complete(directory);
            if (cached != null)
                return cached;
            string manifestJson = await Http.GetString(manifestUrl, token).ConfigureAwait(false);
            using JsonDocument manifest = JsonDocument.Parse(manifestJson);
            JsonElement element = manifest.RootElement;
            string? objHash = element.TryGetProperty("obj", out JsonElement obj) ? obj.GetString() : null;
            string? mtlHash = element.TryGetProperty("mtl", out JsonElement mtl) ? mtl.GetString() : null;
            if (!IsHash(objHash) || !IsHash(mtlHash))
            {
                App.Logger.WriteLine(LOG_IDENT, "The avatar manifest had no usable mesh or material file");
                return null;
            }
            List<string> textures = new();
            if (element.TryGetProperty("textures", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement texture in list.EnumerateArray())
                {
                    if (texture.GetString() is { } hash && IsHash(hash) && !textures.Contains(hash) && textures.Count < MaxTextures)
                        textures.Add(hash);
                }
            }
            string staging = directory + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Directory.CreateDirectory(staging);
            try
            {
                await DownloadAsync(CdnUrl(objHash!), Path.Combine(staging, ObjFileName), token).ConfigureAwait(false);
                foreach (string texture in textures)
                    await DownloadAsync(CdnUrl(texture), Path.Combine(staging, texture), token).ConfigureAwait(false);
                await DownloadAsync(CdnUrl(mtlHash!), Path.Combine(staging, MtlFileName), token).ConfigureAwait(false);
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
                Directory.Move(staging, directory);
            }
            finally
            {
                TryDeleteDirectory(staging);
            }
            foreach (string stale in Directory.EnumerateFileSystemEntries(root))
            {
                if (!string.Equals(stale, directory, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteDirectory(stale);
                    TryDelete(stale);
                }
            }
            App.Logger.WriteLine(LOG_IDENT, "Downloaded the 3D avatar with " + textures.Count.ToString(CultureInfo.InvariantCulture) + " textures");
            return Complete(directory);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine(LOG_IDENT, "The 3D avatar could not be downloaded: " + ex.Message);
            return null;
        }
    }

    public static VoidRenderAvatarFiles? FindCached(long userId)
    {
        string root = UserDirectory(userId);
        if (!Directory.Exists(root))
            return null;
        return Directory.EnumerateDirectories(root)
            .Where(directory => !directory.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .Select(Complete)
            .FirstOrDefault(files => files != null);
    }

    private static string UserDirectory(long userId) =>
        Path.Combine(Paths.Cache, "GameClient", "Avatar", userId.ToString(CultureInfo.InvariantCulture));

    private static VoidRenderAvatarFiles? Complete(string directory)
    {
        string obj = Path.Combine(directory, ObjFileName);
        string mtl = Path.Combine(directory, MtlFileName);
        return File.Exists(obj) && File.Exists(mtl) ? new VoidRenderAvatarFiles(obj, mtl) : null;
    }

    private static string VersionKey(string manifestUrl)
    {
        string segment = new Uri(manifestUrl).AbsolutePath.Trim('/');
        string key = new string(segment.Where(character => char.IsAsciiLetterOrDigit(character) || character == '-').ToArray());
        if (key.Length is 0 or > 120)
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifestUrl)))[..32];
        return key;
    }

    private static async Task<string?> ResolveManifestUrlAsync(long userId, CancellationToken token)
    {
        const string LOG_IDENT = "VoidRenderAvatar::ResolveManifestUrlAsync";
        string url = "https://thumbnails.roblox.com/v1/users/avatar-3d?userId=" + userId.ToString(CultureInfo.InvariantCulture);
        for (int attempt = 0; attempt < MaxPollAttempts; attempt++)
        {
            string? json = await RobloxCookie.GetAuthenticatedStringAsync(url, token).ConfigureAwait(false);
            if (json == null)
            {
                App.Logger.WriteLine(LOG_IDENT, "The 3D avatar request needs a signed in Roblox account");
                return null;
            }
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            string state = root.TryGetProperty("state", out JsonElement stateElement) ? stateElement.GetString() ?? "" : "";
            if (string.Equals(state, "Completed", StringComparison.OrdinalIgnoreCase)
                && root.TryGetProperty("imageUrl", out JsonElement imageUrl)
                && imageUrl.GetString() is { Length: > 0 } manifest
                && Uri.TryCreate(manifest, UriKind.Absolute, out Uri? uri)
                && uri.Scheme == Uri.UriSchemeHttps)
                return manifest;
            if (string.Equals(state, "Error", StringComparison.OrdinalIgnoreCase) || string.Equals(state, "Blocked", StringComparison.OrdinalIgnoreCase))
                return null;
            await Task.Delay(PollDelay, token).ConfigureAwait(false);
        }
        return null;
    }

    private static async Task DownloadAsync(string url, string path, CancellationToken token)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using HttpResponseMessage response = await App.HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await Http.DownloadToFileBoundedAsync(response.Content, temp, MaxAssetBytes, token).ConfigureAwait(false);
            File.Move(temp, path, true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static bool IsHash(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
