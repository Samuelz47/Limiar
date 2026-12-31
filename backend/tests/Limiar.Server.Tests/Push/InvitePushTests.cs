using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Limiar.Server.Push;
using Limiar.Server.Tests.Hubs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Push;

public sealed class InvitePushTests : IDisposable
{
    private readonly TimerTimeProvider _time = new(DateTimeOffset.FromUnixTimeSeconds(1800000000));
    private readonly ECDsa _ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly Guid _id = Guid.NewGuid();
    private static readonly PushDevice Apple = new(PushPlatform.Ios, new string('a', 64), PushEnvironment.Sandbox);
    private static readonly PushDevice Android = new(PushPlatform.Android, "token-secreto", PushEnvironment.Production);
    private static readonly Func<CancellationToken, Task<string?>> Said = _ => Task.FromResult<string?>("Corvo_Azul te chamou para jogar");
    private DateTimeOffset End => _time.GetUtcNow().AddMinutes(10);

    private Dictionary<string, string?> Config(bool ios) => ios ? new()
    {
        ["Push:Enabled"] = "true", ["Push:Apple:BundleId"] = "app.limiar", ["Push:Apple:TeamId"] = "ABCDE12345",
        ["Push:Apple:KeyId"] = "ABCDE54321",
        ["Push:Apple:PrivateKey"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(_ec.ExportPkcs8PrivateKeyPem())),
    } : new()
    {
        ["Push:Enabled"] = "true", ["Push:Fcm:ProjectId"] = "limiar-test",
        ["Push:Fcm:ServiceAccountJson"] = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            new { client_email = "push@example.org", private_key = _rsa.ExportPkcs8PrivateKeyPem() })),
    };

    private static PushSettings Read(Dictionary<string, string?> values, bool production = false) =>
        PushSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), production);

    private sealed class Hung : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(Timeout.Infinite, ct);
            return Response();
        }
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public readonly ConcurrentQueue<string> Lines = new();
        public ILogger CreateLogger(string category) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { Lines.Enqueue(state.ToString()!); return null; }
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
            Lines.Enqueue(format(state, error) + error);
        public void Dispose() { }
    }

    private static WebApplicationBuilder Builder(Dictionary<string, string?> values, string environment = "Testing")
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        return builder;
    }

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await request.Content!.LoadIntoBufferAsync(ct);
            return reply(request);
        }
    }

    private static HttpResponseMessage Response(int status = 200, string json = "{}") =>
        new((HttpStatusCode)status) { Content = new StringContent(json) };
    private static HttpResponseMessage Login() => Response(200, """{"access_token":"access","expires_in":3600}""");
    private static bool IsLogin(HttpRequestMessage request) => request.RequestUri!.Host == "oauth2.googleapis.com";
    private static string Body(HttpRequestMessage request) => new StreamReader(request.Content!.ReadAsStream()).ReadToEnd();

    private JsonElement Verify(string jwt, bool ios)
    {
        var parts = jwt.Split('.');
        var bytes = Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]);
        var signature = WebEncoders.Base64UrlDecode(parts[2]);
        var header = JsonSerializer.Deserialize<JsonElement>(WebEncoders.Base64UrlDecode(parts[0]));
        Assert.Equal(ios ? "ES256" : "RS256", header.GetProperty("alg").GetString());
        if (ios) Assert.Equal("ABCDE54321", header.GetProperty("kid").GetString());
        Assert.True(ios ? _ec.VerifyData(bytes, signature, HashAlgorithmName.SHA256) :
            _rsa.VerifyData(bytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        return JsonSerializer.Deserialize<JsonElement>(WebEncoders.Base64UrlDecode(parts[1]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_01_PayloadSignatureExpiryAndRenewal(bool ios)
    {
        var device = ios ? Apple : Android;
        int sends = 0, logins = 0;
        string? first = null;
        var fake = new Fake(request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            if (IsLogin(request))
            {
                logins++;
                var claims = Verify(QueryHelpers.ParseQuery(Body(request))["assertion"].ToString(), false);
                Assert.Equal("https://www.googleapis.com/auth/firebase.messaging", claims.GetProperty("scope").GetString());
                Assert.Equal("https://oauth2.googleapis.com/token", claims.GetProperty("aud").GetString());
                Assert.Equal("push@example.org", claims.GetProperty("iss").GetString());
                Assert.Equal(_time.GetUtcNow().ToUnixTimeSeconds() + 3600, claims.GetProperty("exp").GetInt64());
                return Login();
            }
            sends++;
            var body = JsonSerializer.Deserialize<JsonElement>(Body(request));
            const string text = "Corvo_Azul te chamou para jogar";
            var bearer = request.Headers.Authorization!.Parameter!;
            if (ios)
            {
                var claims = Verify(bearer, true);
                Assert.Equal("ABCDE12345", claims.GetProperty("iss").GetString());
                if (sends == 1) first = bearer;
                Assert.Equal(sends != 3, first == bearer);
                if (sends != 2) Assert.Equal(_time.GetUtcNow().ToUnixTimeSeconds(), claims.GetProperty("iat").GetInt64());
                Assert.Equal(sends == 1 ? "api.sandbox.push.apple.com" : "api.push.apple.com", request.RequestUri!.Host);
                Assert.Equal("/3/device/" + Apple.Token, request.RequestUri.AbsolutePath);
                Assert.Equal(HttpVersion.Version20, request.Version);
                Assert.Equal(HttpVersionPolicy.RequestVersionExact, request.VersionPolicy);
                string Header(string name) => request.Headers.GetValues(name).Single();
                Assert.Equal("app.limiar", Header("apns-topic"));
                Assert.Equal("alert", Header("apns-push-type"));
                Assert.Equal("group", Header("apns-collapse-id"));
                Assert.Equal(End.ToUnixTimeSeconds().ToString(), Header("apns-expiration"));
                Assert.Equal(text, body.GetProperty("aps").GetProperty("alert").GetString());
                Assert.Equal(3, body.EnumerateObject().Count());
                Assert.Single(body.GetProperty("aps").EnumerateObject());
            }
            else
            {
                Assert.Equal("access", bearer);
                Assert.Equal("https://fcm.googleapis.com/v1/projects/limiar-test/messages:send", request.RequestUri!.AbsoluteUri);
                var message = body.GetProperty("message");
                Assert.Equal(Android.Token, message.GetProperty("token").GetString());
                Assert.Equal(text, message.GetProperty("notification").GetProperty("body").GetString());
                Assert.Equal(4, message.EnumerateObject().Count());
                Assert.Single(message.GetProperty("notification").EnumerateObject());
                var android = message.GetProperty("android");
                Assert.Equal("600s", android.GetProperty("ttl").GetString());
                Assert.Equal("group", android.GetProperty("collapse_key").GetString());
                Assert.Equal("group", android.GetProperty("notification").GetProperty("tag").GetString());
                body = message.GetProperty("data");
                Assert.Equal(2, body.EnumerateObject().Count());
            }
            Assert.Equal("invite", body.GetProperty("type").GetString());
            Assert.Equal(_id, body.GetProperty("inviteId").GetGuid());
            return Response();
        });
        using var transport = new PushTransport(Read(Config(ios)), _time, fake);
        foreach (int minutes in new[] { 0, 10, 50 })
        {
            _time.Advance(TimeSpan.FromMinutes(minutes));
            Assert.Equal(PushResult.Accepted, await transport.SendAsync(new(device, _id, "group", End, Said), default));
            device = device with { Environment = PushEnvironment.Production };
        }
        Assert.Equal(ios ? 0 : 2, logins);
        Assert.Equal(3, sends);
    }

    [Theory]
    [InlineData(true, 410, "Unregistered", true)]
    [InlineData(true, 400, "BadDeviceToken", true)]
    [InlineData(true, 403, "InvalidProviderToken", false)]
    [InlineData(false, 404, "UNREGISTERED", true)]
    [InlineData(false, 400, "INVALID_ARGUMENT", true)]
    [InlineData(false, 404, "NOT_FOUND", false)]
    [InlineData(false, 400, "BAD_REQUEST", false)]
    public async Task PUSH_02_OnlyInvalidTokenTriggersRemoval(bool ios, int status, string code, bool remove)
    {
        var json = ios ? JsonSerializer.Serialize(new { reason = code }) :
            """{"error":{"details":[{"@type":"type.googleapis.com/google.firebase.fcm.v1.FcmError","errorCode":"CODE"}]}}""".Replace("CODE", code);
        using var transport = new PushTransport(Read(Config(ios)), _time,
            new Fake(r => IsLogin(r) ? Login() : Response(status, json)));
        using var queue = new InviteQueue(transport, _time);
        await queue.StartAsync(default);
        var device = ios ? Apple : Android;
        var devices = new HashSet<PushDevice> { device };
        var result = await queue.EnqueueAsync(device, _id, "group", End, Said);
        if (result == PushResult.InvalidToken) devices.Remove(device);
        Assert.Equal(!remove, devices.Contains(device));
        await queue.StopAsync(default);
    }

    [Theory]
    [InlineData(0L, true)]
    [InlineData(1L, true)]
    [InlineData(-1L, false)]
    [InlineData(null, false)]
    public async Task PUSH_05_AppleTimestampOnlyRemovesOlderRegistration(long? secondsAfterUse, bool remove)
    {
        var used = _time.GetUtcNow();
        // Um milissegundo a mais: igual ao registro não basta.
        var json = JsonSerializer.Serialize(new { reason = "Unregistered", timestamp = used.ToUnixTimeMilliseconds() + 1000 * secondsAfterUse + 1 });
        using var transport = new PushTransport(Read(Config(true)), _time, new Fake(_ => Response(410, json)));
        var result = await transport.SendAsync(new(Apple with { UsedAt = used }, _id, "group", End, Said), default);
        Assert.Equal(remove ? PushResult.InvalidToken : PushResult.TemporaryFailure, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_01_TextIsReadBeforeEachAttempt(bool ios)
    {
        var bodies = new List<string>();
        using var transport = new PushTransport(Read(Config(ios)), _time, new Fake(r =>
        {
            if (IsLogin(r)) return Login();
            bodies.Add(Body(r));
            return Response(429);
        }));
        var texts = new Queue<string?>(["Antes te chamou para jogar", "Depois te chamou para jogar"]);
        Task<PushResult> Send() => transport.SendAsync(new(ios ? Apple : Android, _id, "group", End, _ => Task.FromResult(texts.Dequeue())), default);
        var task = Send();
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers > 0, 3000));
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(PushResult.TemporaryFailure, await task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(2, bodies.Count);
        Assert.Contains("Antes", bodies[0]);
        Assert.Contains("Depois", bodies[1]);

        // Cancelado entre as duas tentativas: a segunda não sai.
        texts = new(["Antes te chamou para jogar", null]);
        task = Send();
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers > 0, 3000));
        _time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(PushResult.Canceled, await task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(3, bodies.Count);
    }

    [Theory]
    [InlineData(false, 429, 75, 2)]
    [InlineData(false, 503, 25, 2)]
    [InlineData(false, 503, 600, 1)]
    [InlineData(true, 429, 30, 2)]
    [InlineData(true, 500, 30, 1)]
    public async Task PUSH_02_RetryAfterAndDeadline(bool ios, int status, int seconds, int expected)
    {
        int sends = 0;
        using var transport = new PushTransport(Read(Config(ios)), _time, new Fake(r =>
        {
            if (IsLogin(r)) return Login();
            sends++;
            var response = Response(status);
            response.Headers.RetryAfter = ios ? new(_time.GetUtcNow().AddSeconds(seconds)) : new(TimeSpan.FromSeconds(seconds));
            return response;
        }));
        var item = new Invite(ios ? Apple : Android, _id, "group", End, Said);
        var task = transport.SendAsync(item, default);
        if (expected == 2)
        {
            _time.Advance(TimeSpan.FromSeconds(seconds - 1));
            Assert.Equal(1, sends);
            _time.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(PushResult.TemporaryFailure, await task.WaitAsync(TimeSpan.FromSeconds(3)));
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(PushResult.TemporaryFailure, await transport.SendAsync(item, default));
        Assert.Equal(expected, sends);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task PUSH_02_NetworkFailureRetriesOnce(bool ios, bool recovers)
    {
        int sends = 0;
        using var transport = new PushTransport(Read(Config(ios)), _time, new Fake(r =>
        {
            if (IsLogin(r)) return Login();
            if (++sends == 2 && recovers) return Response();
            throw new HttpRequestException("fora do ar");
        }));
        var task = transport.SendAsync(new(ios ? Apple : Android, _id, "group", End, Said), default);
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers > 0, 3000));
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(recovers ? PushResult.Accepted : PushResult.TemporaryFailure, await task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(2, sends);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_02_NothingAfterExpiry(bool ios)
    {
        var fake = new Fake(r => IsLogin(r) ? Login() : Response(429));
        using var transport = new PushTransport(Read(Config(ios)), _time, fake);
        var item = new Invite(ios ? Apple : Android, _id, "group", End, Said);
        var task = transport.SendAsync(item, default);
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers > 0, 3000));
        int calls = fake.Calls;
        _time.Advance(TimeSpan.FromMinutes(10)); // o processo só volta depois do vencimento
        Assert.Equal(PushResult.TemporaryFailure, await task.WaitAsync(TimeSpan.FromSeconds(3)));
        using var queue = new InviteQueue(transport, _time);
        Assert.Equal(PushResult.TemporaryFailure, await queue.EnqueueAsync(item.Device, _id, "group", item.Expires, Said));
        Assert.Equal(calls, fake.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_02_HungProviderDoesNotBlockCaller(bool ios)
    {
        var hung = new Hung();
        using var transport = new PushTransport(Read(Config(ios)), _time, hung);
        using var queue = new InviteQueue(transport, _time);
        await queue.StartAsync(default);
        var pending = queue.EnqueueAsync(ios ? Apple : Android, _id, "group", End, Said);
        Assert.False(pending.IsCompleted);
        // O prazo da tentativa nunca passa da validade que resta.
        var expiring = transport.SendAsync(new(ios ? Apple : Android, _id, "group", _time.GetUtcNow().AddMilliseconds(200), Said), default);
        Assert.True(SpinWait.SpinUntil(() => hung.Calls > 0, 3000));
        Assert.Equal(PushResult.TemporaryFailure, await expiring.WaitAsync(TimeSpan.FromSeconds(3)));
        await queue.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(PushResult.TemporaryFailure, await pending.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task PUSH_02_BoundedQueueAndShutdown()
    {
        var fake = new Fake(_ => Response(429));
        using var transport = new PushTransport(Read(Config(true)), _time, fake);
        using var queue = new InviteQueue(transport, _time);
        Task<PushResult> Add() => queue.EnqueueAsync(Apple, _id, "group", End, Said);
        var pending = Enumerable.Range(0, InviteQueue.Capacity).Select(_ => Add()).ToArray();
        Assert.Equal(PushResult.TemporaryFailure, await Add());
        Assert.Equal(1, queue.Dropped);
        await queue.StartAsync(default);
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers > 0, 3000));
        await queue.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.All(await Task.WhenAll(pending), result => Assert.Equal(PushResult.TemporaryFailure, result));
        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public async Task PUSH_02_WaitingProviderDoesNotDelayTheOther()
    {
        int android = 0;
        using var transport = new PushTransport(Read(Config(true).UnionBy(Config(false), x => x.Key).ToDictionary()), _time, new Fake(r =>
        {
            if (IsLogin(r)) return Login();
            if (r.RequestUri!.Host != "fcm.googleapis.com") return Response();
            Interlocked.Increment(ref android);
            var response = Response(429);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(540));
            return response;
        }));
        using var queue = new InviteQueue(transport, _time);
        await queue.StartAsync(default);
        // Todas as vagas do Android esperando e a fila dele cheia.
        var waiting = Enumerable.Range(0, InviteQueue.Slots).Select(_ => queue.EnqueueAsync(Android, _id, "group", End, Said)).ToArray();
        Assert.True(SpinWait.SpinUntil(() => _time.ActiveTimers == InviteQueue.Slots, 3000));
        for (int i = 0; i < InviteQueue.Capacity + 8; i++) _ = queue.EnqueueAsync(Android, _id, "group", End, Said);
        Assert.True(queue.Dropped > 0);

        Assert.Equal(PushResult.Accepted, await queue.EnqueueAsync(Apple, _id, "group", End, Said).WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(InviteQueue.Slots, android);
        Assert.All(waiting, x => Assert.False(x.IsCompleted));
        Assert.Equal(0, queue.Failures(PushPlatform.Ios, PushFailure.QueueFull));
        await queue.StopAsync(default);
    }

    [Theory]
    [InlineData("message.token", true)]
    [InlineData("message.android.ttl", false)]
    [InlineData("message.token,message.data", false)]
    [InlineData("", false)]
    public async Task PUSH_02_BadRequestNamesTheField(string fields, bool remove)
    {
        var json = JsonSerializer.Serialize(new
        {
            error = new
            {
                details = new object[]
                {
                    new Dictionary<string, object> { ["@type"] = "type.googleapis.com/google.firebase.fcm.v1.FcmError", ["errorCode"] = "INVALID_ARGUMENT" },
                    new Dictionary<string, object>
                    {
                        ["@type"] = "type.googleapis.com/google.rpc.BadRequest",
                        ["fieldViolations"] = fields.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(field => new { field }),
                    },
                },
            },
        });
        using var transport = new PushTransport(Read(Config(false)), _time, new Fake(r => IsLogin(r) ? Login() : Response(400, json)));
        Assert.Equal(remove ? PushResult.InvalidToken : PushResult.TemporaryFailure,
            await transport.SendAsync(new(Android, _id, "group", End, Said), default));
        Assert.Equal(1, transport.Failures.Count(PushPlatform.Android, remove ? PushFailure.InvalidToken : PushFailure.Rejected));
    }

    [Fact]
    public async Task PUSH_04_FailuresAreCountedAndLoggedOncePerMinute()
    {
        var logs = new Logs();
        using var transport = new PushTransport(Read(Config(true).UnionBy(Config(false), x => x.Key).ToDictionary()), _time,
            new Fake(r => IsLogin(r) ? Response(400, "chave-secreta") : Response(403, "chave-secreta")), logs);
        async Task Send(PushDevice device) =>
            Assert.Equal(PushResult.TemporaryFailure, await transport.SendAsync(new(device, _id, "group", End, Said), default));
        for (int i = 0; i < 3; i++) await Send(Android);
        await Send(Apple);
        Assert.Equal(["Push Android: falha LoginRefused, 1 desde o início", "Push Ios: falha Unauthorized, 1 desde o início"], logs.Lines);
        Assert.Equal(3, transport.Failures.Count(PushPlatform.Android, PushFailure.LoginRefused));
        Assert.Equal(0, transport.Failures.Count(PushPlatform.Ios, PushFailure.LoginRefused));

        _time.Advance(TimeSpan.FromMinutes(1));
        await Send(Android);
        Assert.Equal("Push Android: falha LoginRefused, 4 desde o início", logs.Lines.Last());
        await transport.SendAsync(new(Android, _id, "group", _time.GetUtcNow(), Said), default);
        Assert.Equal(1, transport.Failures.Count(PushPlatform.Android, PushFailure.Expired));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_03_ClosedUnlessEnabledAndComplete(bool ios)
    {
        var values = Config(ios);
        values.Remove("Push:Enabled");
        var disabled = Read(values);
        values["Push:Enabled"] = "true";
        values["Push:DryRun"] = "true";
        var dry = Read(values);
        Assert.Throws<InvalidOperationException>(() => Read(values, true));
        foreach (var settings in new[] { disabled, dry, Read(new() { ["Push:Enabled"] = "true" }) })
        {
            var fake = new Fake(_ => Response());
            using var transport = new PushTransport(settings, _time, fake);
            using var queue = new InviteQueue(transport, _time);
            await queue.StartAsync(default);
            Assert.Equal(PushResult.Disabled, await queue.EnqueueAsync(ios ? Apple : Android, _id, "group", End, Said));
            Assert.Equal(0, fake.Calls);
            await queue.StopAsync(default);
        }
        values.Remove(ios ? "Push:Apple:TeamId" : "Push:Fcm:ProjectId");
        Assert.Throws<InvalidOperationException>(() => Read(values));
    }

    [Theory]
    [InlineData("Push:Apple:BundleId")]
    [InlineData("Push:Apple:TeamId")]
    [InlineData("Push:Apple:KeyId")]
    [InlineData("Push:Apple:PrivateKey")]
    [InlineData("Push:Fcm:ProjectId")]
    [InlineData("Push:Fcm:ServiceAccountJson")]
    public void PUSH_03_HalfChannelIsRefused(string missing)
    {
        var values = Config(missing.StartsWith("Push:Apple", StringComparison.Ordinal));
        values.Remove(missing);
        values.Remove("Push:Enabled"); // pela metade falha mesmo desligado
        Assert.Throws<InvalidOperationException>(() => Read(values));
    }

    [Theory]
    [InlineData("Push:Apple:TeamId", "ABCDE12345")]
    [InlineData("Push:Fcm:ProjectId", "limiar-test")]
    public void PUSH_03_HalfChannelStopsStartup(string name, string value) =>
        Assert.Throws<InvalidOperationException>(() => PushRegistration.AddInvitePush(Builder(new() { [name] = value })));

    [Fact]
    public void PUSH_03_StartupRefusesDryRunInProductionAndKeysOutsideEnvironment()
    {
        Dictionary<string, string?> dry = new() { ["Push:DryRun"] = "true" };
        PushRegistration.AddInvitePush(Builder(dry));
        Assert.Throws<InvalidOperationException>(() => PushRegistration.AddInvitePush(Builder(dry, "Production")));
        PushRegistration.AddInvitePush(Builder(new(), "Production"));
        foreach (bool ios in new[] { true, false })
            Assert.Contains("ambiente", Assert.Throws<InvalidOperationException>(
                () => PushRegistration.AddInvitePush(Builder(Config(ios)))).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PUSH_04_NoSecretsInLogs(bool ios)
    {
        var device = ios ? Apple : Android;
        var secret = $"{device.Token} {_id} chave-secreta";
        var logs = new Logs();
        var builder = Builder(new());
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs);
        PushRegistration.AddInvitePush(builder);
        int sends = 0;
        var fake = new Fake(r => IsLogin(r) ? Login() : ++sends switch
        {
            1 => Response(403, secret),
            2 => Response(400, secret), // corpo que não é JSON
            _ => throw new InvalidOperationException(secret),
        });
        var settings = Read(Config(ios));
        builder.Services.AddSingleton(sp => new PushTransport(settings, _time, fake, sp.GetRequiredService<ILogger<PushTransport>>()));
        await using var app = builder.Build();
        await app.StartAsync();
        var push = app.Services.GetRequiredService<IInvitePush>();
        for (int i = 0; i < 3; i++)
            Assert.Equal(PushResult.TemporaryFailure,
                await push.EnqueueAsync(device, _id, "group", End, Said).WaitAsync(TimeSpan.FromSeconds(3)));
        await app.StopAsync();
        Assert.Equal(3, sends);
        Assert.Equal(1, push.Failures(device.Platform, PushFailure.Unauthorized));
        Assert.Equal(2, push.Failures(device.Platform, PushFailure.Unexpected));
        Assert.Contains($"Push {device.Platform}: falha Unauthorized, 1 desde o início", logs.Lines);
        Assert.Single(logs.Lines, line => line.Contains("falha Unexpected"));
        foreach (var line in logs.Lines)
        {
            Assert.DoesNotContain(device.Token, line);
            Assert.DoesNotContain(_id.ToString(), line);
            Assert.DoesNotContain("chave-secreta", line);
        }
    }

    [Fact]
    public async Task PUSH_04_NoSecretsInExceptionsOrDiagnostics()
    {
        var secret = Apple.Token + _id + "secret-key";
        var values = Config(true);
        values["Push:Apple:PrivateKey"] = secret;
        var error = Assert.Throws<InvalidOperationException>(() => Read(values));
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("secret-key", error.ToString());
        Assert.DoesNotContain(Apple.Token, Apple.ToString());
        Assert.DoesNotContain(_id.ToString(), new Invite(Apple, _id, "room", End, Said).ToString());
        using var transport = new PushTransport(Read(Config(true)), _time,
            new Fake(_ => throw new InvalidOperationException(secret)));
        using var queue = new InviteQueue(transport, _time);
        await queue.StartAsync(default);
        Assert.Equal(PushResult.TemporaryFailure, await queue.EnqueueAsync(Apple, _id, "group", End, Said));
        await queue.StopAsync(default);
    }

    public void Dispose()
    {
        _ec.Dispose();
        _rsa.Dispose();
    }
}
