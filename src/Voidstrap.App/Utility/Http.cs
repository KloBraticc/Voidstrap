using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Voidstrap.Exceptions;

namespace Voidstrap.Utility;

internal static class Http
{
    private const int DefaultMaxResponseBytes = 8 * 1024 * 1024;

    private static readonly TimeSpan DefaultPerCallTimeout = TimeSpan.FromSeconds(20L);

    private static readonly JsonSerializerOptions DefaultJsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static Task<T> GetJson<T>(string url)
    {
        return GetJson<T>(url, CancellationToken.None);
    }

    public static async Task<T> GetJson<T>(string url, CancellationToken token)
    {
        T? val = JsonSerializer.Deserialize<T>(
            await GetString(url, token).ConfigureAwait(continueOnCapturedContext: false),
            DefaultJsonOptions
        );
        if (val != null)
        {
            return val;
        }
        throw new InvalidHTTPResponseException("GET " + url + " returned null after deserialization.");
    }

    public static async Task<string> GetString(string url, CancellationToken token = default(CancellationToken))
    {
        await WaitForRateLimitAsync(url, token).ConfigureAwait(false);
        return await WithRetryAsync(
                async delegate (CancellationToken ct)
                {
                    using CancellationTokenSource perCallCts = LinkedTimeout(ct);
                    using HttpResponseMessage response = await App
                        .HttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, perCallCts.Token)
                        .ConfigureAwait(continueOnCapturedContext: false);
                    ThrowIfShouldNotRetry(response);
                    response.EnsureSuccessStatusCode();
                    return await ReadStringBoundedAsync(response.Content, DefaultMaxResponseBytes, perCallCts.Token)
                        .ConfigureAwait(continueOnCapturedContext: false);
                },
                token
            )
            .ConfigureAwait(continueOnCapturedContext: false);
    }

    public static async Task<string> GetStringBoundedAsync(
        HttpClient client,
        string url,
        int maxBytes = DefaultMaxResponseBytes,
        CancellationToken token = default
    )
    {
        await WaitForRateLimitAsync(url, token).ConfigureAwait(false);
        using HttpResponseMessage response = await client
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        ThrowIfShouldNotRetry(response, url);
        response.EnsureSuccessStatusCode();
        return await ReadStringBoundedAsync(response.Content, maxBytes, token).ConfigureAwait(false);
    }

    public static async Task<byte[]> ReadBytesBoundedAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
        {
            throw new InvalidDataException("HTTP response is too large");
        }
        await using Stream input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        int capacity = content.Headers.ContentLength is long length && length > 0 ? checked((int)length) : Math.Min(81920, maxBytes);
        using MemoryStream output = new MemoryStream(capacity);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Min(81920, maxBytes));
        try
        {
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                if (read == 0)
                {
                    return output.ToArray();
                }
                if (output.Length + read > maxBytes)
                {
                    throw new InvalidDataException("HTTP response is too large");
                }
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static bool IsGitHubReleaseUrl(string? url, string repository) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith("/" + repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);

    public static async Task<string> ReadStringBoundedAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        byte[] bytes = await ReadBytesBoundedAsync(content, maxBytes, token).ConfigureAwait(false);
        return Encoding.UTF8.GetString(bytes);
    }

    public static async Task DownloadToFileBoundedAsync(HttpContent content, string path, long maxBytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
        {
            throw new InvalidDataException("HTTP response is too large");
        }
        try
        {
            await using Stream input = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using FileStream output = new FileStream(
                path,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );
            byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
            long total = 0;
            try
            {
                while (true)
                {
                    int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    total += read;
                    if (total > maxBytes)
                    {
                        throw new InvalidDataException("HTTP response is too large");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        catch
        {
            try
            {
                File.Delete(path);
            }
            catch { }
            throw;
        }
    }

    private static CancellationTokenSource LinkedTimeout(CancellationToken outer)
    {
        CancellationTokenSource cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(outer);
        cancellationTokenSource.CancelAfter(DefaultPerCallTimeout);
        return cancellationTokenSource;
    }

    private static readonly ConcurrentDictionary<string, long> RateLimitedUntil = new ConcurrentDictionary<string, long>(
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly TimeSpan MinRateLimitCooldown = TimeSpan.FromSeconds(15L);

    private static readonly TimeSpan MaxRateLimitCooldown = TimeSpan.FromSeconds(60L);

    private const long RateLimitReleaseSpacingMs = 250;

    private static readonly ConcurrentDictionary<string, long> NextRateLimitRelease = new ConcurrentDictionary<string, long>(
        StringComparer.OrdinalIgnoreCase
    );

    private static string RateLimitKey(Uri uri)
    {
        string[] segments = uri.AbsolutePath.Split('/');
        for (int index = 0; index < segments.Length; index++)
        {
            if (segments[index].Length > 0 && segments[index].All(char.IsAsciiDigit))
                segments[index] = "*";
        }
        return uri.Host + string.Join('/', segments).TrimEnd('/');
    }

    internal static bool IsRateLimited(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && RateLimitRemaining(RateLimitKey(uri)) > 0;

    private static long RateLimitRemaining(string key) =>
        RateLimitedUntil.TryGetValue(key, out long until) ? until - Environment.TickCount64 : 0;

    internal static async Task WaitForRateLimitAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return;
        string key = RateLimitKey(uri);
        long deadline = Environment.TickCount64 + (long)MaxRateLimitCooldown.TotalMilliseconds;
        for (long remaining = RateLimitRemaining(key); remaining > 0; remaining = RateLimitRemaining(key))
        {
            if (Environment.TickCount64 + remaining > deadline)
                throw new RateLimitedException();
            await Task.Delay(TimeSpan.FromMilliseconds(remaining), token).ConfigureAwait(false);
            long now = Environment.TickCount64;
            long release = NextRateLimitRelease.AddOrUpdate(key, now, (_, last) => Math.Max(last + RateLimitReleaseSpacingMs, now));
            if (release > now)
                await Task.Delay(TimeSpan.FromMilliseconds(release - now), token).ConfigureAwait(false);
        }
    }

    internal static void NoteRateLimit(string url, TimeSpan? retryAfter)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            NoteRateLimit(uri, retryAfter);
    }

    private static void NoteRateLimit(Uri uri, TimeSpan? retryAfter)
    {
        TimeSpan cooldown = retryAfter ?? MinRateLimitCooldown;
        cooldown = cooldown < MinRateLimitCooldown ? MinRateLimitCooldown
            : cooldown > MaxRateLimitCooldown ? MaxRateLimitCooldown
            : cooldown;
        RateLimitedUntil[RateLimitKey(uri)] = Environment.TickCount64 + (long)cooldown.TotalMilliseconds;
    }

    internal static bool IsJson(HttpContent content) =>
        content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) == true;

    private static void ThrowIfShouldNotRetry(HttpResponseMessage response, string? url = null)
    {
        int statusCode = (int)response.StatusCode;
        if (statusCode == 429)
        {
            Uri? uri = response.RequestMessage?.RequestUri;
            if (uri == null && url != null)
                Uri.TryCreate(url, UriKind.Absolute, out uri);
            if (uri != null)
            {
                NoteRateLimit(uri, ReadRetryAfter(response));
            }
            throw new RateLimitedException();
        }
        if (((uint)(statusCode - 400) <= 1u || (uint)(statusCode - 403) <= 1u || statusCode == 410) ? true : false)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        TimeSpan? delta = response.Headers.RetryAfter?.Delta;
        if (!delta.HasValue && response.Headers.RetryAfter?.Date is DateTimeOffset date)
        {
            delta = date - DateTimeOffset.UtcNow;
        }
        if (
            !delta.HasValue
            && response.Headers.TryGetValues("x-ratelimit-reset", out IEnumerable<string>? reset)
            && int.TryParse(reset.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
        )
        {
            delta = TimeSpan.FromSeconds(seconds);
        }
        return delta;
    }

    internal sealed class RateLimitedException : Exception
    {
        public RateLimitedException()
            : base("The server returned HTTP 429.") { }
    }

    private static async Task<T> WithRetryAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken outer, int maxAttempts = 3)
    {
        Exception? last = null;
        int baseDelayMs = 400;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            outer.ThrowIfCancellationRequested();
            try
            {
                return await action(outer).ConfigureAwait(continueOnCapturedContext: false);
            }
            catch (OperationCanceledException) when (outer.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException ex2) when (IsTransient(ex2) && attempt < maxAttempts)
            {
                last = ex2;
            }
            catch (TaskCanceledException ex3) when (!outer.IsCancellationRequested && attempt < maxAttempts)
            {
                last = ex3;
            }
            catch (IOException ex4) when (attempt < maxAttempts)
            {
                last = ex4;
            }
            catch (SocketException ex5) when (attempt < maxAttempts)
            {
                last = ex5;
            }
            int millisecondsDelay = baseDelayMs * (1 << attempt - 1);
            try
            {
                await Task.Delay(millisecondsDelay, outer).ConfigureAwait(continueOnCapturedContext: false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
        }
        throw last ?? new InvalidOperationException("HTTP retry exhausted with no exception captured.");
    }

    private static bool IsTransient(HttpRequestException ex)
    {
        if (!ex.StatusCode.HasValue)
        {
            return true;
        }
        switch ((int)ex.StatusCode.Value)
        {
            case 408:
            case 425:
            case 500:
            case 502:
            case 503:
            case 504:
                return true;
            default:
                return false;
        }
    }
}
