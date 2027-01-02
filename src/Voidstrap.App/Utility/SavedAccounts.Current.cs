using System.Security.Cryptography;
using Voidstrap.Integrations;

namespace Voidstrap.Utility;

public static partial class SavedAccounts
{
    private static readonly Dictionary<long, string> AvatarCache = new Dictionary<long, string>();
    private const int AvatarAttempts = 4;
    private const int MaxLaunchAvatarBytes = 256 * 1024;
    private static readonly TimeSpan AvatarRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly object LaunchPreviewGate = new();

    private sealed record LaunchAccountPreview(string LoginFingerprint, CurrentAccountInfo Account, byte[]? Avatar = null);

    private static CurrentAccountInfo? _current;
    private static (string Previous, string Current)? _liveLoginRotation;

    private static string? LaunchAccountPreviewPath => string.IsNullOrEmpty(Paths.Cache) ? null : Path.Combine(Paths.Cache, "LaunchAccount.json");

    public static CurrentAccountInfo? Current => _current;

    internal static long KnownUserId => _current?.UserId ?? ReadLiveLogin().UserId;

    internal sealed record LiveLogin(string? Fingerprint, long UserId);

    internal static LiveLogin ReadLiveLogin()
    {
        string? cookie = ReadLiveCookie();
        return string.IsNullOrEmpty(cookie)
            ? new LiveLogin(null, 0)
            : new LiveLogin(GetLoginFingerprint(cookie), FindLaunchAccountPreview(cookie)?.Account.UserId ?? 0);
    }

    internal static (CurrentAccountInfo? Account, byte[]? Avatar) ReadCachedLaunchAccount()
    {
        return ReadCachedLaunchAccountForCookie(ReadLiveCookie(), LaunchAccountPreviewPath);
    }

    private static (CurrentAccountInfo? Account, byte[]? Avatar) ReadCachedLaunchAccountForCookie(string? cookie, string? previewPath)
    {
        if (string.IsNullOrEmpty(cookie))
            return (null, null);
        LaunchAccountPreview? preview = FindLaunchAccountPreview(cookie, previewPath);
        return (preview?.Account, preview?.Avatar);
    }

    internal static (CurrentAccountInfo? Account, byte[]? Avatar) ReadCachedLaunchAccount(string loginPath, string previewPath)
    {
        if (!File.Exists(previewPath))
            return (null, null);
        LaunchAccountPreview? preview = FindLaunchAccountPreview(ReadLoginCookie(loginPath), previewPath);
        return (preview?.Account, preview?.Avatar);
    }

    private static LaunchAccountPreview? FindLaunchAccountPreview(string? cookie, string? previewPath = null)
    {
        if (string.IsNullOrEmpty(cookie))
            return null;
        LaunchAccountPreview? preview = ReadLaunchAccountPreview(previewPath);
        return preview?.LoginFingerprint == GetLoginFingerprint(cookie) ? preview : null;
    }

