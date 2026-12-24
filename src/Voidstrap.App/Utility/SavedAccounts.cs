using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Integrations;
using Voidstrap.Platform.Linux;

namespace Voidstrap.Utility;

public sealed class SavedAccount
{
    public long UserId { get; set; }

    public string Username { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string Note { get; set; } = "";

    public string DatFile { get; set; } = "";

    public bool Pinned { get; set; }

    public bool Expired { get; set; }

    public int Order { get; set; }

    public DateTime AddedUtc { get; set; }

    public DateTime LastUsedUtc { get; set; }
}

public sealed record CurrentAccountInfo(long UserId, string Username, string DisplayName, string? AvatarUrl);

public static class SavedAccounts
{
    private const string LogIdent = "SavedAccounts";
    private const string RosemaryCookieName = ".ROBLOSECURITY";
    private const string RosemaryCookieDomain = "roblox.com";

    private static readonly SemaphoreSlim AccountStoreGate = new SemaphoreSlim(1, 1);

    private static readonly string[] RobloxProcessNames =
    {
        "RobloxPlayerBeta",
        "RobloxStudioBeta",
        "RobloxPlayer",
        "RobloxStudio",
        "Roblox",
    };

	private static readonly string[] LinuxRobloxProcessNames = { "sober", "Sober", "org.vinegarhq.Sober", "mocktail", "space.bigrat.mocktail" };

    private const int LinuxProcessCommMaxLength = 15;

    private static readonly HashSet<string> LinuxRobloxCommNames = RobloxProcessNames.Concat(LinuxRobloxProcessNames)
        .Select(static name => name[..Math.Min(name.Length, LinuxProcessCommMaxLength)])
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<long, string> AvatarCache = new Dictionary<long, string>();
    private const int AvatarAttempts = 4;
    private const int MaxLaunchAvatarBytes = 256 * 1024;
    private static readonly TimeSpan AvatarRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly object LaunchPreviewGate = new();

    private sealed record LaunchAccountPreview(string LoginFingerprint, CurrentAccountInfo Account, byte[]? Avatar = null);

    private static CurrentAccountInfo? _current;
    private static (string Previous, string Current)? _liveLoginRotation;
    private static DateTime _mocktailSecretReadAt = DateTime.MinValue;
    private static string? _mocktailSecretCookie;

    private static string? LaunchAccountPreviewPath => string.IsNullOrEmpty(Paths.Cache) ? null : Path.Combine(Paths.Cache, "LaunchAccount.json");

    public static event Action? Changed;

    public static CurrentAccountInfo? Current => _current;

    internal static long KnownUserId => _current?.UserId ?? FindLaunchAccountPreview(ReadLiveCookie())?.Account.UserId ?? 0;

    public static bool SwitchingSupported => true;

    private static bool UsesRosemaryAccountStore => Platform.UsesLinuxHost && LinuxRuntimeChoice.PlayerUsesRosemary;

    private static bool UsesMocktailAccountStore => Platform.UsesLinuxHost && LinuxRuntimeChoice.PlayerUsesMocktail;

    private static string AccountMetaPath => Path.Combine(Paths.AccountBackups, "accounts.json");

    private static string PreviousSessionPath => Path.Combine(Paths.AccountBackups, "_previous_session.dat");

    internal static string LiveCookiePath =>
        UsesRosemaryAccountStore ? LinuxRosemary.GuestCookieStore
        : UsesMocktailAccountStore && Platform.RuntimeHost is LinuxPlatformHost host ? host.MocktailRuntime.CookieFilePath
        : Platform.UsesLinuxHost ? RobloxCookie.SoberCookiePath
        : Platform.IsMacOS ? Voidstrap.Platform.MacOS.MacOSBinaryCookies.RobloxPlayerStore
        : App.RobloxCookiesFilePath;

