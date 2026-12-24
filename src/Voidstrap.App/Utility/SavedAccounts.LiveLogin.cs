using Voidstrap.Integrations;
using Voidstrap.Platform.Linux;
using Voidstrap.Platform.MacOS;

namespace Voidstrap.Utility;

public static partial class SavedAccounts
{
    private const string RosemaryCookieName = ".ROBLOSECURITY";
    private const string RosemaryCookieDomain = "roblox.com";
    private const string MocktailSecretName = "space.bigrat.mocktail.Cookie";

    private static readonly TimeSpan LoginCheckTimeout = TimeSpan.FromSeconds(6);

    private static DateTime _mocktailSecretReadAt = DateTime.MinValue;
    private static string? _mocktailSecretCookie;

    private static bool UsesRosemaryAccountStore => Platform.UsesLinuxHost && LinuxRuntimeChoice.PlayerUsesRosemary;

    private static bool UsesMocktailAccountStore => Platform.UsesLinuxHost && LinuxRuntimeChoice.PlayerUsesMocktail;

    private static bool UsesLoginFile => !UsesRosemaryAccountStore && !UsesMocktailAccountStore;

    private static string PreviousSessionPath => Path.Combine(Paths.AccountBackups, "_previous_session.dat");

    internal static string LiveCookiePath =>
        UsesRosemaryAccountStore ? LinuxRosemary.GuestCookieStore
        : UsesMocktailAccountStore && Platform.RuntimeHost is LinuxPlatformHost host ? host.MocktailRuntime.CookieFilePath
        : Platform.UsesLinuxHost ? RobloxCookie.SoberCookiePath
        : Platform.IsMacOS ? MacOSBinaryCookies.RobloxPlayerStore
        : App.RobloxCookiesFilePath;

