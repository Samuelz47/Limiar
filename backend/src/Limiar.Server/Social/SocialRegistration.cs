using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Api;
using Limiar.Server.Config;
using Limiar.Server.Matchmaking;
using Limiar.Server.Security.Jobs;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Limiar.Server.Social;

internal sealed record SendFriendRequest;

/// <summary>Rota que testa código de sala: <c>preview</c> e <c>join</c> somam no mesmo limite (03 §3.11.2).</summary>
internal sealed record TryRoomCode;

internal static class SocialRegistration
{
    public const string Policy = "social-api";
    public const string PushPolicy = "push-write";

    /// <summary>
    /// Partida privada (03 §3.12.10 e §3.12.11, PRV-26): fail-closed. Deve rodar <b>antes</b> de <c>AddLimiarPostgres</c> e
    /// <c>AddLimiarMatchmaking</c> para que <see cref="IPrivateEntryGate"/> e <see cref="PrivateTableOptions"/> só existam com a chave ligada.
    /// </summary>
    public static IServiceCollection AddPrivateTables(this IServiceCollection services, IConfiguration config, IHostEnvironment? env = null)
    {
        if (!config.GetValue<bool>("Social:PrivateTables:Enabled")) return services;
        if (services.Any(d => d.ServiceType == typeof(PrivateRoomOptions))) return services;

        // Trava de ambiente (Decisão 1 do Security): allowlist estrita Development ou Staging.
        if (env is null || !(env.IsDevelopment() || env.IsStaging()))
            throw new InvalidOperationException(
                $"Social:PrivateTables:Enabled só é permitido em Development ou Staging (ambiente atual: {env?.EnvironmentName ?? "desconhecido"}).");

        // Incompatibilidade de boot com credenciais de compra real até a liberação de produção.
        foreach (var storeSection in new[] { "Purchases:Google", "Purchases:Apple" })
            foreach (var (key, value) in config.GetSection(storeSection).AsEnumerable(makePathsRelative: false))
                if (!string.IsNullOrWhiteSpace(value))
                    throw new InvalidOperationException(
                        $"Social:PrivateTables:Enabled não pode subir com credenciais de compra real configuradas ({key}).");

        if (!config.GetValue<bool>("Social:Enabled"))
            throw new InvalidOperationException("Social:PrivateTables:Enabled exige Social:Enabled=true.");
        if (!config.GetValue<bool>("Social:Rooms:Enabled"))
            throw new InvalidOperationException("Social:PrivateTables:Enabled exige Social:Rooms:Enabled=true.");
        if (!config.GetValue("SecurityJobs:Enabled", true))
            throw new InvalidOperationException("Social:PrivateTables:Enabled exige SecurityJobs:Enabled=true.");
        var cs = config.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("Social:PrivateTables:Enabled exige ConnectionStrings:Limiar.");

        int ReadRange(string key, int fallback, int min, int max)
        {
            var raw = config["Social:PrivateTables:" + key];
            var n = string.IsNullOrWhiteSpace(raw) ? fallback
                : int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                    ? parsed : throw new InvalidOperationException($"Social:PrivateTables:{key} inválido.");
            return n >= min && n <= max ? n
                : throw new InvalidOperationException($"Social:PrivateTables:{key} fora de {min} a {max}.");
        }

        var tableOptions = new PrivateTableOptions
        {
            MaxTables = ReadRange("MaxTables", 50, 1, 10_000),
            StallSeconds = ReadRange("StallSeconds", 15, 1, 600),
            MaxBotReplacements = ReadRange("MaxBotReplacements", 2, 0, 4),
        };
        tableOptions.Validate();

        var roomOptions = new PrivateRoomOptions(
            Enabled: true,
            ConfirmSeconds: ReadRange("ConfirmSeconds", 45, 1, 600),
            CheckSeconds: ReadRange("CheckSeconds", 30, 1, 600),
            DailyLossLimit: ReadRange("DailyLossLimit", 1200, 200, 10_000));

        // 03 §3.12.8 / SEC-S1-182: os 12 limites dos sinais são obrigatórios só com a chave ligada.
        var signals = PrivateSignalOptions.Read(config);

        services.AddSingleton(tableOptions);
        services.AddSingleton(roomOptions);
        services.AddSingleton(signals);
        services.AddSingleton<PrivateTableDevices>();
        services.AddSingleton(sp =>
        {
            var buyIn = sp.GetService<LimiarConfig>()?.Economy.Rooms.FirstOrDefault(r => r.Tier == "rookie")?.MinBuyIn ?? 200;
            return new PrivateEntryRules(buyIn, roomOptions.DailyLossLimit);
        });
        services.AddSingleton<PgPrivateEntryGate>();
        services.AddSingleton<IPrivateEntryGate>(sp => sp.GetRequiredService<PgPrivateEntryGate>());
        return services;
    }

