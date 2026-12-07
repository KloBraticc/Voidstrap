using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Voidstrap.Integrations;

public static partial class RobloxCookie
{
    public readonly record struct AssetMeta(string Name, string Type, string CreatorName);

    private const string LOG_IDENT = "RobloxCookie";
    private const int MaxApiResponseBytes = 4 * 1024 * 1024;

    private static string? _cached;

    private static string? _lastCsrfToken;

    private static DateTime _cachedAt = DateTime.MinValue;

    private static readonly HttpClient _authClient = Voidstrap.Utility.VpnHttpClient.Create(
        TimeSpan.FromSeconds(12L),
        handler =>
        {
            handler.UseCookies = false;
            handler.AllowAutoRedirect = false;
        }
    );

    private static DateTime _economyCooldownUntil = DateTime.MinValue;

    private static string CookiesDatPath => Path.Combine(Paths.LocalAppData, "Roblox", "LocalStorage", "RobloxCookies.dat");

    private const string SecurityCookieName = ".ROBLOSECURITY";

    internal static string SoberCookiePath
    {
        get
        {
            string home = Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            return Path.Combine(home, ".var", "app", "org.vinegarhq.Sober", "data", "sober", "cookies");
        }
    }

    private static string? ReadFromSober()
    {
        try
        {
            string path = SoberCookiePath;

            if (!File.Exists(path))
                return null;

            string contents = File.ReadAllText(path);

            foreach (string pair in contents.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = pair.Trim();
                int separator = trimmed.IndexOf('=');

                if (separator <= 0)
                    continue;

                if (!string.Equals(trimmed[..separator].Trim(), SecurityCookieName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string value = trimmed[(separator + 1)..].Trim();

                return string.IsNullOrEmpty(value) ? null : value;
            }

            return null;
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "The Sober cookie could not be read: " + ex.Message);
            return null;
        }
    }

    private static string? ReadFromMac()
    {
        if (!OperatingSystem.IsMacOS())
            return null;
        try
        {
            return Voidstrap.Platform.MacOS.MacOSBinaryCookies.Find(
                Voidstrap.Platform.MacOS.MacOSBinaryCookies.RobloxPlayerStore,
                SecurityCookieName,
                "roblox.com"
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.Logger?.WriteLine("RobloxCookie", "The Roblox cookie store could not be read: " + ex.Message);
            return null;
        }
    }

    public static bool Exists
    {
        get
        {
            if ((DateTime.UtcNow - _cachedAt).TotalSeconds < 5.0)
            {
                return !string.IsNullOrEmpty(_cached);
            }
            _cached = Get();
            _cachedAt = DateTime.UtcNow;
            return !string.IsNullOrEmpty(_cached);
        }
    }

    public static bool IsRobloxUrl(Uri? uri)
    {
        return uri is not null
            && uri.Scheme == Uri.UriSchemeHttps
            && (
                uri.Host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".roblox.com", StringComparison.OrdinalIgnoreCase)
            );
    }

    public static string? Get()
    {
        if (!Voidstrap.Utility.Platform.IsWindows)
        {
            if (Voidstrap.Utility.Platform.UsesLinuxHost
                && (Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesRosemary || Voidstrap.Utility.LinuxRuntimeChoice.PlayerUsesMocktail))
                return SavedAccounts.ReadLiveCookie();
            return Voidstrap.Utility.Platform.UsesLinuxHost ? ReadFromSober() : ReadFromMac();
        }
        string? text = ReadFromDat();
        if (!string.IsNullOrEmpty(text))
        {
            return text;
        }
        return ReadFromRegistry();
    }

    public static void InvalidateCache()
    {
        _cached = null;
        _cachedAt = DateTime.MinValue;
    }

    internal static void ObserveRotation(HttpResponseMessage response, string? sentCookie)
    {
        if (string.IsNullOrEmpty(sentCookie) || !response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
            return;
        foreach (string header in values)
        {
            if (!header.StartsWith(SecurityCookieName + "=", StringComparison.OrdinalIgnoreCase))
                continue;
            int end = header.IndexOf(';');
            string value = (end < 0 ? header[(SecurityCookieName.Length + 1)..] : header[(SecurityCookieName.Length + 1)..end]).Trim();
            if (
                value.Length < 100
                || string.Equals(value, sentCookie, StringComparison.Ordinal)
                || header.Contains("1970", StringComparison.Ordinal)
            )
                continue;
            App.Logger?.WriteLine("RobloxCookie", "Roblox rotated a session cookie, the saved logins are being updated");
            InvalidateCache();
            string previous = sentCookie;
            _ = Task.Run(() => Voidstrap.Utility.SavedAccounts.RecordRotatedCookieAsync(previous, value));
            return;
        }
    }

    public static Task<RobloxAccount?> GetAccountAsync(CancellationToken ct = default(CancellationToken))
    {
        return GetAccountAsync(Get() ?? "", ct);
    }

    public static Task<RobloxAccount?> GetAccountAsync(string cookie, CancellationToken ct = default(CancellationToken)) =>
        GetAccountAsync(cookie, ct, throwOnFailure: false);

    internal static Task<RobloxAccount?> VerifyAccountAsync(string cookie, CancellationToken ct) =>
        GetAccountAsync(cookie, ct, throwOnFailure: true);

    private static async Task<RobloxAccount?> GetAccountAsync(string cookie, CancellationToken ct, bool throwOnFailure)
    {
        if (string.IsNullOrEmpty(cookie))
        {
            return null;
        }
        try
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated");
            req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage res = await _authClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(continueOnCapturedContext: false);
            ObserveRotation(res, cookie);
            if (!res.IsSuccessStatusCode)
            {
                if (throwOnFailure && res.StatusCode != HttpStatusCode.Unauthorized)
                    res.EnsureSuccessStatusCode();
                return null;
            }
            using JsonDocument jsonDocument = JsonDocument.Parse(
                await Utility
                    .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                    .ConfigureAwait(continueOnCapturedContext: false)
            );
            JsonElement rootElement = jsonDocument.RootElement;
            JsonElement value;
            long value2;
            long num = ((rootElement.TryGetProperty("id", out value) && value.TryGetInt64(out value2)) ? value2 : 0);
            JsonElement value3;
            string text2 = (rootElement.TryGetProperty("name", out value3) ? (value3.GetString() ?? "") : "");
            JsonElement value4;
            string displayName = (rootElement.TryGetProperty("displayName", out value4) ? (value4.GetString() ?? "") : "");
            if (num == 0L || string.IsNullOrEmpty(text2))
            {
                if (throwOnFailure)
                    throw new InvalidDataException("Roblox returned incomplete account data");
                return null;
            }
            return new RobloxAccount
            {
                UserId = num,
                Username = text2,
                DisplayName = displayName,
            };
        }
        catch (OperationCanceledException) when (!throwOnFailure)
        {
            App.Logger?.WriteLine(
                "RobloxCookie",
                ct.IsCancellationRequested
                    ? "The Roblox account check was stopped before users.roblox.com answered"
                    : "users.roblox.com did not answer the account check in time"
            );
            return null;
        }
        catch (Exception ex) when (!throwOnFailure)
        {
            App.Logger?.WriteLine("RobloxCookie", "GetAccountAsync failed: " + ex.Message);
            return null;
        }
    }

    public static async Task<string?> GetAuthenticatedStringAsync(string url, CancellationToken ct = default(CancellationToken))
    {
        string? cookie = Get();
        if (string.IsNullOrEmpty(cookie) || !IsRobloxUrl(Uri.TryCreate(url, UriKind.Absolute, out Uri? target) ? target : null))
        {
            return null;
        }
        try
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            using HttpResponseMessage res = await _authClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(continueOnCapturedContext: false);
            if (!res.IsSuccessStatusCode)
            {
                App.Logger?.WriteLine("RobloxCookie", "Authenticated GET returned " + (int)res.StatusCode);
                return null;
            }
            return await Utility
                .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                .ConfigureAwait(continueOnCapturedContext: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            App.Logger?.WriteLine("RobloxCookie", "Authenticated GET failed: " + ex.Message);
            return null;
        }
    }

    public static Task<RobloxApiResponse> SendGetAsync(string url, CancellationToken ct = default(CancellationToken))
    {
        return SendGetWithCookieAsync(url, Get(), ct);
    }

    public static async Task<RobloxApiResponse> SendGetWithCookieAsync(
        string url,
        string? cookie,
        CancellationToken ct = default(CancellationToken)
    )
    {
        if (!IsRobloxUrl(Uri.TryCreate(url, UriKind.Absolute, out Uri? target) ? target : null))
        {
            return new RobloxApiResponse(0, null, null);
        }
        try
        {
            using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(cookie))
            {
                req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
            }
            req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using HttpResponseMessage res = await _authClient
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(continueOnCapturedContext: false);
            ObserveRotation(res, cookie);
            int status = (int)res.StatusCode;
            TimeSpan? retryAfter = res.Headers.RetryAfter?.Delta;
            if (!retryAfter.HasValue && res.Headers.RetryAfter?.Date is DateTimeOffset date)
            {
                retryAfter = date - DateTimeOffset.UtcNow;
            }
            if (
                !retryAfter.HasValue
                && res.Headers.TryGetValues("x-ratelimit-reset", out IEnumerable<string>? reset)
                && double.TryParse(
                    reset.FirstOrDefault(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out double seconds
                )
                && seconds > 0
            )
            {
                retryAfter = TimeSpan.FromSeconds(Math.Min(seconds, 600));
            }
            if (!res.IsSuccessStatusCode)
            {
                if (status != 429)
                {
                    App.Logger?.WriteLine("RobloxCookie", "GET " + target!.Host + target.AbsolutePath + " returned " + status);
                }
                return new RobloxApiResponse(status, null, retryAfter);
            }
            return new RobloxApiResponse(
                status,
                await Utility
                    .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                    .ConfigureAwait(continueOnCapturedContext: false),
                retryAfter
            );
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            App.Logger?.WriteLine("RobloxCookie", "GET " + target!.Host + target.AbsolutePath + " failed: " + ex.Message);
            return new RobloxApiResponse(0, null, null);
        }
    }

    public static Task<RobloxApiResponse> SendPostWithCookieAsync(
        string url,
        string? jsonBody,
        string? cookie,
        CancellationToken ct = default(CancellationToken)
    ) => SendWithCookieAsync(HttpMethod.Post, url, jsonBody, cookie, ct);

    public static Task<RobloxApiResponse> SendDeleteWithCookieAsync(string url, string? cookie, CancellationToken ct = default(CancellationToken)) =>
        SendWithCookieAsync(HttpMethod.Delete, url, null, cookie, ct);

    public static Task<RobloxApiResponse> SendPatchWithCookieAsync(
        string url,
        string? jsonBody,
        string? cookie,
        CancellationToken ct = default(CancellationToken)
    ) => SendWithCookieAsync(HttpMethod.Patch, url, jsonBody, cookie, ct);

    private static async Task<RobloxApiResponse> SendWithCookieAsync(
        HttpMethod method,
        string url,
        string? jsonBody,
        string? cookie,
        CancellationToken ct
    )
    {
        if (!IsRobloxUrl(Uri.TryCreate(url, UriKind.Absolute, out Uri? target) ? target : null))
        {
            return new RobloxApiResponse(0, null, null);
        }
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using HttpRequestMessage req = new HttpRequestMessage(method, url);
                if (!string.IsNullOrEmpty(cookie))
                {
                    req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + cookie);
                }
                req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (attempt > 0)
                {
                    req.Headers.TryAddWithoutValidation("x-csrf-token", _lastCsrfToken ?? "");
                }
                if (jsonBody != null)
                {
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                }
                using HttpResponseMessage res = await _authClient
                    .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(continueOnCapturedContext: false);
                ObserveRotation(res, cookie);
                if (res.StatusCode == HttpStatusCode.Forbidden && attempt == 0)
                {
                    if (
                        res.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? tokens)
                        && tokens.FirstOrDefault() is { Length: > 0 } token
                    )
                    {
                        _lastCsrfToken = token;
                        continue;
                    }
                }
                int status = (int)res.StatusCode;
                if (!res.IsSuccessStatusCode)
                {
                    App.Logger?.WriteLine("RobloxCookie", method.Method + " " + target!.Host + target.AbsolutePath + " returned " + status);
                    string? error = await Utility
                        .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                        .ConfigureAwait(continueOnCapturedContext: false);
                    return new RobloxApiResponse(status, error, null);
                }
                return new RobloxApiResponse(
                    status,
                    await Utility
                        .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                        .ConfigureAwait(continueOnCapturedContext: false),
                    null
                );
            }
            return new RobloxApiResponse(403, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            App.Logger?.WriteLine("RobloxCookie", method.Method + " " + target!.Host + target.AbsolutePath + " failed: " + ex.Message);
            return new RobloxApiResponse(0, null, null);
        }
    }

    public static string? ExtractCookieFromDat(string datPath)
    {
        try
        {
            if (string.IsNullOrEmpty(datPath) || !File.Exists(datPath))
            {
                return null;
            }
            if (OperatingSystem.IsMacOS())
            {
                return Voidstrap.Platform.MacOS.MacOSBinaryCookies.Find(datPath, SecurityCookieName, "roblox.com");
            }
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                return Extract(File.ReadAllText(datPath));
            }
            using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(datPath));
            if (!jsonDocument.RootElement.TryGetProperty("CookiesData", out var value))
            {
                return null;
            }
            string? text = value.GetString();
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser);
            return Extract(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "ExtractCookieFromDat failed: " + ex.Message);
            return null;
        }
    }

    internal static string? ExtractCookieFromText(string contents) => Extract(contents);

    public static bool WriteLoginFile(string cookie, string? templateDatPath, string outputDatPath)
    {
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                return Voidstrap.Platform.MacOS.MacOSBinaryCookies.WriteWithCookie(
                    templateDatPath,
                    outputDatPath,
                    SecurityCookieName,
                    "roblox.com",
                    cookie
                );
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                App.Logger?.WriteLine("RobloxCookie", "The login file could not be written: " + ex.Message);
                return false;
            }
        }
        if (
            !string.IsNullOrEmpty(templateDatPath)
            && File.Exists(templateDatPath)
            && SynthesizeDatWithCookie(templateDatPath, cookie, outputDatPath)
        )
        {
            return true;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputDatPath)!);
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                File.WriteAllText(outputDatPath, SecurityCookieName + "=" + cookie + ";");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(outputDatPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            else
            {
                byte[] protectedBlob = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(SecurityCookieName + "\t" + cookie + ";"),
                    null,
                    DataProtectionScope.CurrentUser
                );
                using MemoryStream memoryStream = new MemoryStream();
                using (Utf8JsonWriter writer = new Utf8JsonWriter(memoryStream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("CookiesVersion", "1");
                    writer.WriteString("CookiesData", Convert.ToBase64String(protectedBlob));
                    writer.WriteEndObject();
                }
                File.WriteAllBytes(outputDatPath, memoryStream.ToArray());
            }
            return string.Equals(ExtractCookieFromDat(outputDatPath), cookie, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "The login file could not be written: " + ex.Message);
            return false;
        }
    }

    public static bool SynthesizeDatWithCookie(string templateDatPath, string newCookie, string outputDatPath)
    {
        try
        {
            if (string.IsNullOrEmpty(newCookie) || string.IsNullOrEmpty(templateDatPath) || !File.Exists(templateDatPath))
            {
                return false;
            }
            if (Voidstrap.Utility.Platform.UsesLinuxHost)
            {
                string source = File.ReadAllText(templateDatPath);
                Match match = NamedRegex.Match(source);
                string updated = match.Success
                    ? source[..match.Groups[1].Index] + newCookie + source[(match.Groups[1].Index + match.Groups[1].Length)..]
                    : source.TrimEnd() + (source.Length == 0 || source.TrimEnd().EndsWith(';') ? "" : ";") + ".ROBLOSECURITY=" + newCookie;
                Directory.CreateDirectory(Path.GetDirectoryName(outputDatPath)!);
                File.WriteAllText(outputDatPath, updated);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(outputDatPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                return string.Equals(ExtractCookieFromDat(outputDatPath), newCookie, StringComparison.Ordinal);
            }
            using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(templateDatPath));
            if (!jsonDocument.RootElement.TryGetProperty("CookiesData", out var value))
            {
                return false;
            }
            string? text = value.GetString();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser);
            string blob = Encoding.UTF8.GetString(plain);
            string? oldCookie = Extract(blob);
            if (string.IsNullOrEmpty(oldCookie) || !blob.Contains(oldCookie))
            {
                return false;
            }
            string newBlob = blob.Replace(oldCookie, newCookie);
            byte[] reEncrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(newBlob), null, DataProtectionScope.CurrentUser);
            string newEncoded = Convert.ToBase64String(reEncrypted);
            using MemoryStream memoryStream = new MemoryStream();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(memoryStream))
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in jsonDocument.RootElement.EnumerateObject())
                {
                    if (property.NameEquals("CookiesData"))
                    {
                        writer.WriteString("CookiesData", newEncoded);
                    }
                    else
                    {
                        property.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            File.WriteAllBytes(outputDatPath, memoryStream.ToArray());
            return string.Equals(ExtractCookieFromDat(outputDatPath), newCookie, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "SynthesizeDatWithCookie failed: " + ex.Message);
            return false;
        }
    }

    public static async Task<Dictionary<string, AssetMeta>> ResolveAssetNamesAsync(
        IReadOnlyList<string> assetIds,
        CancellationToken ct = default(CancellationToken)
    )
    {
        Dictionary<string, AssetMeta> result = new Dictionary<string, AssetMeta>(StringComparer.Ordinal);
        if (assetIds == null || assetIds.Count == 0)
        {
            return result;
        }
        string? text = Get();
        if (!string.IsNullOrEmpty(text))
        {
            try
            {
                string text2 = string.Join(",", assetIds);
                using HttpRequestMessage req = new HttpRequestMessage(
                    HttpMethod.Get,
                    "https://develop.roblox.com/v1/assets?assetIds=" + text2
                );
                req.Headers.TryAddWithoutValidation("Cookie", ".ROBLOSECURITY=" + text);
                req.Headers.TryAddWithoutValidation("User-Agent", "Voidstrap/1.0");
                using HttpResponseMessage res = await _authClient
                    .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(continueOnCapturedContext: false);
                if (res.IsSuccessStatusCode)
                {
                    using JsonDocument doc = JsonDocument.Parse(
                        await Utility
                            .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                            .ConfigureAwait(continueOnCapturedContext: false)
                    );
                    HashSet<long> hashSet = new HashSet<long>();
                    HashSet<long> groupIds = new HashSet<long>();
                    Dictionary<string, (bool isGroup, long targetId)> creatorOf = new Dictionary<string, (bool, long)>(
                        StringComparer.Ordinal
                    );
                    if (doc.RootElement.TryGetProperty("data", out var value) && value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item3 in value.EnumerateArray())
                        {
                            if (item3.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }
                            JsonElement value2;
                            string text3 = (
                                (!item3.TryGetProperty("id", out value2))
                                    ? ""
                                    : ((value2.ValueKind == JsonValueKind.Number) ? value2.GetRawText() : (value2.GetString() ?? ""))
                            );
                            JsonElement value3;
                            string name = (item3.TryGetProperty("name", out value3) ? (value3.GetString() ?? "") : "");
                            JsonElement value4;
                            string type = (item3.TryGetProperty("type", out value4) ? (value4.GetString() ?? "") : "");
                            if (text3.Length == 0)
                            {
                                continue;
                            }
                            JsonElement value5;
                            string text4 = (item3.TryGetProperty("creatorName", out value5) ? (value5.GetString() ?? "") : "");
                            result[text3] = new AssetMeta(name, type, text4);
                            if (text4.Length > 0)
                            {
                                continue;
                            }
                            bool flag = false;
                            if (item3.TryGetProperty("creatorType", out var value6))
                            {
                                int value7;
                                if (value6.ValueKind == JsonValueKind.String)
                                {
                                    flag = (value6.GetString() ?? "").Equals("Group", StringComparison.OrdinalIgnoreCase);
                                }
                                else if (value6.ValueKind == JsonValueKind.Number && value6.TryGetInt32(out value7))
                                {
                                    flag = value7 == 2;
                                }
                            }
                            long value8 = 0L;
                            if (item3.TryGetProperty("creatorTargetId", out var value9))
                            {
                                long result2;
                                if (value9.ValueKind == JsonValueKind.Number)
                                {
                                    value9.TryGetInt64(out value8);
                                }
                                else if (value9.ValueKind == JsonValueKind.String && long.TryParse(value9.GetString(), out result2))
                                {
                                    value8 = result2;
                                }
                            }
                            if (value8 > 0)
                            {
                                creatorOf[text3] = (flag, value8);
                                if (flag)
                                {
                                    groupIds.Add(value8);
                                }
                                else
                                {
                                    hashSet.Add(value8);
                                }
                            }
                        }
                    }
                    if (result.Count > 0)
                    {
                        Dictionary<long, string> userNames = await ResolveUserNamesAsync(hashSet, ct)
                            .ConfigureAwait(continueOnCapturedContext: false);
                        Dictionary<long, string> dictionary = await ResolveGroupNamesAsync(groupIds, ct)
                            .ConfigureAwait(continueOnCapturedContext: false);
                        foreach (KeyValuePair<string, (bool, long)> item4 in creatorOf)
                        {
                            (bool, long) value10 = item4.Value;
                            bool item = value10.Item1;
                            long item2 = value10.Item2;
                            string? value11;
                            string? value12;
                            string text5 = (
                                (!item)
                                    ? (userNames.TryGetValue(item2, out value11) ? value11 : "")
                                    : (dictionary.TryGetValue(item2, out value12) ? value12 : "")
                            );
                            if (text5.Length > 0 && result.TryGetValue(item4.Key, out var value13))
                            {
                                result[item4.Key] = value13 with { CreatorName = text5 };
                            }
                        }
                        return result;
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine("RobloxCookie", "Authenticated name resolve failed: " + ex.Message);
            }
        }
        if (DateTime.UtcNow < _economyCooldownUntil)
        {
            return result;
        }
        List<string> list = new List<string>();
        foreach (string assetId in assetIds)
        {
            if (!result.ContainsKey(assetId))
            {
                list.Add(assetId);
            }
        }
        int fails = 0;
        int done = 0;
        using (List<string>.Enumerator enumerator3 = list.GetEnumerator())
        {
            for (; enumerator3.MoveNext(); done++)
            {
                string id = enumerator3.Current;
                if (ct.IsCancellationRequested || fails >= 2 || done >= 4)
                {
                    break;
                }
                try
                {
                    using (
                        HttpRequestMessage req = new HttpRequestMessage(
                            HttpMethod.Get,
                            "https://economy.roblox.com/v2/assets/" + id + "/details"
                        )
                    )
                    {
                        using HttpResponseMessage res = await _authClient
                            .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                            .ConfigureAwait(continueOnCapturedContext: false);
                        if (res.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            _economyCooldownUntil = DateTime.UtcNow.AddSeconds(120.0);
                            break;
                        }
                        if (res.IsSuccessStatusCode)
                        {
                            using JsonDocument jsonDocument = JsonDocument.Parse(
                                await Utility
                                    .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                                    .ConfigureAwait(continueOnCapturedContext: false)
                            );
                            JsonElement rootElement = jsonDocument.RootElement;
                            JsonElement value14;
                            string text6 = (rootElement.TryGetProperty("Name", out value14) ? (value14.GetString() ?? "") : "");
                            string creatorName = "";
                            if (
                                rootElement.TryGetProperty("Creator", out var value15)
                                && value15.ValueKind == JsonValueKind.Object
                                && value15.TryGetProperty("Name", out var value16)
                            )
                            {
                                creatorName = value16.GetString() ?? "";
                            }
                            if (text6.Length > 0)
                            {
                                result[id] = new AssetMeta(text6, "", creatorName);
                            }
                            fails = 0;
                        }
                        else
                        {
                            fails++;
                        }
                    }
                    continue;
                }
                catch
                {
                    fails++;
                    continue;
                }
            }
        }
        return result;
    }

    private static async Task<Dictionary<long, string>> ResolveUserNamesAsync(HashSet<long> ids, CancellationToken ct)
    {
        Dictionary<long, string> map = new Dictionary<long, string>();
        if (ids == null || ids.Count == 0)
        {
            return map;
        }
        try
        {
            List<long> list = new List<long>(ids);
            for (int i = 0; i < list.Count; i += 100)
            {
                List<long> range = list.GetRange(i, Math.Min(100, list.Count - i));
                string content = "{\"userIds\":[" + string.Join(",", range) + "],\"excludeBannedUsers\":false}";
                using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, "https://users.roblox.com/v1/users");
                req.Content = new StringContent(content, Encoding.UTF8, "application/json");
                using (
                    HttpResponseMessage res = await App
                        .HttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                        .ConfigureAwait(continueOnCapturedContext: false)
                )
                {
                    if (!res.IsSuccessStatusCode)
                    {
                        goto end_IL_0161;
                    }
                    using (
                        JsonDocument jsonDocument = JsonDocument.Parse(
                            await Utility
                                .Http.ReadStringBoundedAsync(res.Content, MaxApiResponseBytes, ct)
                                .ConfigureAwait(continueOnCapturedContext: false)
                        )
                    )
                    {
                        if (!jsonDocument.RootElement.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.Array)
                        {
                            continue;
                        }
                        foreach (JsonElement item in value.EnumerateArray())
                        {
                            if (
                                item.TryGetProperty("id", out var value2)
                                && value2.TryGetInt64(out var value3)
                                && item.TryGetProperty("name", out var value4)
                            )
                            {
                                string? text = value4.GetString();
                                if (text != null && text.Length > 0)
                                {
                                    map[value3] = text;
                                }
                            }
                        }
                    }
                    goto end_IL_00bf;
                end_IL_0161:
                    ;
                }
            end_IL_00bf:
                ;
            }
        }
        catch { }
        return map;
    }

    private static async Task<Dictionary<long, string>> ResolveGroupNamesAsync(HashSet<long> ids, CancellationToken ct)
    {
        Dictionary<long, string> map = new Dictionary<long, string>();
        if (ids == null || ids.Count == 0)
        {
            return map;
        }
        try
        {
            List<long> list = new List<long>(ids);
            for (int i = 0; i < list.Count; i += 50)
            {
                List<long> range = list.GetRange(i, Math.Min(50, list.Count - i));
                string requestUri = "https://groups.roblox.com/v2/groups?groupIds=" + string.Join(",", range);
                using JsonDocument jsonDocument = JsonDocument.Parse(
                    await Utility.Http.GetString(requestUri, ct).ConfigureAwait(continueOnCapturedContext: false)
                );
                if (!jsonDocument.RootElement.TryGetProperty("data", out var value) || value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (
                        item.TryGetProperty("id", out var value2)
                        && value2.TryGetInt64(out var value3)
                        && item.TryGetProperty("name", out var value4)
                    )
                    {
                        string? text = value4.GetString();
                        if (text != null && text.Length > 0)
                        {
                            map[value3] = text;
                        }
                    }
                }
            }
        }
        catch { }
        return map;
    }

    private static string? ReadFromDat()
    {
        try
        {
            string cookiesDatPath = CookiesDatPath;
            if (!File.Exists(cookiesDatPath))
            {
                return null;
            }
            using JsonDocument jsonDocument = JsonDocument.Parse(File.ReadAllText(cookiesDatPath));
            if (!jsonDocument.RootElement.TryGetProperty("CookiesData", out var value))
            {
                return null;
            }
            string? text = value.GetString();
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(text), null, DataProtectionScope.CurrentUser);
            return Extract(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "RobloxCookies.dat read failed: " + ex.Message);
            return null;
        }
    }

    private static string? ReadFromRegistry()
    {
        if (!Voidstrap.Utility.Platform.SupportsRegistry)
        {
            return null;
        }
        try
        {
            using RegistryKey? registryKey = Registry.CurrentUser.OpenSubKey("Software\\Roblox\\RobloxStudioBrowser\\roblox.com");
            if (registryKey == null)
            {
                return null;
            }
            string[] valueNames = registryKey.GetValueNames();
            foreach (string text in valueNames)
            {
                if (
                    text.Equals(".ROBLOSECURITY", StringComparison.OrdinalIgnoreCase)
                    && registryKey.GetValue(text) is string text2
                    && !string.IsNullOrEmpty(text2)
                )
                {
                    string? text3 = Extract(text2);
                    if (!string.IsNullOrEmpty(text3))
                    {
                        return text3;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            App.Logger?.WriteLine("RobloxCookie", "Registry read failed: " + ex.Message);
        }
        return null;
    }

    private static string? Extract(string blob)
    {
        if (string.IsNullOrEmpty(blob))
        {
            return null;
        }
        Match match = WarningRegex.Match(blob);
        if (match.Success)
        {
            return match.Groups[1].Value.Trim();
        }
        Match match2 = NamedRegex.Match(blob);
        if (match2.Success)
        {
            return match2.Groups[1].Value.Trim();
        }
        return null;
    }

    [GeneratedRegex("(_\\|WARNING:-DO-NOT-SHARE[^\\s;,\"']+)")]
    private static partial Regex WarningRegex { get; }

    [GeneratedRegex("\\.ROBLOSECURITY[\\s=]+([^\\s;,\"']+)", RegexOptions.IgnoreCase, "en-US")]
    private static partial Regex NamedRegex { get; }
}