    internal static string? ReadLiveCookie()
    {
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
            var read = Task.Run(() => host.SecureStore.GetAsync("space.bigrat.mocktail.Cookie", path, timeout.Token));
            if (!read.Wait(TimeSpan.FromSeconds(3)))
            {
                App.Logger?.WriteLine(LogIdent, "The Mocktail secure login did not answer in time, continuing without it");
                return null;
            }
            var result = read.Result;
            if (result.Succeeded && result.Value != null && result.Value.Found && !string.IsNullOrEmpty(result.Value.Value))
                _mocktailSecretCookie = RobloxCookie.ExtractCookieFromText(result.Value.Value);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LogIdent, "The Mocktail secure login could not be read: " + ex.GetType().Name);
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
        if (string.IsNullOrWhiteSpace(cookie) || cookie.IndexOfAny(['\r', '\n', '\0']) >= 0)
            return false;
        string path = LiveCookiePath;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(RosemaryCookieName + "=" + cookie + "\n");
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
            App.Logger?.WriteLine(LogIdent, "The Mocktail login could not be saved: " + ex.Message);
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
        return !string.IsNullOrEmpty(cookie) && ReadStoredAccounts().Any(account => !account.Expired && ReadCookie(account) == cookie)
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

    internal static void CopyLoginFile(string source, string destination, bool overwrite = true)
    {
        byte[] data = File.ReadAllBytes(source);
        if (data.Length == 0 || data.Length > 1048576 || (!Platform.IsMacOS && Array.IndexOf(data, (byte)0) >= 0))
            throw new InvalidDataException("The Roblox login file is damaged, so it was not copied");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static string DatPath(SavedAccount account) => Path.Combine(Paths.AccountBackups, account.DatFile);

    public static string? ReadCookie(SavedAccount account) => RobloxCookie.ExtractCookieFromDat(DatPath(account));

    public static string? ReadCurrentCookie(SavedAccount account)
    {
        if (_current != null && _current.UserId == account.UserId && SwitchingSupported)
        {
            string? live = ReadLiveCookie();
            if (!string.IsNullOrEmpty(live))
                return live;
        }
        return ReadCookie(account);
    }

    public static async Task RecordRotatedCookieAsync(string previous, string rotated)
    {
        if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(rotated))
            return;
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            int updated = 0;
            foreach (SavedAccount account in ReadStoredAccounts())
            {
                string path = DatPath(account);
                if (
                    string.Equals(RobloxCookie.ExtractCookieFromDat(path), previous, StringComparison.Ordinal)
                    && WriteRotatedLogin(path, rotated)
                )
                    updated++;
            }
            string live = LiveCookiePath;
            bool updatedLive;
            if (UsesRosemaryAccountStore)
            {
                updatedLive = string.Equals(ReadLiveCookie(), previous, StringComparison.Ordinal) && WriteRosemaryCookie(rotated);
            }
            else if (UsesMocktailAccountStore)
            {
                updatedLive = string.Equals(ReadLiveCookie(), previous, StringComparison.Ordinal) && WriteMocktailCookie(rotated);
            }
            else
            {
                updatedLive = !string.IsNullOrEmpty(live)
                    && string.Equals(RobloxCookie.ExtractCookieFromDat(live), previous, StringComparison.Ordinal)
                    && WriteRotatedLogin(live, rotated);
            }
            if (updatedLive)
            {
                UpdateLaunchPreviewLogin(previous, rotated);
                updated++;
            }
            RobloxCookie.InvalidateCache();
            App.Logger?.WriteLine(LogIdent, "Saved a rotated Roblox session in " + updated + " login file(s)");
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LogIdent, "A rotated Roblox session could not be saved: " + ex.Message);
        }
        finally
        {
            AccountStoreGate.Release();
        }
    }

    private static bool WriteRotatedLogin(string path, string cookie)
    {
        string staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(staged, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            if (!RobloxCookie.WriteLoginFile(cookie, path, staged))
                return false;
            CopyLoginFile(staged, path);
            return true;
        }
        finally
        {
            File.Delete(staged);
        }
    }

    public static void RaiseChanged() => Changed?.Invoke();

    public static async Task<List<SavedAccount>> LoadAsync(CancellationToken token = default)
    {
        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureFolder();
            List<SavedAccount> stored = ReadAvailableAccounts();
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

    internal static List<SavedAccount> ReadLaunchAccounts() => DeduplicateAccounts(ReadAvailableAccounts());

    private static List<SavedAccount> ReadAvailableAccounts() =>
        ReadStoredAccounts().Where(a => File.Exists(DatPath(a))).ToList();

    private static List<SavedAccount> DeduplicateAccounts(IEnumerable<SavedAccount> accounts) =>
        accounts
            .GroupBy(account => (account.UserId, account.UserId > 0 ? "" : account.DatFile))
            .Select(group => group.MaxBy(account => account.LastUsedUtc)!)
            .ToList();

    public static async Task UpdateAsync(SavedAccount account)
    {
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            int index = stored.FindIndex(a => a.DatFile == account.DatFile);
            if (index >= 0)
                stored[index] = account;
            else
                stored.Insert(0, account);
            Write(stored);
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
    }

    public static async Task<(int Valid, int Total)> CheckAllAsync(
        IReadOnlyCollection<SavedAccount> accounts,
        CancellationToken token = default
    )
    {
        List<(SavedAccount Saved, RobloxAccount? Verified)> results = new(accounts.Count);
        foreach (SavedAccount saved in accounts)
        {
            token.ThrowIfCancellationRequested();
            string? cookie = ReadCurrentCookie(saved);
            RobloxAccount? verified = string.IsNullOrEmpty(cookie)
                ? null
                : await RobloxCookie.VerifyAccountAsync(cookie, token).ConfigureAwait(false);
            results.Add((saved, saved.UserId == 0 || verified?.UserId == saved.UserId ? verified : null));
        }

        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            if (stored.Count == 0 && results.Count > 0)
                throw new InvalidDataException("Saved account data could not be read");
            foreach (var (saved, verified) in results)
            {
                SavedAccount? updated = stored.Find(account => account.DatFile == saved.DatFile && account.UserId == saved.UserId);
                if (updated == null)
                    continue;
                updated.Expired = verified == null;
                if (verified != null)
                {
                    updated.UserId = verified.UserId;
                    updated.Username = verified.Username;
                    updated.DisplayName = verified.DisplayName;
                }
            }
            Write(stored);
            foreach (var (saved, verified) in results)
            {
                saved.Expired = verified == null;
                if (verified != null)
                {
                    saved.UserId = verified.UserId;
                    saved.Username = verified.Username;
                    saved.DisplayName = verified.DisplayName;
                }
            }
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
        return (results.Count(result => result.Verified != null), accounts.Count);
    }

    public static async Task SaveOrderAsync(IReadOnlyList<SavedAccount> ordered)
    {
        const string LOG_IDENT = "SavedAccounts::SaveOrderAsync";
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            for (int i = 0; i < ordered.Count; i++)
            {
                int index = stored.FindIndex(a => a.DatFile == ordered[i].DatFile);
                if (index >= 0)
                    stored[index].Order = i + 1;
            }
            Write(stored);
            App.Logger?.WriteLine(LOG_IDENT, "Saved a custom order for " + ordered.Count + " account(s)");
        }
        finally
        {
            AccountStoreGate.Release();
        }
    }

    public static async Task RemoveAsync(SavedAccount account)
    {
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            stored.RemoveAll(a => a.DatFile == account.DatFile);
            Write(stored);
            try
            {
                File.Delete(DatPath(account));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger?.WriteLine(LogIdent, "The saved login file could not be deleted: " + ex.Message);
            }
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
    }

    public static async Task<SavedAccount?> AddFromCookieAsync(string cookie, CancellationToken token = default)
    {
        cookie = cookie.Trim();
        if (cookie.StartsWith(".ROBLOSECURITY=", StringComparison.OrdinalIgnoreCase))
            cookie = cookie[".ROBLOSECURITY=".Length..].Trim();
        RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, token).ConfigureAwait(false);
        if (account == null)
            return null;
        await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureFolder();
            List<SavedAccount> stored = ReadStoredAccounts();
            SavedAccount? existing = stored.FirstOrDefault(a => a.UserId == account.UserId);
            string datName = existing?.DatFile is { Length: > 0 } name ? name : NewDatName(account.UserId);
            string template = FindLoginTemplate(stored) ?? "";
            if (!RobloxCookie.WriteLoginFile(cookie, template, Path.Combine(Paths.AccountBackups, datName)))
                return null;
            SavedAccount result =
                existing
                ?? new SavedAccount
                {
                    UserId = account.UserId,
                    AddedUtc = DateTime.UtcNow,
                    DatFile = datName,
                };
            result.Username = account.Username;
            result.DisplayName = account.DisplayName;
            result.Expired = false;
            if (existing == null)
                stored.Insert(0, result);
            Write(stored);
            App.Logger?.WriteLine(LogIdent, "Saved a Roblox account from a sign in cookie");
            return result;
        }
        finally
        {
            AccountStoreGate.Release();
            RaiseChanged();
        }
    }

    public static async Task<bool> EnsureCurrentAccountSavedAsync(CancellationToken token = default)
    {
        string live = LiveCookiePath;
        if (string.IsNullOrEmpty(live) || (!UsesRosemaryAccountStore && !UsesMocktailAccountStore && !File.Exists(live)))
            return false;
        try
        {
            await AccountStoreGate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        bool added = false;
        bool migrated = false;
        try
        {
            string? current = ReadLiveCookie();
            string? cookie = current ?? ReadLegacyRosemaryCookie();
            if (string.IsNullOrEmpty(cookie))
                return false;
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10.0));
            RobloxAccount? account = await RobloxCookie.GetAccountAsync(cookie, timeout.Token).ConfigureAwait(false);
            if (account == null || account.UserId == 0)
                return false;
            if (current is null)
            {
                if (!UsesRosemaryAccountStore || LinuxRosemary.UsesHostHome || File.Exists(live)
                    || LinuxRosemary.IsPlayerRunning || !WriteRosemaryCookie(cookie))
                    return false;
                migrated = true;
                RobloxCookie.InvalidateCache();
                RoReviewService.InvalidateSession();
            }
            EnsureFolder();
            List<SavedAccount> stored = ReadStoredAccounts();
            SavedAccount? existing = stored.FirstOrDefault(item => item.UserId == account.UserId);
            string datName =
                existing != null && !string.IsNullOrWhiteSpace(existing.DatFile) ? existing.DatFile : NewDatName(account.UserId);
            string accountLoginPath = Path.Combine(Paths.AccountBackups, datName);
            string? template = FindLoginTemplate(stored);
            if (!RobloxCookie.WriteLoginFile(cookie, template, accountLoginPath))
                return false;
            if (existing != null)
            {
                existing.Username = account.Username;
                existing.DisplayName = account.DisplayName;
                existing.DatFile = datName;
                existing.Expired = false;
                App.Logger?.WriteLine(LogIdent, "Refreshed the saved login for the signed in account");
            }
            else
            {
                DateTime now = DateTime.UtcNow;
                stored.Insert(
                    0,
                    new SavedAccount
                    {
                        UserId = account.UserId,
                        Username = account.Username,
                        DisplayName = account.DisplayName,
                        DatFile = datName,
                        AddedUtc = now,
                        LastUsedUtc = now,
                    }
                );
                added = true;
                App.Logger?.WriteLine(LogIdent, "Added the signed in account to the saved accounts");
            }
            Write(stored);
            return added;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LogIdent, "The signed in account could not be saved: " + ex.Message);
            return false;
        }
        finally
        {
            AccountStoreGate.Release();
            if (added || migrated)
                RaiseChanged();
        }
    }

    public static async Task SwitchAsync(SavedAccount target)
    {
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<SavedAccount> stored = ReadStoredAccounts();
            SavedAccount? saved = stored.Find(account => account.DatFile == target.DatFile && account.UserId == target.UserId);
            if (saved == null || saved.Expired || ReadCookie(saved) is not { Length: > 0 } targetCookie)
                throw new FileNotFoundException(Strings.Accounts_MissingLogin);
            string live = LiveCookiePath;
            string? liveCookie = ReadLiveCookie();
            bool alreadyActive = targetCookie == liveCookie;
            bool backedUp = false;
            if (UsesRosemaryAccountStore)
            {
                if (Voidstrap.Platform.Linux.LinuxRosemary.IsPlayerRunning)
                    throw new InvalidOperationException(Strings.Accounts_CloseRobloxPrompt);
                if (!alreadyActive && !string.IsNullOrEmpty(liveCookie))
                {
                    long outgoingId = FindLaunchAccountPreview(liveCookie)?.Account.UserId ?? 0;
                    if (outgoingId == 0)
                    {
                        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(6));
                        try
                        {
                            outgoingId = (await RobloxCookie.VerifyAccountAsync(liveCookie, timeout.Token).ConfigureAwait(false))?.UserId ?? 0;
                        }
                        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
                        {
                            throw new InvalidOperationException(Strings.Accounts_Status_Failed, ex);
                        }
                    }
                    SavedAccount? outgoing = stored.Find(account => account.UserId == outgoingId);
                    if (outgoing != null && !RobloxCookie.WriteLoginFile(liveCookie, FindLoginTemplate(stored), DatPath(outgoing)))
                        throw new IOException(Strings.Accounts_Status_Failed);
                }

                if (!UsesRosemaryAccountStore || !string.Equals(ReadLiveCookie(), liveCookie, StringComparison.Ordinal)
                    || (!alreadyActive && ReadCookie(saved) != targetCookie))
                    throw new InvalidOperationException(Strings.Accounts_Status_Failed);
                if (!alreadyActive)
                {
                    RoReviewService.InvalidateSession();
                    if (!WriteRosemaryCookie(targetCookie))
                        throw new IOException(Strings.Accounts_Status_Failed);
                    RobloxCookie.InvalidateCache();
                    RoReviewService.InvalidateSession();
                }
            }
            else if (UsesMocktailAccountStore && !alreadyActive && IsRobloxRunning())
            {
                throw new InvalidOperationException(Strings.Accounts_CloseRobloxPrompt);
            }
            else if (UsesMocktailAccountStore && !alreadyActive && !string.IsNullOrEmpty(liveCookie))
            {
                long outgoingId = FindLaunchAccountPreview(liveCookie)?.Account.UserId ?? 0;
                if (outgoingId == 0)
                {
                    using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(6));
                    try
                    {
                        outgoingId = (await RobloxCookie.VerifyAccountAsync(liveCookie, timeout.Token).ConfigureAwait(false))?.UserId ?? 0;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
                    {
                        throw new InvalidOperationException(Strings.Accounts_Status_Failed, ex);
                    }
                }
                SavedAccount? outgoing = stored.Find(account => account.UserId == outgoingId);
                if (outgoing != null && !RobloxCookie.WriteLoginFile(liveCookie, FindLoginTemplate(stored), DatPath(outgoing)))
                    throw new IOException(Strings.Accounts_Status_Failed);
            }
            else if (File.Exists(live) && !alreadyActive)
            {
                try
                {
                    await CopyWithRetryAsync(live, PreviousSessionPath).ConfigureAwait(false);
                    backedUp = true;
                    if (!string.IsNullOrEmpty(liveCookie))
                    {
                        long outgoingId = FindLaunchAccountPreview(liveCookie)?.Account.UserId ?? 0;
                        if (outgoingId == 0)
                        {
                            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(6));
                            try
                            {
                                outgoingId = (await RobloxCookie.VerifyAccountAsync(liveCookie, timeout.Token).ConfigureAwait(false))?.UserId ?? 0;
                            }
                            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
                            {
                                throw new InvalidOperationException(Strings.Accounts_Status_Failed, ex);
                            }
                        }
                        alreadyActive = outgoingId > 0 && outgoingId == saved.UserId;
                        SavedAccount? outgoing = outgoingId > 0
                            ? stored.Find(account => account.UserId == outgoingId)
                            : null;
                        if (outgoing != null)
                            await CopyWithRetryAsync(live, DatPath(outgoing)).ConfigureAwait(false);
                    }
                }
                catch (InvalidDataException)
                {
                    App.Logger?.WriteLine(LogIdent, "The current Roblox login file is damaged, switching without saving it");
                }
            }
            if (!UsesRosemaryAccountStore && (RobloxCookie.ExtractCookieFromDat(live) != liveCookie || (!alreadyActive && ReadCookie(saved) != targetCookie)))
                throw new InvalidOperationException(Strings.Accounts_Status_Failed);
            if (!UsesRosemaryAccountStore && !alreadyActive)
            {
                RoReviewService.InvalidateSession();
                try
                {
                    if (UsesMocktailAccountStore)
                    {
                        if (!WriteMocktailCookie(targetCookie))
                            throw new IOException(Strings.Accounts_Status_Failed);
                    }
                    else if (!await SwapLoginCookieAsync(targetCookie, live).ConfigureAwait(false))
                        await CopyWithRetryAsync(DatPath(saved), live).ConfigureAwait(false);
                }
                catch when (backedUp && !File.Exists(live))
                {
                    await CopyWithRetryAsync(PreviousSessionPath, live).ConfigureAwait(false);
                    throw;
                }
                RobloxCookie.InvalidateCache();
                RoReviewService.InvalidateSession();
            }
            saved.LastUsedUtc = target.LastUsedUtc = DateTime.UtcNow;
            string? avatar;
            lock (AvatarCache)
                AvatarCache.TryGetValue(saved.UserId, out avatar);
            CurrentAccountInfo current = new(saved.UserId, saved.Username, saved.DisplayName, avatar);
            _current = current;
            SaveLaunchAccountPreview(current, alreadyActive ? liveCookie : targetCookie);
            try
            {
                Write(stored);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.Logger?.WriteLine(LogIdent, "The last used account could not be saved: " + ex.Message);
            }
            App.Logger?.WriteLine(LogIdent, "Switched the Roblox login to a saved account");
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
    }

    private static async Task<bool> SwapLoginCookieAsync(string cookie, string live)
    {
        if (!File.Exists(live))
            return false;
        string staged = Path.Combine(Paths.AccountBackups, "switch-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!RobloxCookie.WriteLoginFile(cookie, live, staged))
                return false;
            await CopyWithRetryAsync(staged, live).ConfigureAwait(false);
            bool swapped = string.Equals(RobloxCookie.ExtractCookieFromDat(live), cookie, StringComparison.Ordinal);
            if (swapped)
                App.Logger?.WriteLine(LogIdent, "Swapped only the login cookie so Roblox keeps its other saved accounts");
            return swapped;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteLine(LogIdent, "The login cookie could not be swapped in place, using the saved login file: " + ex.Message);
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(staged))
                    File.Delete(staged);
            }
            catch (IOException) { }
        }
    }

    public static async Task SignOutAsync()
    {
        await AccountStoreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            string live = LiveCookiePath;
            if (UsesRosemaryAccountStore)
            {
                string? cookie = ReadLiveCookie();
                if (!string.IsNullOrEmpty(cookie)
                    && !RobloxCookie.WriteLoginFile(cookie, FindLoginTemplate(ReadStoredAccounts()), PreviousSessionPath))
                    throw new IOException(Strings.Accounts_Status_Failed);
                if (!WriteRosemaryCookie(null))
                    throw new IOException(Strings.Accounts_Status_Failed);
                RoReviewService.InvalidateSession();
                RobloxCookie.InvalidateCache();
            }
            else if (UsesMocktailAccountStore)
            {
                string? cookie = ReadLiveCookie();
                if (!string.IsNullOrEmpty(cookie)
                    && !RobloxCookie.WriteLoginFile(cookie, FindLoginTemplate(ReadStoredAccounts()), PreviousSessionPath))
                    throw new IOException(Strings.Accounts_Status_Failed);
                if (File.Exists(live))
                {
                    await CopyWithRetryAsync(live, PreviousSessionPath).ConfigureAwait(false);
                    File.Delete(live);
                }
                if (Platform.RuntimeHost is LinuxPlatformHost host)
                {
                    var result = await host.SecureStore.DeleteAsync("space.bigrat.mocktail.Cookie", live).ConfigureAwait(false);
                    if (!result.Succeeded)
                        App.Logger?.WriteLine(LogIdent, "The old Mocktail secure login could not be removed: " + result.Failure?.Code);
                }
                _mocktailSecretReadAt = DateTime.MinValue;
                _mocktailSecretCookie = null;
                RoReviewService.InvalidateSession();
                RobloxCookie.InvalidateCache();
            }
            else if (File.Exists(live))
            {
                await CopyWithRetryAsync(live, PreviousSessionPath).ConfigureAwait(false);
                RoReviewService.InvalidateSession();
                File.Delete(live);
                RobloxCookie.InvalidateCache();
                RoReviewService.InvalidateSession();
            }
            _current = null;
            ClearLaunchAccountPreview();
        }
        finally
        {
            AccountStoreGate.Release();
        }
        RaiseChanged();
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
            App.Logger?.WriteLine(LOG_IDENT, "The account preview could not be saved: " + ex.Message);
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
                App.Logger?.WriteLine(LOG_IDENT, "The account preview could not be cleared: " + ex.Message);
            }
        }
    }

    public static Task<CurrentAccountInfo?> RefreshCurrentAsync(CancellationToken token = default) =>
        RefreshCurrentAsync(false, token);

    internal static Task<CurrentAccountInfo?> RefreshLaunchAccountAsync(CancellationToken token) =>
        RefreshCurrentAsync(true, token);

    private static async Task<CurrentAccountInfo?> RefreshCurrentAsync(bool forLaunchMenu, CancellationToken token)
    {
        string? cookie = ReadLiveCookie();
        RobloxAccount? account = string.IsNullOrEmpty(cookie)
            ? null
            : forLaunchMenu
                ? await RobloxCookie.VerifyAccountAsync(cookie, token).ConfigureAwait(false)
                : await RobloxCookie.GetAccountAsync(cookie, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (account == null)
        {
            if (forLaunchMenu && !string.IsNullOrEmpty(cookie))
                ClearLaunchAccountPreview(cookie);
            bool hadOne = _current != null;
            _current = null;
            if (hadOne)
                RaiseChanged();
            return null;
        }
        Dictionary<long, string> avatars = await GetAvatarsAsync(new[] { account.UserId }, token).ConfigureAwait(false);
        avatars.TryGetValue(account.UserId, out string? avatar);
        if (avatar == null && FindLaunchAccountPreview(cookie) is { } preview && preview.Account.UserId == account.UserId)
            avatar = preview.Account.AvatarUrl;
        CurrentAccountInfo info = new CurrentAccountInfo(account.UserId, account.Username, account.DisplayName, avatar);
        if (SwitchingSupported)
            SaveLaunchAccountPreview(info, cookie);
        if (info != _current)
        {
            _current = info;
            RaiseChanged();
        }
        return info;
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
                App.Logger?.WriteLine(LogIdent, "Avatar fetch failed: " + ex.Message);
            }
        }
    }

    public static bool IsRobloxRunning()
    {
        if (Platform.IsMacOS)
        {
            MacRobloxProcesses.Snapshot snapshot = MacRobloxProcesses.Scan();
            if (!snapshot.GameRunning && snapshot.MenuBarHelpers.Count > 0)
                MacRobloxProcesses.CloseIdleMenuBarHelpers();
            return snapshot.GameRunning || ProcessesRunning("RobloxStudio");
        }
        if (UsesRosemaryAccountStore && Voidstrap.Platform.Linux.LinuxRosemary.IsPlayerRunning)
            return true;
        if (
            Platform.UsesLinuxHost
            && (
                Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow()
                || Voidstrap.Platform.Linux.LinuxSoberProcessProbe.IsRunningNow()
            )
        )
            return true;
        if (OperatingSystem.IsLinux())
        {
            return Voidstrap.Core.UnixSystem.ProcessIds().Any(static processId =>
                Voidstrap.Core.UnixSystem.ProcessName(processId) is { } name
                && LinuxRobloxCommNames.Contains(name)
                && Voidstrap.Core.UnixSystem.StartTag(processId) is not null);
        }
        IEnumerable<string> names = Platform.UsesLinuxHost ? RobloxProcessNames.Concat(LinuxRobloxProcessNames) : RobloxProcessNames;
        return names.Any(ProcessesRunning);
    }

    public static async Task<bool> CloseRobloxAsync()
    {
        if (UsesRosemaryAccountStore)
        {
            bool playerClosed = await Voidstrap.Platform.Linux.LinuxRosemary.CloseAsync(Voidstrap.Platform.Linux.RosemaryApplication.Player).ConfigureAwait(false);
            bool studioClosed = await Voidstrap.Platform.Linux.LinuxRosemary.CloseAsync(Voidstrap.Platform.Linux.RosemaryApplication.Studio).ConfigureAwait(false);
            if (!playerClosed || !studioClosed)
                return false;
        }
        if (Platform.UsesLinuxHost && Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.IsMocktailRunningNow())
        {
            if (!await Voidstrap.Platform.Linux.LinuxMocktailRuntimeProvider.TryCloseMocktailAsync().ConfigureAwait(false))
                return false;
        }
        IEnumerable<string> names = Platform.UsesLinuxHost ? RobloxProcessNames.Concat(LinuxRobloxProcessNames) : RobloxProcessNames;
        foreach (string name in names)
        {
            Process[] processes = Array.Empty<Process>();
            try
            {
                processes = Process.GetProcessesByName(name);
                foreach (Process process in processes.Where(IsAlive))
                {
                    try
                    {
                        process.Kill(true);
                    }
                    catch (Exception ex)
                        when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                    {
                        App.Logger?.WriteLine(LogIdent, "A Roblox process could not be closed: " + ex.Message);
                    }
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
        for (int i = 0; i < 20 && IsRobloxRunning(); i++)
            await Task.Delay(250).ConfigureAwait(false);
        return !IsRobloxRunning();
    }

    private static bool ProcessesRunning(string name)
    {
        Process[] processes = Array.Empty<Process>();
        try
        {
            processes = Process.GetProcessesByName(name);
            return processes.Any(IsAlive);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
    }

    internal static (IReadOnlyList<string> Names, IReadOnlyList<long> UserIds) KnownIdentities()
    {
        List<SavedAccount> stored = ReadStoredAccounts();
        List<string> names = stored
            .SelectMany(static account => new[] { account.Username, account.DisplayName })
            .Where(static name => !string.IsNullOrWhiteSpace(name) && name.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        List<long> ids = stored.Select(static account => account.UserId).Where(static id => id > 0).Distinct().ToList();
        return (names, ids);
    }

    private static bool IsAlive(Process process)
    {
        try
        {
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static string NewDatName(long userId) => "acc_" + userId + "_" + Guid.NewGuid().ToString("N")[..8] + ".dat";

    private static void EnsureFolder()
    {
        Directory.CreateDirectory(Paths.AccountBackups);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Paths.AccountBackups, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static async Task CopyWithRetryAsync(string source, string destination)
    {
        for (int i = 0; ; i++)
        {
            try
            {
                CopyLoginFile(source, destination);
                return;
            }
            catch (IOException) when (i < 5)
            {
                await Task.Delay(150).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> MigrateLooseBackupsAsync(List<SavedAccount> stored, CancellationToken token)
    {
        HashSet<string> known = new HashSet<string>(stored.Select(a => a.DatFile), StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        foreach (string file in Directory.EnumerateFiles(Paths.AccountBackups, "*.dat", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileName(file);
            if (known.Contains(name) || name.StartsWith("_", StringComparison.Ordinal))
                continue;
            string? cookie = RobloxCookie.ExtractCookieFromDat(file);
            RobloxAccount? account = null;
            if (!string.IsNullOrEmpty(cookie))
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10.0));
                account = await RobloxCookie.GetAccountAsync(cookie, timeout.Token).ConfigureAwait(false);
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

    private static void Write(List<SavedAccount> stored)
    {
        JsonFile.SerializeAtomic(AccountMetaPath, stored, JsonOptions.Indented);
    }

    private static List<SavedAccount> ReadStoredAccounts()
    {
        if (!File.Exists(AccountMetaPath))
            return [];
        try
        {
            return JsonFile.Deserialize<List<SavedAccount>>(AccountMetaPath, JsonOptions.Tolerant, 4194304)
                .Where(account => account != null && !string.IsNullOrEmpty(account.DatFile)
                    && !account.DatFile.Contains('/') && !account.DatFile.Contains('\\')
                    && !Path.IsPathRooted(account.DatFile)
                    && account.DatFile.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && string.Equals(Path.GetExtension(account.DatFile), ".dat", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine(LogIdent, "The saved accounts could not be read: " + ex.Message);
            return [];
        }
    }
}
