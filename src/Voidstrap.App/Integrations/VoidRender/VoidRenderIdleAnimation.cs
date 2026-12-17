namespace Voidstrap.Integrations.VoidRender;

internal static partial class VoidRenderIdleAnimation
{
    private const long DefaultR15Idle = 507766388;

    private const long DefaultR6Idle = 180435571;

    private const string FilePrefix = "idle-";

    private const string FileExtension = ".rbxm";

    public static async Task<string?> FetchAsync(long userId, string avatarDirectory, CancellationToken token)
    {
        const string LOG_IDENT = "VoidRenderIdleAnimation::FetchAsync";
        if (userId <= 0 || string.IsNullOrEmpty(avatarDirectory) || !Directory.Exists(avatarDirectory))
            return null;
        try
        {
            string body = await Http.GetString("https://avatar.roblox.com/v1/users/" + userId.ToString(CultureInfo.InvariantCulture) + "/avatar", token).ConfigureAwait(false);
            bool r6 = false;
            long pack = 0;
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("playerAvatarType", out JsonElement type) && type.ValueKind == JsonValueKind.String)
                    r6 = string.Equals(type.GetString(), "R6", StringComparison.OrdinalIgnoreCase);
                if (root.TryGetProperty("assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement asset in assets.EnumerateArray())
                    {
                        if (asset.TryGetProperty("assetType", out JsonElement assetType)
                            && assetType.ValueKind == JsonValueKind.Object
                            && assetType.TryGetProperty("name", out JsonElement typeName)
                            && typeName.GetString() == "IdleAnimation"
                            && asset.TryGetProperty("id", out JsonElement id)
                            && id.TryGetInt64(out long value))
                        {
                            pack = value;
                            break;
                        }
                    }
                }
            }
            string? cookie = RobloxCookie.Get();
            long animation = r6 ? DefaultR6Idle : DefaultR15Idle;
            if (!r6 && pack > 0 && await RobloxAvatar.DownloadAssetAsync(pack, cookie, token).ConfigureAwait(false) is byte[] packBytes)
            {
                long found = FindIdleAnimation(packBytes);
                if (found > 0)
                    animation = found;
                else
                    App.Logger.WriteLine(LOG_IDENT, "The equipped idle animation pack had no idle animation, so the default is used");
            }
            string path = Path.Combine(avatarDirectory, FilePrefix + animation.ToString(CultureInfo.InvariantCulture) + FileExtension);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                return path;
            byte[]? bytes = await RobloxAvatar.DownloadAssetAsync(animation, cookie, token).ConfigureAwait(false);
            if (bytes == null || bytes.Length < 16)
            {
                App.Logger.WriteLine(LOG_IDENT, "The idle animation could not be downloaded");
                return null;
            }
            foreach (string stale in Directory.EnumerateFiles(avatarDirectory, FilePrefix + "*" + FileExtension))
            {
                try
                {
                    File.Delete(stale);
                }
                catch (IOException)
                {
                }
            }
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(temp, bytes, token).ConfigureAwait(false);
            File.Move(temp, path, true);
            App.Logger.WriteLine(LOG_IDENT, "Saved idle animation " + animation.ToString(CultureInfo.InvariantCulture));
            return path;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or UnauthorizedAccessException)
        {
            App.Logger.WriteLine(LOG_IDENT, "The idle animation could not be prepared: " + ex.Message);
            return null;
        }
    }

    private static long FindIdleAnimation(byte[] pack)
    {
        List<RbxmInstance> roots = RbxmModelParser.ReadTree(pack);
        List<RbxmInstance> all = roots.Concat(roots.SelectMany(r => r.Descendants())).ToList();
        RbxmInstance? idle = all.FirstOrDefault(i => i.Name == "idle") ?? all.FirstOrDefault(i => i.ClassName == "Animation")?.Parent;
        string? uri = idle?.Children.FirstOrDefault(c => c.ClassName == "Animation")?.Strings.GetValueOrDefault("AnimationId");
        if (uri == null)
            return 0;
        Match match = QueryPattern().Match(uri);
        if (!match.Success)
            match = TrailingPattern().Match(uri);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;
    }

    [GeneratedRegex("[?&]id=(\\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex QueryPattern();

    [GeneratedRegex("(\\d{3,})\\s*$")]
    private static partial Regex TrailingPattern();
}