    public static IServiceCollection AddSocial(this IServiceCollection services, IConfiguration config, string configDir, IHostEnvironment? env = null)
    {
        services.AddPrivateTables(config, env);
        if (!config.GetValue<bool>("Social:Enabled")) return services;
        var cs = config.GetConnectionString(PersistenceConnection.Name);
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("Social:Enabled exige ConnectionStrings:Limiar.");

        int Limit(string key, int fallback)
        {
            var n = config.GetValue("Social:" + key, fallback);
            return n is > 0 and <= 10000 ? n : throw new InvalidOperationException($"Social:{key} fora de 1 a 10000.");
        }

        // 03 §3.11: ligar Amigos não liga a sala. Sem Social:Enabled, nem chega aqui.
        var rooms = config.GetValue<bool>("Social:Rooms:Enabled");
        if (rooms)
        {
            var d = new RoomLimits();
            services.AddSingleton(new RoomLimits(Limit("Rooms:IdleMinutes", d.IdleMinutes), Limit("Rooms:LinkMinutes", d.LinkMinutes),
                Limit("Rooms:InviteMinutes", d.InviteMinutes), Limit("Rooms:InviteCooldownMinutes", d.InviteCooldownMinutes),
                Limit("Rooms:InvitesPerPairPerDay", d.InvitesPerPairPerDay), Limit("Rooms:InvitesPerHour", d.InvitesPerHour),
                Limit("Rooms:MemberDays", d.MemberDays), Limit("Rooms:EncountersPerDay", d.EncountersPerDay),
                Limit("Rooms:Devices", d.Devices), Limit("Rooms:DeviceDays", d.DeviceDays), Limit("Rooms:RefreshSeconds", d.RefreshSeconds),
                Limit("Rooms:MaxRooms", d.MaxRooms), Limit("Rooms:PeoplePerRoom", d.PeoplePerRoom), Limit("Rooms:RoomsPerDay", d.RoomsPerDay),
                Limit("Rooms:LinksPerDay", d.LinksPerDay)));
            services.AddSingleton<PgRoomStore>();
            services.AddSingleton<WaitingRooms>();
            services.AddSingleton<RoomInvitePush>();
            if (config.GetValue<bool>("Social:PrivateTables:Enabled"))
                services.AddHostedService<PrivateMatchMonitorService>();
        }

        var defaults = new SocialLimits();
        services.AddSingleton(new SocialLimits(Limit("Friends", defaults.Friends), Limit("Outgoing", defaults.Outgoing),
            Limit("Incoming", defaults.Incoming), Limit("Blocks", defaults.Blocks), Limit("NicknameHours", defaults.NicknameHours),
            Limit("HistoryDays", defaults.HistoryDays), Limit("PreviousNicknameDays", defaults.PreviousNicknameDays),
            Limit("PairRequestsPerDay", defaults.PairRequestsPerDay), rooms));
        services.AddSingleton<INicknamePolicy>(NicknamePolicy.Load(configDir));
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddSingleton<PgSocialStore>();

        var perUser = Limit("RequestsPerMinute", 60);
        var sends = Limit("SendsPerMinute", 10);
        var perIp = Limit("SendsPerIpPerMinute", 30);
        var codes = Limit("Rooms:CodesPerMinute", 10);
        var codesPerIp = Limit("Rooms:CodesPerIpPerMinute", 30);
        var pushWrites = Limit("Rooms:PushWritesPerMinute", 10);
        services.AddRateLimiter(o =>
        {
            o.AddPolicy(Policy, http => Window(User(http), perUser));
            o.AddPolicy(PushPolicy, http => Window(User(http), pushWrites));
            // O middleware só aplica uma política nomeada por rota. Os dois limites extras usam a mesma recusa.
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                For<SendFriendRequest>(User, sends), For<SendFriendRequest>(Ip, perIp),
                For<TryRoomCode>(User, codes), For<TryRoomCode>(Ip, codesPerIp));
        });
        return services;
    }

    private static string User(HttpContext http) => http.User.FindFirst("sub")?.Value ?? "";

    private static string Ip(HttpContext http) => GuestAuthService.IpKeys(http.Connection.RemoteIpAddress).Ip;

    private static PartitionedRateLimiter<HttpContext> For<TRoute>(Func<HttpContext, string> key, int limit) where TRoute : class =>
        PartitionedRateLimiter.Create<HttpContext, string>(http =>
            http.GetEndpoint()?.Metadata.GetMetadata<TRoute>() != null
                ? Window(key(http), limit) : RateLimitPartition.GetNoLimiter(""));

    private static RateLimitPartition<string> Window(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
        });
}
