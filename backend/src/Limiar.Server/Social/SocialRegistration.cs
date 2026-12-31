using System.Threading.RateLimiting;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Api;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Limiar.Server.Social;

internal sealed record SendFriendRequest;

internal static class SocialRegistration
{
    public const string Policy = "social-api";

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

        var defaults = new SocialLimits();
        services.AddSingleton(new SocialLimits(Limit("Friends", defaults.Friends), Limit("Outgoing", defaults.Outgoing),
            Limit("Incoming", defaults.Incoming), Limit("Blocks", defaults.Blocks), Limit("NicknameHours", defaults.NicknameHours),
            Limit("HistoryDays", defaults.HistoryDays), Limit("PreviousNicknameDays", defaults.PreviousNicknameDays),
            Limit("PairRequestsPerDay", defaults.PairRequestsPerDay)));
        services.AddSingleton<INicknamePolicy>(NicknamePolicy.Load(configDir));
        services.TryAddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddSingleton<PgSocialStore>();

        var perUser = Limit("RequestsPerMinute", 60);
        var sends = Limit("SendsPerMinute", 10);
        var perIp = Limit("SendsPerIpPerMinute", 30);
        services.AddRateLimiter(o =>
        {
            o.AddPolicy(Policy, http => Window(User(http), perUser));
            // O middleware só aplica uma política nomeada por rota. Os dois limites extras usam a mesma recusa.
            o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                ForSends(User, sends), ForSends(http => GuestAuthService.IpKeys(http.Connection.RemoteIpAddress).Ip, perIp));
        });
        return services;
    }

    private static string User(HttpContext http) => http.User.FindFirst("sub")?.Value ?? "";

    private static PartitionedRateLimiter<HttpContext> ForSends(Func<HttpContext, string> key, int limit) =>
        PartitionedRateLimiter.Create<HttpContext, string>(http =>
            http.GetEndpoint()?.Metadata.GetMetadata<SendFriendRequest>() != null
                ? Window(key(http), limit) : RateLimitPartition.GetNoLimiter(""));

    private static RateLimitPartition<string> Window(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
        });
}
