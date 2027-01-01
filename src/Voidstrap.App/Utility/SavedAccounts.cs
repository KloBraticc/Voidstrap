using Voidstrap.Integrations;

namespace Voidstrap.Utility;

public static partial class SavedAccounts
{
    private const string LoginFileExtension = ".dat";
    private const int CurrentAccountSaveAttempts = 2;
    private const int MaxLoginFileBytes = 1024 * 1024;
    private const int MaxAccountListBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan AccountCheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly SemaphoreSlim AccountStoreGate = new(1, 1);

    public static event Action? Changed;

    public static bool SwitchingSupported => true;

    private static string AccountMetaPath => Path.Combine(Paths.AccountBackups, "accounts.json");

    private static string RemovedAccountsPath => Path.Combine(Paths.AccountBackups, "removed.json");

    public static string DatPath(SavedAccount account) => Path.Combine(Paths.AccountBackups, account.DatFile);

    public static string? ReadCookie(SavedAccount account) => RobloxCookie.ExtractCookieFromDat(DatPath(account));

    public static string? ReadCurrentCookie(SavedAccount account)
    {
        if (_current?.UserId == account.UserId && ReadLiveCookie() is { Length: > 0 } live)
            return live;
        return ReadCookie(account);
    }

    public static async Task<List<SavedAccount>> LoadAsync(CancellationToken token = default)
    {
        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureFolder();
            List<SavedAccount> stored = WithLoginFile(ReadStoredAccounts());
            bool changed = await MigrateLooseBackupsAsync(stored, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            List<SavedAccount> deduped = DeduplicateAccounts(stored);
            if (changed || deduped.Count != stored.Count)
                Write(deduped);
            return deduped;
        }
        finally
        {
            AccountStoreGate.Release();
        }
    }

    internal static List<SavedAccount> ReadLaunchAccounts() => DeduplicateAccounts(WithLoginFile(ReadStoredAccountsOrEmpty()));

    private static List<SavedAccount> WithLoginFile(List<SavedAccount> accounts) =>
        accounts.Where(account => File.Exists(DatPath(account))).ToList();

    private static List<SavedAccount> DeduplicateAccounts(IEnumerable<SavedAccount> accounts) =>
        accounts
            .GroupBy(account => (account.UserId, account.UserId > 0 ? "" : account.DatFile))
            .Select(group => group.MaxBy(account => account.LastUsedUtc)!)
            .ToList();

    public static async Task SaveDetailsAsync(SavedAccount account)
    {
        await ChangeStoredAsync(stored =>
        {
            if (stored.Find(item => item.DatFile == account.DatFile) is not { } saved)
                return;
            saved.Note = account.Note;
            saved.Pinned = account.Pinned;
        }).ConfigureAwait(false);
        RaiseChanged();
    }

