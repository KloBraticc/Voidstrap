using System.Net.Http.Headers;

namespace Voidstrap.Integrations;

internal sealed class RobloxQuickSignIn
{
    public readonly record struct Progress(QuickSignInState State, string AccountName);

    private const string Service = "https://apis.roblox.com/auth-token-service";

    private const string LoginUrl = "https://auth.roblox.com/v2/login";

    private const string CookiePrefix = ".ROBLOSECURITY=";

    private const int MaxPictureBytes = 1024 * 1024;

    private const int MaxAnswerBytes = 256 * 1024;

    private static readonly HttpClient Client = VpnHttpClient.Create(
        TimeSpan.FromSeconds(15),
        static handler =>
        {
            handler.UseCookies = false;
            handler.AllowAutoRedirect = false;
        }
    );

    private readonly string _privateKey;

    private readonly string _picturePath;

    private string _csrf = "";

    private RobloxQuickSignIn(string code, string privateKey, string picturePath)
    {
        Code = code;
        _privateKey = privateKey;
        _picturePath = picturePath;
    }

    public string Code { get; }

    public static async Task<RobloxQuickSignIn> StartAsync(CancellationToken token)
    {
        using HttpResponseMessage response = await Client.PostAsync(Service + "/v1/login/create", JsonBody(new { }), token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using JsonDocument answer = JsonDocument.Parse(await Http.ReadStringBoundedAsync(response.Content, MaxAnswerBytes, token).ConfigureAwait(false));
        string code = RobloxChat.ReadString(answer.RootElement, "code");
        string privateKey = RobloxChat.ReadString(answer.RootElement, "privateKey");
        if (code.Length == 0 || privateKey.Length == 0)
            throw new InvalidDataException("Roblox sent no quick sign in code");
        return new RobloxQuickSignIn(code, privateKey, RobloxChat.ReadString(answer.RootElement, "imagePath"));
    }

    public async Task<byte[]?> ReadPictureAsync(CancellationToken token)
    {
        if (!_picturePath.StartsWith('/'))
            return null;
        using HttpResponseMessage response = await Client
            .GetAsync(Service + _picturePath, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await Http.ReadBytesBoundedAsync(response.Content, MaxPictureBytes, token).ConfigureAwait(false) : null;
    }

    public async Task<Progress> CheckAsync(CancellationToken token)
    {
        using HttpResponseMessage response = await PostAsync(Service + "/v1/login/status", new { code = Code, privateKey = _privateKey }, token)
            .ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            return new Progress(QuickSignInState.Expired, "");
        response.EnsureSuccessStatusCode();
        using JsonDocument answer = JsonDocument.Parse(await Http.ReadStringBoundedAsync(response.Content, MaxAnswerBytes, token).ConfigureAwait(false));
        return ReadProgress(answer.RootElement);
    }

    internal static Progress ReadProgress(JsonElement answer) =>
        new(
            RobloxChat.ReadString(answer, "status") switch
            {
                "UserLinked" => QuickSignInState.Found,
                "Validated" => QuickSignInState.Confirmed,
                "Cancelled" => QuickSignInState.Cancelled,
                "Expired" => QuickSignInState.Expired,
                _ => QuickSignInState.Waiting,
            },
            RobloxChat.ReadString(answer, "accountName")
        );

    public async Task<string?> FinishAsync(CancellationToken token)
    {
        const string LOG_IDENT = "RobloxQuickSignIn::FinishAsync";
        using HttpResponseMessage response = await PostAsync(LoginUrl, new { ctype = "AuthToken", cvalue = Code, password = _privateKey }, token)
            .ConfigureAwait(false);
        string? cookie = ReadCookie(response.Headers);
        App.Logger.WriteLine(LOG_IDENT, $"Roblox answered the sign in with {(int)response.StatusCode}, login received: {cookie != null}");
        return cookie;
    }

    internal static string? ReadCookie(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
            return null;
        string? login = cookies.FirstOrDefault(static cookie => cookie.StartsWith(CookiePrefix, StringComparison.OrdinalIgnoreCase));
        string? value = login?[CookiePrefix.Length..].Split(';')[0].Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public async Task CancelAsync()
    {
        try
        {
            using HttpResponseMessage response = await PostAsync(Service + "/v1/login/cancel", new { code = Code }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            App.Logger.WriteWarning("RobloxQuickSignIn::CancelAsync", "The unused code could not be cancelled: " + ex.Message);
        }
    }

    private async Task<HttpResponseMessage> PostAsync(string url, object body, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, url) { Content = JsonBody(body) };
            if (_csrf.Length > 0)
                request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", _csrf);
            HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (
                attempt > 1
                || response.StatusCode != HttpStatusCode.Forbidden
                || !response.Headers.TryGetValues("x-csrf-token", out IEnumerable<string>? values)
                || values.FirstOrDefault() is not { Length: > 0 } csrf
            )
                return response;
            _csrf = csrf;
            response.Dispose();
        }
    }

    private static StringContent JsonBody(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
}
