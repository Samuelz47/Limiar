using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Limiar.Server.Tests;

internal sealed class ServerFactory(
    string environment,
    string? jwtKey = "test-key-test-key-test-key-test-key-1234",
    string? playerDirectorySecret = "test-player-directory-secret-0123456789",
    bool? devAuth = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        // UseSetting (não ConfigureAppConfiguration): o Program lê a config durante a construção do builder.
        if (jwtKey is not null) builder.UseSetting("Jwt:Key", jwtKey);
        if (devAuth is not null) builder.UseSetting("DevAuth:Enabled", devAuth.Value ? "true" : "false");
        if (playerDirectorySecret is not null) builder.UseSetting("PlayerDirectory:Secret", playerDirectorySecret);
    }
}
