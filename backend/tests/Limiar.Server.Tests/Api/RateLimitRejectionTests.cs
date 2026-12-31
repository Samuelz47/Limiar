using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using Limiar.Server.Api;
using Limiar.Server.Social;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Tests.Api;

/// <summary>P-138: o <c>429 RATE_LIMITED</c> é o mesmo em toda política e não depende do <c>AddGuestAuth</c>.</summary>
public sealed class RateLimitRejectionTests
{
    private const string Body = """{"error":{"code":"RATE_LIMITED","message":"Muitas tentativas. Tente mais tarde."}}""";

    /// <summary>Cada política com o limite dela por minuto. Política nova entra aqui.</summary>
    public static TheoryData<string, int> Policies => new()
    {
        { AuthEndpoints.RateLimitPolicy, 10 },
        { SocialRegistration.Policy, 60 },
        { ShopEndpoints.UserRateLimitPolicy, AdsEndpoints.RequestsPerMinutePerUser },
        { LobbyEndpoints.RateLimitPolicy, LobbyEndpoints.RequestsPerMinutePerUser },
        { AdsEndpoints.RateLimitPolicy, AdsEndpoints.RequestsPerMinutePerUser },
        { PurchaseEndpoints.ConfirmRateLimitPolicy, PurchaseEndpoints.ConfirmsPerMinute },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public async Task Every_policy_answers_the_same_429(string policy, int limit)
    {
        await using var app = await StartAsync(policy, auth: policy == AuthEndpoints.RateLimitPolicy);
        var http = app.GetTestClient();
        for (var i = 0; i < limit; i++) Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/x")).StatusCode);

        var limited = await http.GetAsync("/x");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(MediaTypeHeaderValue.Parse("application/json; charset=utf-8"), limited.Content.Headers.ContentType);
        Assert.Equal(Body, await limited.Content.ReadAsStringAsync());
    }

    /// <summary>A lista acima cobre as políticas das rotas do <c>Program</c>, e o <c>Program</c> usa a recusa comum.</summary>
    [Fact]
    public async Task The_program_has_no_policy_outside_the_list()
    {
        await using var factory = new ServerFactory("Production");
        await using var app = factory.WithWebHostBuilder(b => b.UseSetting("Social:Enabled", "true")); // banco fictício: todas as rotas existem
        var used = app.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .SelectMany(e => e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>()).Select(a => a.PolicyName).ToHashSet();
        Assert.Equal(Policies.Select(p => (string?)p[0]).Order(), used.Order());

        var rejected = app.Services.GetRequiredService<IOptions<RateLimiterOptions>>().Value.OnRejected;
        Assert.Equal(typeof(RateLimitRejection), rejected!.GetMethodInfo().DeclaringType!.DeclaringType);
    }

    /// <summary>Só a recusa comum e o registro da área: o <c>AddGuestAuth</c> entra apenas para a política dele.</summary>
    private static async Task<WebApplication> StartAsync(string policy, bool auth)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Services.AddRateLimitRejection();
        if (auth) builder.Services.AddGuestAuth(new ConfigurationBuilder().Build(), builder.Environment);
        else
        {
            var fictitious = new ConfigurationBuilder().AddInMemoryCollection(
                [KeyValuePair.Create("ConnectionStrings:Limiar", (string?)"Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x")]).Build();
            fictitious["Social:Enabled"] = "true";
            builder.Services.AddSocial(fictitious, Path.Combine(AppContext.BaseDirectory, "config"));
            builder.Services.AddUserRateLimit().AddAds(fictitious).AddPurchases(new ConfigurationBuilder().Build());
        }
        var app = builder.Build();
        app.Use((ctx, next) =>
        {
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "u1")], "test"));
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.7");
            return next(ctx);
        });
        app.UseRateLimiter();
        app.MapGet("/x", () => Results.Ok()).RequireRateLimiting(policy);
        await app.StartAsync();
        return app;
    }
}
