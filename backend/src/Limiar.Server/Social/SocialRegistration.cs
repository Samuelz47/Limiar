using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Api;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Limiar.Server.Social;

internal sealed record SendFriendRequest;

/// <summary>Rota que testa código de sala: <c>preview</c> e <c>join</c> somam no mesmo limite (03 §3.11.2).</summary>
internal sealed record TryRoomCode;

internal static class SocialRegistration
{
    public const string Policy = "social-api";
    public const string PushPolicy = "push-write";

    public static IServiceCollection AddSocial(this IServiceCollection services, IConfiguration config, string configDir)
    {
        if (config.GetValue<bool>("Social:PrivateTables:Enabled"))
            throw new InvalidOperationException("Social:PrivateTables:Enabled ainda não é suportado.");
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