    internal static string? ReadLiveCookie()
    {
        const string LOG_IDENT = "SavedAccounts::ReadLiveCookie";
        string path = LiveCookiePath;
        string? fileCookie = ReadLoginCookie(path);
        if (!string.IsNullOrEmpty(fileCookie) || !UsesMocktailAccountStore || File.Exists(path))
            return fileCookie;
        if (DateTime.UtcNow - _mocktailSecretReadAt < TimeSpan.FromSeconds(2))
            return _mocktailSecretCookie;
        _mocktailSecretReadAt = DateTime.UtcNow;
        _mocktailSecretCookie = null;
        if (Platform.RuntimeHost is not LinuxPlatformHost host)
            return null;
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(2));
            var read = Task.Run(() => host.SecureStore.GetAsync(MocktailSecretName, path, timeout.Token));
            if (!read.Wait(TimeSpan.FromSeconds(3)))
            {
                App.Logger?.WriteLine(LOG_IDENT, "The Mocktail secure login did not answer in time, continuing without it");
                return null;
            }
            var result = read.Result;
            if (result.Succeeded && result.Value != null && result.Value.Found && !string.IsNullOrEmpty(result.Value.Value))
                _mocktailSecretCookie = RobloxCookie.ExtractCookieFromText(result.Value.Value);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The Mocktail secure login could not be read: " + ex.GetType().Name);
        }
        return _mocktailSecretCookie;
    }

    private static string? ReadLoginCookie(string path) =>
        UsesRosemaryAccountStore && string.Equals(path, LiveCookiePath, StringComparison.Ordinal)
            ? LinuxRosemary.ReadCookie(RosemaryCookieName, RosemaryCookieDomain)
            : RobloxCookie.ExtractCookieFromDat(path);

    private static bool WriteRosemaryCookie(string? cookie) =>
        LinuxRosemary.WriteCookie(RosemaryCookieName, RosemaryCookieDomain, cookie);

    private static bool WriteMocktailCookie(string cookie)
    {
        const string LOG_IDENT = "SavedAccounts::WriteMocktailCookie";
        if (string.IsNullOrWhiteSpace(cookie) || cookie.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return false;
        string path = LiveCookiePath;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(RosemaryCookieName + "=" + cookie + "\n");
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, path, true);
            _mocktailSecretReadAt = DateTime.MinValue;
            _mocktailSecretCookie = null;
            return string.Equals(RobloxCookie.ExtractCookieFromDat(path), cookie, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            App.Logger?.WriteLine(LOG_IDENT, "The Mocktail login could not be saved: " + ex.Message);
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
        }
    }

    private static string? ReadLegacyRosemaryCookie()
    {
        if (!UsesRosemaryAccountStore || LinuxRosemary.UsesHostHome || File.Exists(LiveCookiePath) || LinuxRosemary.IsPlayerRunning)
            return null;
        string? cookie = LinuxRosemary.ReadHostCookie(RosemaryCookieName, RosemaryCookieDomain);
        return !string.IsNullOrEmpty(cookie) && ReadStoredAccountsOrEmpty().Any(account => !account.Expired && ReadCookie(account) == cookie)
            ? cookie
            : null;
    }

    private static string? FindLoginTemplate(IEnumerable<SavedAccount> accounts)
    {
        if (!UsesRosemaryAccountStore && File.Exists(LiveCookiePath))
            return LiveCookiePath;
        if (Platform.UsesLinuxHost && File.Exists(RobloxCookie.SoberCookiePath))
            return RobloxCookie.SoberCookiePath;
        return accounts.Select(DatPath).FirstOrDefault(File.Exists);
    }

    public static bool IsSignedIn(SavedAccount account)
    {
        string? live = ReadLiveCookie();
        return account.UserId > 0
            && !string.IsNullOrEmpty(live)
            && (FindLaunchAccountPreview(live)?.Account.UserId == account.UserId || ReadCookie(account) == live);
    }

    public static async Task SwitchAsync(SavedAccount target)
    {
        const string LOG_IDENT = "SavedAccounts::SwitchAsync";
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            SavedAccount? saved = stored.Find(account => account.DatFile == target.DatFile && account.UserId == target.UserId);
            if (saved == null || ReadCookie(saved) is not { Length: > 0 } targetCookie)
            {
                target.Expired = true;
                throw new AccountException(Strings.Accounts_MissingLogin);
            }
            await ConfirmLoginWorksAsync(saved, target, targetCookie, stored).ConfigureAwait(false);

            string? liveCookie = ReadLiveCookie();
            if (string.IsNullOrEmpty(liveCookie) && UsesLoginFile)
            {
                Filesystem.RemoveDenyRules(LiveCookiePath);
                liveCookie = ReadLiveCookie();
            }
            bool alreadyActive = targetCookie == liveCookie;
            if (!alreadyActive)
            {
                if (!UsesLoginFile && IsRobloxRunning())
                    throw new AccountException(Strings.Accounts_CloseRobloxFailed);
                await SaveLiveLoginAsync(liveCookie, PreviousSessionPath, stored).ConfigureAwait(false);
                alreadyActive = await KeepOutgoingLoginAsync(liveCookie, stored, saved.UserId).ConfigureAwait(false) == saved.UserId;
            }
            if (!string.Equals(ReadLiveCookie(), liveCookie, StringComparison.Ordinal))
                throw new IOException("The signed in account changed during the switch");
            if (!alreadyActive)
            {
                RoReviewService.InvalidateSession();
                await WriteLiveLoginAsync(targetCookie, DatPath(saved)).ConfigureAwait(false);
                RobloxCookie.InvalidateCache();
                RoReviewService.InvalidateSession();
            }

            saved.LastUsedUtc = target.LastUsedUtc = DateTime.UtcNow;
            string? avatar;
            lock (AvatarCache)
                AvatarCache.TryGetValue(saved.UserId, out avatar);
            _current = new CurrentAccountInfo(saved.UserId, saved.Username, saved.DisplayName, avatar);
            SaveLaunchAccountPreview(_current, alreadyActive ? liveCookie : targetCookie);
            TryWrite(stored);
            App.Logger?.WriteLine(LOG_IDENT, "Switched the Roblox login to a saved account");
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
    }

    public static async Task SignOutAsync()
    {
        const string LOG_IDENT = "SavedAccounts::SignOutAsync";
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string live = LiveCookiePath;
            string? cookie = ReadLiveCookie();
            List<SavedAccount> stored = ReadStoredAccountsOrEmpty();
            await SaveLiveLoginAsync(cookie, PreviousSessionPath, stored).ConfigureAwait(false);
            try
            {
                await KeepOutgoingLoginAsync(cookie, stored, 0).ConfigureAwait(false);
            }
            catch (AccountException)
            {
                App.Logger?.WriteLine(LOG_IDENT, "Roblox did not answer, so the saved login of this account was not refreshed");
            }

            RoReviewService.InvalidateSession();
            if (UsesRosemaryAccountStore)
            {
                if (!WriteRosemaryCookie(null))
                    throw new IOException("The Rosemary login could not be cleared");
            }
            else
            {
                Filesystem.DeleteWritableFile(live);
            }
            if (UsesMocktailAccountStore)
                await ForgetMocktailSecretAsync(live).ConfigureAwait(false);
            RobloxCookie.InvalidateCache();
            RoReviewService.InvalidateSession();
            _current = null;
            ClearLaunchAccountPreview();
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
    }

    private static async Task ForgetMocktailSecretAsync(string live)
    {
        const string LOG_IDENT = "SavedAccounts::ForgetMocktailSecretAsync";
        if (Platform.RuntimeHost is LinuxPlatformHost host)
        {
            var result = await host.SecureStore.DeleteAsync(MocktailSecretName, live).ConfigureAwait(false);
            if (!result.Succeeded)
                App.Logger?.WriteLine(LOG_IDENT, "The old Mocktail secure login could not be removed: " + result.Failure?.Code);
        }
        _mocktailSecretReadAt = DateTime.MinValue;
        _mocktailSecretCookie = null;
    }

    private static async Task ConfirmLoginWorksAsync(SavedAccount saved, SavedAccount target, string cookie, List<SavedAccount> stored)
    {
        const string LOG_IDENT = "SavedAccounts::ConfirmLoginWorksAsync";
        RobloxAccount? verified;
        try
        {
            using CancellationTokenSource timeout = new(LoginCheckTimeout);
            verified = await RobloxCookie.VerifyAccountAsync(cookie, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            App.Logger?.WriteLine(LOG_IDENT, "Roblox did not confirm the saved login, switching to it anyway: " + ex.Message);
            return;
        }
        if (verified != null && !Matches(saved, verified))
            verified = null;
        ApplyCheck(saved, verified);
        ApplyCheck(target, verified);
        if (verified != null)
            return;
        TryWrite(stored);
        throw new AccountException(Strings.Accounts_ExpiredDetail);
    }

    private static async Task<long> KeepOutgoingLoginAsync(string? liveCookie, List<SavedAccount> stored, long targetUserId)
    {
        const string LOG_IDENT = "SavedAccounts::KeepOutgoingLoginAsync";
        if (string.IsNullOrEmpty(liveCookie))
            return 0;
        if (stored.Find(account => ReadCookie(account) == liveCookie) is { } unchanged)
            return unchanged.UserId;
        long userId;
        try
        {
            using CancellationTokenSource timeout = new(LoginCheckTimeout);
            userId = (await RobloxCookie.VerifyAccountAsync(liveCookie, timeout.Token).ConfigureAwait(false))?.UserId ?? 0;
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            App.Logger?.WriteLine(LOG_IDENT, "Roblox did not confirm the signed in account: " + ex.Message);
            userId = FindLaunchAccountPreview(liveCookie)?.Account.UserId ?? 0;
            if (userId == 0 || userId == targetUserId)
                throw new AccountException(Strings.Ui_Friends_Failed, ex);
        }
        if (userId > 0 && stored.Find(account => account.UserId == userId) is { } outgoing)
            await SaveLiveLoginAsync(liveCookie, DatPath(outgoing), stored).ConfigureAwait(false);
        return userId;
    }

    private static async Task SaveLiveLoginAsync(string? liveCookie, string destination, List<SavedAccount> stored)
    {
        const string LOG_IDENT = "SavedAccounts::SaveLiveLoginAsync";
        if (UsesLoginFile && File.Exists(LiveCookiePath))
        {
            try
            {
                await CopyLoginFileAsync(LiveCookiePath, destination).ConfigureAwait(false);
                return;
            }
            catch (InvalidDataException)
            {
                App.Logger?.WriteLine(LOG_IDENT, "The Roblox login file is damaged, so only its session is kept");
            }
        }
        if (!string.IsNullOrEmpty(liveCookie))
            await WriteSavedLoginAsync(liveCookie, FindLoginTemplate(stored), destination).ConfigureAwait(false);
    }

    private static async Task WriteLiveLoginAsync(string cookie, string? template = null)
    {
        if (UsesRosemaryAccountStore || UsesMocktailAccountStore)
        {
            if (!(UsesRosemaryAccountStore ? WriteRosemaryCookie(cookie) : WriteMocktailCookie(cookie)))
                throw new IOException("The Roblox login could not be written");
            return;
        }
        string live = LiveCookiePath;
        await WriteSavedLoginAsync(cookie, File.Exists(live) ? live : template, live).ConfigureAwait(false);
        if (!string.Equals(RobloxCookie.ExtractCookieFromDat(live), cookie, StringComparison.Ordinal))
            throw new IOException("The Roblox login file did not keep the new login");
    }

    private static async Task WriteSavedLoginAsync(string cookie, string? template, string destination)
    {
        EnsureFolder();
        string staged = Path.Combine(Paths.AccountBackups, "login-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!RobloxCookie.WriteLoginFile(cookie, template, staged))
                throw new IOException("The login file could not be prepared");
            await CopyLoginFileAsync(staged, destination).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(staged);
        }
    }

    internal static async Task CopyLoginFileAsync(string source, string destination)
    {
        byte[] data = Filesystem.ReadSharedBytes(source);
        if (data.Length is 0 or > MaxLoginFileBytes || (!Platform.IsMacOS && Array.IndexOf(data, (byte)0) >= 0))
            throw new InvalidDataException("The Roblox login file is damaged, so it was not copied");
        await Filesystem.ReplacePrivateFileAsync(destination, data).ConfigureAwait(false);
    }

    public static async Task RecordRotatedCookieAsync(string previous, string rotated)
    {
        const string LOG_IDENT = "SavedAccounts::RecordRotatedCookieAsync";
        if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(rotated))
            return;
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            int updated = 0;
            foreach (SavedAccount account in ReadStoredAccounts().Where(account => ReadCookie(account) == previous))
            {
                await WriteSavedLoginAsync(rotated, DatPath(account), DatPath(account)).ConfigureAwait(false);
                updated++;
            }
            if (string.Equals(ReadLiveCookie(), previous, StringComparison.Ordinal))
            {
                await WriteLiveLoginAsync(rotated).ConfigureAwait(false);
                UpdateLaunchPreviewLogin(previous, rotated);
                updated++;
            }
            RobloxCookie.InvalidateCache();
            App.Logger?.WriteLine(LOG_IDENT, "Saved a rotated Roblox session in " + updated + " login file(s)");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LOG_IDENT, "A rotated Roblox session could not be saved: " + ex.Message);
        }
        finally
        {
            AccountStoreGate.Release();
        }
    }
}
