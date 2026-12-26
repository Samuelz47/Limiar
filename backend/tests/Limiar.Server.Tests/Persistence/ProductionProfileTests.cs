using System.Collections.Concurrent;
using Limiar.Server.Persistence;
using Limiar.Server.Tests.Projections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Limiar.Server.Tests.Persistence;

/// <summary>
/// P-97 e P-694: fora de <c>Development</c> e <c>Staging</c> o perfil de produção do banco vale sem ninguém ligar a chave. O <c>Program</c> inteiro contra
/// PostgreSQL real.
/// </summary>
[Collection("pg")]
public sealed class ProductionProfileTests(PgContainerFixture pg)
{
    private const string Key = "Persistence:EnforceProductionProfile";
    private const string Unknown = "AMBIENTE DESCONHECIDO";
    private const string Off = "PERFIL DE PRODUÇÃO DO BANCO DESLIGADO";

    [Theory]
    [InlineData(null)]
    [InlineData("")] // variável de ambiente vazia não desliga
    public async Task Production_without_the_key_refuses_the_superuser(string? value)
    {
        await using var db = await pg.CreateAsync();
        Assert.Contains("superusuário", Refusal(db.ConnectionString, (Key, value)));
    }

    [Theory]
    [InlineData("Persistence:MigrateOnStartup", "true")]
    [InlineData("Persistence:RecoverEscrowOnStartup", "false")]
    public async Task Production_without_the_key_refuses_migrating_and_a_disabled_crash_recovery(string setting, string value)
    {
        await using var db = await pg.CreateAsync();
        Assert.Contains($"{setting}={value}", Refusal(db.AppConnectionString, (setting, value)));
    }

    [Fact]
    public async Task Production_without_the_key_refuses_a_database_that_went_back_in_time()
    {
        await using var db = await pg.CreateAsync();
        await db.NewUserAsync(100);
        await db.ExecAsync("UPDATE server_heartbeat SET beat_at = now() - interval '5 days'");
        Assert.Contains("trava de restauração", Refusal(db.AppConnectionString));
    }

    [Fact]
    public async Task Production_without_the_key_starts_with_the_restricted_role_and_without_the_warning()
    {
        await using var db = await pg.CreateAsync();
        await using var app = new App("Production", db.AppConnectionString);
        Assert.True((await app.CreateClient().GetAsync("/health")).IsSuccessStatusCode);
        Assert.DoesNotContain(app.Log.Entries, e => e.Message.Contains(Off));
        Assert.DoesNotContain(app.Lines, l => l.Contains(Unknown));
        Assert.Contains(app.Log.Entries, e => e.Message.Contains("conectou como 'limiar_app'"));
    }

    [Fact]
    public async Task Production_with_an_explicit_false_starts_and_leaves_a_warning()
    {
        await using var db = await pg.CreateAsync();
        await using var app = new App("Production", db.ConnectionString, (Key, "false"));
        Assert.True((await app.CreateClient().GetAsync("/health")).IsSuccessStatusCode);
        Assert.Single(app.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Off));
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("staging")] // o nome não distingue maiúsculas
    [InlineData("Development")]
    public async Task In_staging_and_development_the_default_stays_off(string environment)
    {
        await using var db = await pg.CreateAsync();
        await using var app = new App(environment, db.ConnectionString);
        Assert.True((await app.CreateClient().GetAsync("/health")).IsSuccessStatusCode);
        Assert.DoesNotContain(app.Log.Entries, e => e.Message.Contains(Off));
        Assert.DoesNotContain(app.Lines, l => l.Contains(Unknown));
    }

    [Theory]
    [InlineData("Prod")]
    [InlineData("Producao")]
    [InlineData("Testing")]
    public async Task P_694_an_unknown_environment_has_the_production_profile_and_a_warning(string environment)
    {
        await using var db = await pg.CreateAsync();
        Assert.Contains("superusuário", Refusal(environment, db.ConnectionString));
        await using (var app = new App(environment, db.AppConnectionString))
        {
            Assert.True((await app.CreateClient().GetAsync("/health")).IsSuccessStatusCode);
            Assert.Contains(app.Log.Entries, e => e.Message.Contains("conectou como 'limiar_app'"));
            Assert.Single(app.Lines, l => l.Contains(Unknown) && l.Contains($"'{environment}'"));
        }
        await using (var app = new App(environment, db.ConnectionString, (Key, "false")))
        {
            Assert.True((await app.CreateClient().GetAsync("/health")).IsSuccessStatusCode);
            Assert.Single(app.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(Off) && e.Message.Contains(environment));
        }
        await db.NewUserAsync(100);
        await db.ExecAsync("UPDATE server_heartbeat SET beat_at = now() - interval '5 days'");
        Assert.Contains("trava de restauração", Refusal(environment, db.AppConnectionString));
    }

    private static string Refusal(string connectionString, params (string Key, string? Value)[] settings) => Refusal("Production", connectionString, settings);

    private static string Refusal(string environment, string connectionString, params (string Key, string? Value)[] settings)
    {
        using var app = new App(environment, connectionString, settings);
        return Assert.ThrowsAny<Exception>(() => app.CreateClient()).ToString();
    }

    private sealed class App(string environment, string connectionString, params (string Key, string? Value)[] settings)
        : WebApplicationFactory<Program>
    {
        private readonly LineProvider _lines = new();
        public ListLogger<PersistenceProfileGuard> Log { get; } = new();
        public IReadOnlyCollection<string> Lines => _lines.Lines;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Jwt:Key", "test-key-test-key-test-key-test-key-1234");
            builder.UseSetting("PlayerDirectory:Secret", "test-player-directory-secret-0123456789");
            builder.UseSetting("ConnectionStrings:Limiar", connectionString);
            builder.UseSetting("Auth:DevicePepper", ServerFactory.TestPepper);
            foreach (var (key, value) in settings)
                if (value is not null) builder.UseSetting(key, value);
            builder.ConfigureLogging(l => l.AddProvider(_lines));
            builder.ConfigureServices(s => s.AddSingleton<ILogger<PersistenceProfileGuard>>(Log));
        }
    }

    /// <summary>Guarda as linhas do log da api inteira.</summary>
    private sealed class LineProvider : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception));
        public void Dispose() { }
    }
}
