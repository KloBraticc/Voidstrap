namespace Voidstrap.Integrations.VoidRender;

internal sealed record VoidRenderAvatarFiles(string ObjPath, string TexturePath);

internal static class VoidRenderAvatar
{
    private const long MaxAssetBytes = 32L * 1024 * 1024;

    private const int MaxPollAttempts = 12;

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
            string manifestJson = await Http.GetString(manifestUrl, token).ConfigureAwait(false);
            using JsonDocument manifest = JsonDocument.Parse(manifestJson);
            JsonElement root = manifest.RootElement;
            string? objHash = root.TryGetProperty("obj", out JsonElement obj) ? obj.GetString() : null;
            string? textureHash = null;
            if (root.TryGetProperty("textures", out JsonElement textures) && textures.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement texture in textures.EnumerateArray())
                {
                    textureHash = texture.GetString();
                    if (!string.IsNullOrWhiteSpace(textureHash))
                        break;
                }
            }
            if (!IsHash(objHash) || !IsHash(textureHash))
            {
                App.Logger.WriteLine(LOG_IDENT, "The avatar manifest had no usable mesh or texture");
                return null;
            }
            string directory = Path.Combine(Paths.Cache, "GameClient", "Avatar", userId.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(directory);
            string objPath = Path.Combine(directory, objHash + ".obj");
            string texturePath = Path.Combine(directory, textureHash + ".png");
            await DownloadAsync(CdnUrl(objHash!), objPath, token).ConfigureAwait(false);
            await DownloadAsync(CdnUrl(textureHash!), texturePath, token).ConfigureAwait(false);
            foreach (string stale in Directory.EnumerateFiles(directory))
            {
                if (!string.Equals(stale, objPath, StringComparison.OrdinalIgnoreCase) && !string.Equals(stale, texturePath, StringComparison.OrdinalIgnoreCase))
                    TryDelete(stale);
            }
            return new VoidRenderAvatarFiles(objPath, texturePath);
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
        string directory = Path.Combine(Paths.Cache, "GameClient", "Avatar", userId.ToString(CultureInfo.InvariantCulture));
        if (!Directory.Exists(directory))
            return null;
        string? obj = Directory.EnumerateFiles(directory, "*.obj").FirstOrDefault();
        string? texture = Directory.EnumerateFiles(directory, "*.png").FirstOrDefault();
        return obj != null && texture != null ? new VoidRenderAvatarFiles(obj, texture) : null;
    }

    private static async Task<string?> ResolveManifestUrlAsync(long userId, CancellationToken token)
    {
        string url = "https://thumbnails.roblox.com/v1/users/avatar-3d?userId=" + userId.ToString(CultureInfo.InvariantCulture);
        for (int attempt = 0; attempt < MaxPollAttempts; attempt++)
        {
            string json = await Http.GetString(url, token).ConfigureAwait(false);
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
        if (File.Exists(path) && new FileInfo(path).Length > 0)
            return;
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
}