    public static async Task SaveOrderAsync(IReadOnlyList<SavedAccount> ordered)
    {
        const string LOG_IDENT = "SavedAccounts::SaveOrderAsync";
        await ChangeStoredAsync(stored =>
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (stored.Find(item => item.DatFile == ordered[i].DatFile) is { } saved)
                    saved.Order = i + 1;
            }
        }).ConfigureAwait(false);
        App.Logger?.WriteLine(LOG_IDENT, "Saved a custom order for " + ordered.Count + " account(s)");
    }

    private static async Task ChangeStoredAsync(Action<List<SavedAccount>> change)
    {
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            change(stored);
            Write(stored);
        }
        finally
        {
            AccountStoreGate.Release();
        }
    }

    public static async Task<AccountCheckResult> CheckAllAsync(IReadOnlyCollection<SavedAccount> accounts, CancellationToken token = default)
    {
        const string LOG_IDENT = "SavedAccounts::CheckAllAsync";
        List<(SavedAccount Saved, RobloxAccount? Verified)> results = new(accounts.Count);
        foreach (SavedAccount saved in accounts)
        {
            try
            {
                results.Add((saved, await VerifySavedAsync(saved, token).ConfigureAwait(false)));
            }
            catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionFailure(ex))
            {
                App.Logger?.WriteWarning(LOG_IDENT, "Roblox did not answer for one saved account, its state is unchanged: " + ex.Message);
            }
        }
        if (results.Count == 0 && accounts.Count > 0)
            throw new AccountException(Strings.Ui_Friends_Failed);

        await ChangeStoredAsync(stored =>
        {
            foreach (var (saved, verified) in results)
            {
                if (stored.Find(account => account.DatFile == saved.DatFile && account.UserId == saved.UserId) is { } match)
                    ApplyCheck(match, verified);
            }
        }).ConfigureAwait(false);
        foreach (var (saved, verified) in results)
            ApplyCheck(saved, verified);
        RaiseChanged();
        return new AccountCheckResult(results.Count(static result => result.Verified != null), results.Count, accounts.Count - results.Count);
    }

    private static async Task<RobloxAccount?> VerifySavedAsync(SavedAccount saved, CancellationToken token)
    {
        string?[] candidates = [ReadCurrentCookie(saved), ReadCookie(saved)];
        foreach (string? cookie in candidates.Distinct())
        {
            if (string.IsNullOrEmpty(cookie))
                continue;
            RobloxAccount? verified = await RobloxCookie.VerifyAccountAsync(cookie, token).ConfigureAwait(false);
            if (verified != null && Matches(saved, verified))
                return verified;
        }
        return null;
    }

    private static bool Matches(SavedAccount saved, RobloxAccount verified) => saved.UserId == 0 || saved.UserId == verified.UserId;

    private static void ApplyCheck(SavedAccount saved, RobloxAccount? verified)
    {
        saved.Expired = verified == null;
        if (verified == null)
            return;
        saved.UserId = verified.UserId;
        saved.Username = verified.Username;
        saved.DisplayName = verified.DisplayName;
    }

    internal static bool IsConnectionFailure(Exception exception) =>
        exception is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidDataException;

    public static async Task RemoveAsync(SavedAccount account)
    {
        await ChangeStoredAsync(stored =>
        {
            bool signedIn = IsSignedIn(account);
            List<SavedAccount> removed = stored
                .Where(item => item.DatFile == account.DatFile || (account.UserId > 0 && item.UserId == account.UserId))
                .ToList();
            foreach (string file in removed.Select(DatPath).Append(DatPath(account)).Concat(LoginFilesOf(account.UserId)).Distinct())
                Filesystem.DeleteWritableFile(file);
            stored.RemoveAll(removed.Contains);
            if (signedIn)
                SetRemoved(account.UserId, true);
        }).ConfigureAwait(false);
        RaiseChanged();
    }

    private static string[] LoginFilesOf(long userId) =>
        userId > 0 && Directory.Exists(Paths.AccountBackups)
            ? Directory.GetFiles(Paths.AccountBackups, LoginFilePrefix(userId) + "*" + LoginFileExtension)
            : [];

    public static async Task<SavedAccount> AddFromCookieAsync(string text, CancellationToken token = default)
    {
        const string LOG_IDENT = "SavedAccounts::AddFromCookieAsync";
        string cookie = RobloxCookie.ExtractCookieFromText(text) ?? text.Trim();
        RobloxAccount? account;
        try
        {
            account = await RobloxCookie.VerifyAccountAsync(cookie, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionFailure(ex))
        {
            throw new AccountException(Strings.Ui_Friends_Failed, ex);
        }
        if (account == null)
            throw new AccountException(Strings.Accounts_Status_Failed);

        SavedAccount saved;
        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            (saved, _) = await StoreLoginAsync(account, cookie).ConfigureAwait(false);
        }
        finally
        {
            AccountStoreGate.Release();
        }
        App.Logger?.WriteLine(LOG_IDENT, "Saved a Roblox account from a sign in cookie");
        RaiseChanged();
        return saved;
    }

    private static async Task<(SavedAccount Saved, bool Added)> StoreLoginAsync(RobloxAccount account, string cookie, bool signedIn = false)
    {
        EnsureFolder();
        List<SavedAccount> stored = ReadStoredAccounts();
        SavedAccount? saved = stored.Find(item => item.UserId == account.UserId);
        bool added = saved == null;
        saved ??= new SavedAccount
        {
            DatFile = LoginFilePrefix(account.UserId) + Guid.NewGuid().ToString("N")[..8] + LoginFileExtension,
            AddedUtc = DateTime.UtcNow,
        };
        if (ReadCookie(saved) != cookie)
            await WriteSavedLoginAsync(cookie, FindLoginTemplate(stored), DatPath(saved)).ConfigureAwait(false);
        ApplyCheck(saved, account);
        if (added)
        {
            if (signedIn)
                saved.LastUsedUtc = saved.AddedUtc;
            stored.Insert(0, saved);
        }
        Write(stored);
        SetRemoved(account.UserId, false);
        return (saved, added);
    }

    public static async Task<CurrentAccountSave> EnsureCurrentAccountSavedAsync(CancellationToken token = default, bool userRequested = false)
    {
        const string LOG_IDENT = "SavedAccounts::EnsureCurrentAccountSavedAsync";
        try
        {
            for (int attempt = 0; attempt < CurrentAccountSaveAttempts; attempt++)
            {
                if (await TrySaveCurrentAccountAsync(userRequested, token).ConfigureAwait(false) is { } result)
                    return result;
            }
            App.Logger?.WriteLine(LOG_IDENT, "The signed in account kept changing while it was being saved");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The signed in account could not be saved: " + ex.Message);
        }
        return CurrentAccountSave.Failed;
    }

    private static async Task<CurrentAccountSave?> TrySaveCurrentAccountAsync(bool userRequested, CancellationToken token)
    {
        string? live = ReadLiveCookie();
        string? cookie = live ?? ReadLegacyRosemaryCookie();
        if (string.IsNullOrEmpty(cookie))
            return CurrentAccountSave.NotSignedIn;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(AccountCheckTimeout);
        RobloxAccount? account = await RobloxCookie.VerifyAccountAsync(cookie, timeout.Token).ConfigureAwait(false);
        if (account == null)
            return CurrentAccountSave.SessionExpired;
        if (!userRequested && ReadRemoved().Contains(account.UserId))
            return CurrentAccountSave.SkippedRemoved;

        bool changed;
        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (ReadLiveCookie() != live || (live == null && !TryMigrateRosemaryLogin(cookie)))
                return null;
            (_, bool added) = await StoreLoginAsync(account, cookie, signedIn: true).ConfigureAwait(false);
            changed = added || live == null;
        }
        finally
        {
            AccountStoreGate.Release();
        }
        if (changed)
            RaiseChanged();
        return CurrentAccountSave.Saved;
    }

    private static bool TryMigrateRosemaryLogin(string cookie)
    {
        if (ReadLegacyRosemaryCookie() != cookie || !WriteRosemaryCookie(cookie))
            return false;
        RobloxCookie.InvalidateCache();
        RoReviewService.InvalidateSession();
        return true;
    }

    internal static (IReadOnlyList<string> Names, IReadOnlyList<long> UserIds) KnownIdentities()
    {
        List<SavedAccount> stored = ReadStoredAccountsOrEmpty();
        List<string> names = stored
            .SelectMany(static account => new[] { account.Username, account.DisplayName })
            .Where(static name => !string.IsNullOrWhiteSpace(name) && name.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        List<long> ids = stored.Select(static account => account.UserId).Where(static id => id > 0).Distinct().ToList();
        return (names, ids);
    }

    private static void RaiseChanged() => Changed?.Invoke();

    private static string LoginFilePrefix(long userId) => "acc_" + userId.ToString(CultureInfo.InvariantCulture) + "_";

    private static void EnsureFolder()
    {
        Directory.CreateDirectory(Paths.AccountBackups);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Paths.AccountBackups, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static async Task<bool> MigrateLooseBackupsAsync(List<SavedAccount> stored, CancellationToken token)
    {
        const string LOG_IDENT = "SavedAccounts::MigrateLooseBackupsAsync";
        HashSet<string> known = new HashSet<string>(stored.Select(a => a.DatFile), StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (string file in Directory.EnumerateFiles(Paths.AccountBackups, "*" + LoginFileExtension, SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (known.Contains(name) || name.StartsWith("_", StringComparison.Ordinal))
                continue;
            if (stored.Any(a => a.UserId > 0 && name.StartsWith(LoginFilePrefix(a.UserId), StringComparison.OrdinalIgnoreCase)))
                continue;
            string? cookie = RobloxCookie.ExtractCookieFromDat(file);
            RobloxAccount? account = null;
            if (!string.IsNullOrEmpty(cookie))
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(AccountCheckTimeout);
                try
                {
                    account = await RobloxCookie.VerifyAccountAsync(cookie, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested && IsConnectionFailure(ex))
                {
                    App.Logger?.WriteWarning(LOG_IDENT, "Roblox did not answer for a saved login, it is added on the next refresh: " + ex.Message);
                    continue;
                }
            }
            if (account != null && stored.Any(a => a.UserId == account.UserId))
                continue;
            stored.Add(
                new SavedAccount
                {
                    UserId = account?.UserId ?? 0,
                    Username = account?.Username ?? Path.GetFileNameWithoutExtension(name),
                    DisplayName = account?.DisplayName ?? "",
                    DatFile = name,
                    Expired = account == null,
                    AddedUtc = File.GetCreationTimeUtc(file),
                }
            );
            changed = true;
        }
        return changed;
    }

    private static List<long> ReadRemoved()
    {
        const string LOG_IDENT = "SavedAccounts::ReadRemoved";
        try
        {
            return File.Exists(RemovedAccountsPath) ? JsonFile.Deserialize<List<long>>(RemovedAccountsPath, maximumBytes: MaxAccountListBytes) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The removed account list could not be read: " + ex.Message);
            return [];
        }
    }

    private static void SetRemoved(long userId, bool removed)
    {
        const string LOG_IDENT = "SavedAccounts::SetRemoved";
        List<long> accounts = ReadRemoved();
        if (userId <= 0 || accounts.Contains(userId) == removed)
            return;
        if (removed)
            accounts.Add(userId);
        else
            accounts.Remove(userId);
        try
        {
            JsonFile.SerializeAtomic(RemovedAccountsPath, accounts, createBackup: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The removed account list could not be saved: " + ex.Message);
        }
    }

    private static void Write(List<SavedAccount> stored) => JsonFile.SerializeAtomic(AccountMetaPath, stored, JsonOptions.Indented);

    private static void TryWrite(List<SavedAccount> stored)
    {
        const string LOG_IDENT = "SavedAccounts::TryWrite";
        try
        {
            Write(stored);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The saved account list could not be updated: " + ex.Message);
        }
    }

    private static List<SavedAccount> ReadStoredAccounts()
    {
        const string LOG_IDENT = "SavedAccounts::ReadStoredAccounts";
        if (!File.Exists(AccountMetaPath))
            return [];
        if (!JsonFile.TryLoad(AccountMetaPath, JsonOptions.Tolerant, out List<SavedAccount>? accounts, out bool recovered, out Exception? failure, MaxAccountListBytes))
        {
            if (File.Exists(AccountMetaPath))
                throw new IOException("The saved account list could not be read", failure);
            App.Logger?.WriteWarning(LOG_IDENT, "The saved account list was damaged and is rebuilt from the saved logins: " + failure?.Message);
            return [];
        }
        if (recovered)
            App.Logger?.WriteWarning(LOG_IDENT, "The saved account list was damaged and is restored from its backup");
        return accounts!.Where(static account => account != null && IsLoginFileName(account.DatFile)).ToList();
    }

    private static List<SavedAccount> ReadStoredAccountsOrEmpty()
    {
        const string LOG_IDENT = "SavedAccounts::ReadStoredAccountsOrEmpty";
        try
        {
            return ReadStoredAccounts();
        }
        catch (Exception ex)
        {
            App.Logger?.WriteWarning(LOG_IDENT, "The saved accounts could not be read: " + ex.Message);
            return [];
        }
    }

    private static bool IsLoginFileName(string? name) =>
        !string.IsNullOrEmpty(name)
        && !name.Contains('/')
        && !name.Contains('\\')
        && !Path.IsPathRooted(name)
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && string.Equals(Path.GetExtension(name), LoginFileExtension, StringComparison.OrdinalIgnoreCase);
}
