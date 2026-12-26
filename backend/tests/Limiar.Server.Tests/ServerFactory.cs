using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Limiar.Server.Tests;

/// <param name="connectionString">
/// <c>ConnectionStrings:Limiar</c> (auth guest, M4-T3). Padrão: em Production, uma string fictícia (a api exige uma, e
/// o pool do Npgsql só conecta no 1º uso); nos outros ambientes, nenhuma (as rotas de auth não existem). Passe
/// <see cref="NoConnectionString"/> para tirar a de Production.
/// </param>
/// <param name="testerTokens"><c>Auth:TesterTokens:Enabled</c> (SEC-T16-01). Padrão: ligada em Staging, como no compose.</param>
internal sealed class ServerFactory(
    string environment,
    string? jwtKey = "test-key-test-key-test-key-test-key-1234",
    string? playerDirectorySecret = "test-player-directory-secret-0123456789",
    bool? devAuth = null,
    string? connectionString = null,
    bool? testerTokens = null,
    string? devicePepper = ServerFactory.TestPepper) : WebApplicationFactory<Program>
{
    public const string TestPepper = "test-device-pepper-test-device-pepper-0001";
    public const string NoConnectionString = "";
    private const string FictitiousConnectionString = "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        // UseSetting (não ConfigureAppConfiguration): o Program lê a config durante a construção do builder.
        if (jwtKey is not null) builder.UseSetting("Jwt:Key", jwtKey);
        if (devAuth is not null) builder.UseSetting("DevAuth:Enabled", devAuth.Value ? "true" : "false");
        if (playerDirectorySecret is not null) builder.UseSetting("PlayerDirectory:Secret", playerDirectorySecret);

        var cs = connectionString ?? (environment == "Production" ? FictitiousConnectionString : null);
        if (!string.IsNullOrEmpty(cs)) builder.UseSetting("ConnectionStrings:Limiar", cs);
        // Banco fictício: sem crash recovery no boot (M4-T2) nem perfil de produção (P-97), que conectariam. O perfil é provado
        // com PostgreSQL real em ProductionProfileTests.
        if (cs == FictitiousConnectionString)
        {
            builder.UseSetting("Persistence:RecoverEscrowOnStartup", "false");
            builder.UseSetting("Persistence:EnforceProductionProfile", "false");
        }
        if (devicePepper is not null) builder.UseSetting("Auth:DevicePepper", devicePepper);
        var testers = testerTokens ?? environment == "Staging";
        builder.UseSetting("Auth:TesterTokens:Enabled", testers ? "true" : "false");
    }
}
