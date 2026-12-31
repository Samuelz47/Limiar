using System.Security.Claims;
using Limiar.Server.Auth;
using Limiar.Server.Hubs;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Limiar.Server.Tests.Security;

public sealed class JwtSubjectTests
{
    [Fact]
    public async Task Production_bearer_identity_uses_subject_and_keeps_display_name()
    {
        await using var server = new ServerFactory("Production");
        using var scope = server.Services.CreateScope();
        var services = scope.ServiceProvider;
        const string subject = "2f441e46-4518-4de2-82de-423a43a6f062";
        const string displayName = "Sereno_Lobo_123";
        var token = services.GetRequiredService<ITokenIssuer>().Issue(subject, displayName);
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Headers.Authorization = $"Bearer {token.AccessToken}";

        var result = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);

        Assert.True(result.Succeeded, result.Failure?.Message);
        var identity = Assert.IsAssignableFrom<ClaimsIdentity>(result.Principal?.Identity);
        Assert.Equal(HubClaims.UserId, identity.NameClaimType);
        Assert.Equal(subject, identity.Name);
        Assert.Equal(displayName, identity.FindFirst(HubClaims.DisplayName)?.Value);
    }
}
