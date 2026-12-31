using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Limiar.Server.Purchases;

namespace Limiar.Server.Push;

internal sealed class PushTransport(PushSettings settings, TimeProvider time, HttpMessageHandler? handler = null, ILogger? log = null) : IDisposable
{
    internal PushFailures Failures { get; } = new(time, log);
    private const string OAuth = "https://oauth2.googleapis.com/token";
    private const string Scope = "https://www.googleapis.com/auth/firebase.messaging";
    // A URL da APNs contém o token. Sem log do HttpClientFactory, cookies ou redirecionamento.
    private readonly HttpClient _http = new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    }) { MaxResponseContentBufferSize = 16384, Timeout = Timeout.InfiniteTimeSpan };

    private readonly object _appleLock = new();
    private readonly SemaphoreSlim _login = new(1);
    private string? _jwt, _access;
    private DateTimeOffset _renewApple, _renewGoogle;
    internal bool AnyEnabled => settings.Enabled && (settings.Apple != null || settings.Google != null);
    internal bool Enabled(PushDevice device) => settings.Enabled && Enum.IsDefined(device.Environment) &&
        (device.Platform == PushPlatform.Ios && settings.Apple != null ||
         device.Platform == PushPlatform.Android && settings.Google != null);

    internal async Task<PushResult> SendAsync(Invite invite, CancellationToken ct)
    {
        var platform = invite.Device.Platform;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var left = invite.Expires - time.GetUtcNow();
            if (ct.IsCancellationRequested) break;
            if (left <= TimeSpan.Zero)
            {
                Failures.Add(platform, PushFailure.Expired);
                break;
            }
            // Fora do try: falha do banco não é falha do provedor. A fila a conta e nada sai.
            if (await invite.Text(ct) is not { } text) return PushResult.Canceled;
            left = invite.Expires - time.GetUtcNow();
            TimeSpan delay;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(left.TotalSeconds, 0, 5)));
                bool ios = platform == PushPlatform.Ios;
                using var response = ios ? await AppleAsync(invite, text, timeout.Token) : await GoogleAsync(invite, text, timeout.Token);
                if (response is null) break; // já contado
                if (response.StatusCode == HttpStatusCode.OK) return PushResult.Accepted;
                int status = (int)response.StatusCode;
                if (status != 429 && status < 500)
                {
                    bool invalid = status is 400 or 404 or 410 && await InvalidAsync(response, ios, invite.Device.UsedAt, timeout.Token);
                    Failures.Add(platform, invalid ? PushFailure.InvalidToken
                        : status is 401 or 403 ? PushFailure.Unauthorized : PushFailure.Rejected);
                    if (invalid) return PushResult.InvalidToken;
                    break;
                }
                Failures.Add(platform, status == 429 ? PushFailure.RateLimited : PushFailure.ProviderError);
                // APNs pede 15 min após 5xx. No FCM, cota esgotada pede pelo menos 1 min.
                delay = TimeSpan.FromSeconds(ios ? (status == 429 ? 10 : 900) : (status == 429 ? 60 : 10));
                var retry = response.Headers.RetryAfter;
                var wait = retry?.Delta ?? retry?.Date - time.GetUtcNow();
                if (wait > delay) delay = wait.Value;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested) break;
                Failures.Add(platform, ex is OperationCanceledException ? PushFailure.Timeout : PushFailure.Network);
                delay = TimeSpan.FromSeconds(10);
            }
            if (attempt != 0 || delay >= invite.Expires - time.GetUtcNow() || ct.IsCancellationRequested) break;
            await Task.Delay(delay, time, ct);
        }
        return PushResult.TemporaryFailure;
    }

    private async Task<HttpResponseMessage?> AppleAsync(Invite invite, string text, CancellationToken ct)
    {
        var apple = settings.Apple!;
        string jwt;
        lock (_appleLock)
        {
            var now = time.GetUtcNow();
            if (_jwt == null || now >= _renewApple)
            {
                using var key = apple.ReadKey();
                _jwt = StoreCalls.Jwt(new { alg = "ES256", kid = apple.KeyId },
                    new { iss = apple.IssuerId, iat = now.ToUnixTimeSeconds() },
                    bytes => key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
                _renewApple = now.AddMinutes(45);
            }
            jwt = _jwt;
        }
        var host = invite.Device.Environment == PushEnvironment.Sandbox ? "api.sandbox.push.apple.com" : "api.push.apple.com";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/3/device/{invite.Device.Token}")
        {
            Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = JsonContent.Create(new { aps = new { alert = text }, type = "invite", inviteId = invite.Id }),
        };
        request.Headers.Authorization = new("bearer", jwt);
        request.Headers.Add("apns-topic", apple.BundleId);
        request.Headers.Add("apns-push-type", "alert");
        request.Headers.Add("apns-expiration", invite.Expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("apns-collapse-id", invite.Group);
        return invite.Expires <= time.GetUtcNow() ? Give(invite, PushFailure.Expired) : await _http.SendAsync(request, ct);
    }

    private HttpResponseMessage? Give(Invite invite, PushFailure code)
    {
        Failures.Add(invite.Device.Platform, code);
        return null;
    }

    private async Task<HttpResponseMessage?> GoogleAsync(Invite invite, string text, CancellationToken ct)
    {
        string token;
        await _login.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (now >= invite.Expires) return Give(invite, PushFailure.Expired);
            var cached = Volatile.Read(ref _access);
            if (cached == null || now >= _renewGoogle)
            {
                using var login = Login(now);
                var response = await _http.SendAsync(login, ct);
                if ((int)response.StatusCode is 429 or >= 500) return response;
                using (response)
                {
                    if (response.StatusCode != HttpStatusCode.OK) return Give(invite, PushFailure.LoginRefused);
                    using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                    var access = json.RootElement.Text("access_token");
                    if (string.IsNullOrWhiteSpace(access)) return Give(invite, PushFailure.LoginRefused);
                    _renewGoogle = now.AddSeconds(Math.Clamp(json.RootElement.Number("expires_in") ?? 0, 60, 3600) - 60);
                    cached = access;
                    Volatile.Write(ref _access, access);
                }
            }
            token = cached;
        }
        finally { _login.Release(); }

        var remaining = invite.Expires - time.GetUtcNow();
        if (remaining <= TimeSpan.Zero) return Give(invite, PushFailure.Expired);
        var ttl = Math.Min((long)remaining.TotalSeconds, 2419200);
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://fcm.googleapis.com/v1/projects/{settings.ProjectId}/messages:send")
        {
            Content = JsonContent.Create(new
            {
                message = new
                {
                    token = invite.Device.Token,
                    notification = new { body = text },
                    data = new { type = "invite", inviteId = invite.Id.ToString() },
                    // O FCM ignora collapse_key para notification. A tag substitui o aviso visível da sala.
                    android = new { ttl = $"{ttl}s", collapse_key = invite.Group, notification = new { tag = invite.Group } },
                },
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var sent = await _http.SendAsync(request, ct);
        if (sent.StatusCode == HttpStatusCode.Unauthorized)
            Interlocked.CompareExchange(ref _access, null, token);
        return sent;
    }

    private HttpRequestMessage Login(DateTimeOffset now)
    {
        var (email, rsa) = settings.Google!.ReadServiceAccount();
        using var key = rsa;
        var iat = now.ToUnixTimeSeconds();
        var assertion = StoreCalls.Jwt(new { alg = "RS256", typ = "JWT" },
            new { iss = email, scope = Scope, aud = OAuth, iat, exp = iat + 3600 },
            data => key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return new(HttpMethod.Post, OAuth)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = assertion,
            }),
        };
    }

    private static async Task<bool> InvalidAsync(HttpResponseMessage response, bool ios, DateTimeOffset? usedAt, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if (ios) return ((int)response.StatusCode, json.RootElement.Text("reason")) switch
        {
            (400, "BadDeviceToken") => true,
            // O horário (ms) é de quando o token deixou de valer: registro mais novo é o app instalado de novo (SEC-S1-50).
            (410, "Unregistered" or "ExpiredToken") => usedAt is not { } used
                || json.RootElement.Number("timestamp") is { } gone && used.ToUnixTimeMilliseconds() < gone,
            _ => false,
        };

        // Um 404 de projeto ou INVALID_ARGUMENT genérico não autoriza apagar um vínculo.
        var error = json.RootElement.Object("error");
        if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("details", out var details) ||
            details.ValueKind != JsonValueKind.Array) return false;
        var code = details.EnumerateArray().Where(d => d.Text("@type") == "type.googleapis.com/google.firebase.fcm.v1.FcmError")
            .Select(d => d.Text("errorCode")).FirstOrDefault();
        if (response.StatusCode == HttpStatusCode.NotFound) return code == "UNREGISTERED";
        // Com BadRequest, o 400 diz o campo. Se não for só o token, o erro é da nossa mensagem.
        return response.StatusCode == HttpStatusCode.BadRequest && code == "INVALID_ARGUMENT" &&
            details.EnumerateArray().Where(d => d.Text("@type") == "type.googleapis.com/google.rpc.BadRequest").All(d =>
                d.TryGetProperty("fieldViolations", out var fields) && fields.ValueKind == JsonValueKind.Array &&
                fields.GetArrayLength() > 0 && fields.EnumerateArray().All(f => f.Text("field") == "message.token"));
    }

    public void Dispose()
    {
        _http.Dispose();
        _login.Dispose();
    }
}