    private static string GetLoginFingerprint(string cookie) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    private static LaunchAccountPreview? ReadLaunchAccountPreview(string? path = null)
    {
        try
        {
            path ??= LaunchAccountPreviewPath;
            if (!File.Exists(path))
                return null;
            LaunchAccountPreview preview = JsonFile.Deserialize<LaunchAccountPreview>(path, maximumBytes: 512 * 1024);
            if (preview.Account is not { UserId: > 0 } || preview.LoginFingerprint is not { Length: 64 })
                return null;
            return preview.Avatar is { Length: > MaxLaunchAvatarBytes } ? preview with { Avatar = null } : preview;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static void SaveLaunchAccountPreview(CurrentAccountInfo account, string? cookie)
    {
        if (string.IsNullOrEmpty(cookie))
            return;
        lock (LaunchPreviewGate)
        {
            string fingerprint = GetLoginFingerprint(cookie);
            string? live = ReadLiveCookie();
            if (string.IsNullOrEmpty(live))
                return;
            string liveFingerprint = GetLoginFingerprint(live);
            if (fingerprint != liveFingerprint && _liveLoginRotation != (fingerprint, liveFingerprint))
                return;

            LaunchAccountPreview? previous = ReadLaunchAccountPreview();
            byte[]? avatar = null;
            if (previous?.Account.UserId == account.UserId)
            {
                account = account with { AvatarUrl = account.AvatarUrl ?? previous.Account.AvatarUrl };
                if (previous.Account.AvatarUrl == account.AvatarUrl)
                    avatar = previous.Avatar;
            }
            LaunchAccountPreview preview = new(liveFingerprint, account, avatar);
            if (preview != previous)
                WriteLaunchAccountPreview(preview);
        }
    }

    internal static void CacheLaunchAvatar(CurrentAccountInfo account, byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxLaunchAvatarBytes)
            return;
        lock (LaunchPreviewGate)
        {
            LaunchAccountPreview? preview = ReadLaunchAccountPreview();
            if (preview?.Account.UserId == account.UserId && preview.Account.AvatarUrl == account.AvatarUrl
                && !bytes.AsSpan().SequenceEqual(preview.Avatar))
                WriteLaunchAccountPreview(preview with { Avatar = bytes });
        }
    }

    private static void UpdateLaunchPreviewLogin(string previous, string rotated)
    {
        lock (LaunchPreviewGate)
        {
            string previousFingerprint = GetLoginFingerprint(previous);
            string rotatedFingerprint = GetLoginFingerprint(rotated);
            _liveLoginRotation = (previousFingerprint, rotatedFingerprint);
            if (ReadLaunchAccountPreview() is { } preview && preview.LoginFingerprint == previousFingerprint)
                WriteLaunchAccountPreview(preview with { LoginFingerprint = rotatedFingerprint });
        }
    }

    private static void WriteLaunchAccountPreview(LaunchAccountPreview preview)
    {
        const string LOG_IDENT = "SavedAccounts::WriteLaunchAccountPreview";
        try
        {
            if (LaunchAccountPreviewPath is { } path)
                JsonFile.SerializeAtomic(path, preview, createBackup: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The account preview could not be saved: " + ex.Message);
        }
    }

    internal static void ForgetLaunchAccount(long userId)
    {
        lock (LaunchPreviewGate)
        {
            if (ReadLaunchAccountPreview()?.Account.UserId == userId)
                ClearLaunchAccountPreview();
        }
    }

    private static void ClearLaunchAccountPreview(string? rejectedCookie = null)
    {
        const string LOG_IDENT = "SavedAccounts::ClearLaunchAccountPreview";
        lock (LaunchPreviewGate)
        {
            try
            {
                if (LaunchAccountPreviewPath is { } path && (rejectedCookie == null || FindLaunchAccountPreview(rejectedCookie) != null))
                    File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "The account preview could not be cleared: " + ex.Message);
            }
        }
    }

    public static async Task<CurrentAccountInfo?> RefreshCurrentAsync(CancellationToken token = default)
    {
        const string LOG_IDENT = "SavedAccounts::RefreshCurrentAsync";
        string? cookie = ReadLiveCookie();
        if (string.IsNullOrEmpty(cookie))
            return SetCurrent(null);
        CurrentAccountInfo? before = _current;
        RobloxAccount? account;
        try
        {
            account = await RobloxCookie.VerifyAccountAsync(cookie, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionFailure(ex))
        {
            App.Logger?.WriteWarning(LOG_IDENT, "Roblox could not confirm the signed in account, keeping the last known one: " + ex.Message);
            return _current != before ? _current : SetCurrent(FindLaunchAccountPreview(cookie)?.Account ?? _current);
        }
        token.ThrowIfCancellationRequested();
        if (_current != before)
            return _current;
        if (account == null)
        {
            ClearLaunchAccountPreview(cookie);
            return SetCurrent(null);
        }
        CurrentAccountInfo? known = FindLaunchAccountPreview(cookie)?.Account ?? before;
        string? avatar = known?.UserId == account.UserId ? known.AvatarUrl : null;
        CurrentAccountInfo info = new(account.UserId, account.Username, account.DisplayName, avatar);
        SaveLaunchAccountPreview(info, cookie);
        SetCurrent(info);
        Dictionary<long, string> avatars = await GetAvatarsAsync([account.UserId], token).ConfigureAwait(false);
        if (_current != info || !avatars.TryGetValue(account.UserId, out avatar))
            return _current;
        info = info with { AvatarUrl = avatar };
        SaveLaunchAccountPreview(info, cookie);
        return SetCurrent(info);
    }

    private static CurrentAccountInfo? SetCurrent(CurrentAccountInfo? account)
    {
        if (account == _current)
            return account;
        _current = account;
        RaiseChanged();
        return account;
    }

    public static async Task<Dictionary<long, string>> GetAvatarsAsync(IEnumerable<long> userIds, CancellationToken token = default)
    {
        Dictionary<long, string> result = new Dictionary<long, string>();
        List<long> missing = new List<long>();
        lock (AvatarCache)
        {
            foreach (long id in userIds.Where(id => id > 0).Distinct())
            {
                if (AvatarCache.TryGetValue(id, out string? url))
                    result[id] = url;
                else
                    missing.Add(id);
            }
        }
        for (int attempt = 0; attempt < AvatarAttempts && missing.Count > 0; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(AvatarRetryDelay, token).ConfigureAwait(false);
            await FetchAvatarsAsync(missing, result, token).ConfigureAwait(false);
            missing.RemoveAll(result.ContainsKey);
        }
        return result;
    }

    public static void InvalidateAvatar(long userId)
    {
        lock (AvatarCache)
            AvatarCache.Remove(userId);
    }

    private static async Task FetchAvatarsAsync(List<long> missing, Dictionary<long, string> result, CancellationToken token)
    {
        const string LOG_IDENT = "SavedAccounts::FetchAvatarsAsync";
        for (int i = 0; i < missing.Count; i += 100)
        {
            List<long> chunk = missing.GetRange(i, Math.Min(100, missing.Count - i));
            try
            {
                string url =
                    "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds="
                    + string.Join(",", chunk)
                    + "&size=150x150&format=Png&isCircular=false";
                using JsonDocument doc = JsonDocument.Parse(await Http.GetString(url, token).ConfigureAwait(false));
                if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (JsonElement el in data.EnumerateArray())
                {
                    long id = el.TryGetProperty("targetId", out JsonElement t) && t.TryGetInt64(out long l) ? l : 0;
                    string img = el.TryGetProperty("imageUrl", out JsonElement iu) ? iu.GetString() ?? "" : "";
                    string state = el.TryGetProperty("state", out JsonElement st) ? st.GetString() ?? "" : "";
                    if (id == 0 || string.IsNullOrEmpty(img) || state == "Pending")
                        continue;
                    result[id] = img;
                    lock (AvatarCache)
                        AvatarCache[id] = img;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Avatar fetch failed: " + ex.Message);
            }
        }
    }
}
