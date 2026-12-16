using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Limiar.Server.Persistence;

/// <summary>Opções da trava de instância única (<c>InstanceLock:*</c>).</summary>
public sealed class InstanceLockOptions
{
    public const string Section = "InstanceLock";

    /// <summary>
    /// Quanto o boot espera a trava antes de desistir (ex.: a instância antiga ainda está saindo num deploy). Padrão 10 s.
    /// </summary>
    public int WaitSeconds { get; set; } = 10;

    /// <summary>Intervalo da conferência da conexão que segura a trava. Padrão 10 s.</summary>
    public int CheckIntervalSeconds { get; set; } = 10;
}

/// <summary>
/// Trava de instância única no PostgreSQL (SEC-M4L-03, condição da D-052; 03 §5 regra 4). O crash recovery do boot devolve
/// todo escrow às carteiras, o que só é correto se nenhuma outra api estiver jogando com esse banco: uma 2ª instância com a
/// 1ª viva devolveria os escrows das mesas vivas e a 1ª criaria fichas no cash-out (regra de ouro 6).
/// <list type="bullet">
/// <item>No <see cref="StartingAsync"/>, antes de qualquer outro serviço (é registrada na frente de todos, então roda antes
/// do crash recovery e do Kestrel), toma <c>pg_try_advisory_lock</c> de <b>sessão</b> numa conexão dedicada. Sem a trava
/// em <see cref="InstanceLockOptions.WaitSeconds"/>, a partida falha.</item>
/// <item>A conexão fica aberta enquanto o processo vive e é conferida a cada <see cref="InstanceLockOptions.CheckIntervalSeconds"/>.
/// Se cair (o PostgreSQL reiniciou, rede), a trava some com ela: a instância tenta retomá-la; se outra instância a pegou
/// nesse meio-tempo, esta para (<see cref="IHostApplicationLifetime.StopApplication"/>) com log crítico.</item>
/// </list>
/// As travas consultivas são por banco; a de 2 inteiros não se sobrepõe às de 1 inteiro do ledger, e o espaço
/// <see cref="LockSpace"/> é diferente dos do auth guest.
/// </summary>
public sealed class InstanceLock(
    NpgsqlDataSource dataSource,
    InstanceLockOptions options,
    ILogger<InstanceLock> log,
    IHostApplicationLifetime? lifetime = null) : IHostedLifecycleService, IAsyncDisposable
{
    /// <summary>Espaço da trava (<c>pg_advisory_lock(int, int)</c>): "LMi1".</summary>
    public const int LockSpace = 0x4C4D6931;

    public const int LockKey = 1;

    private readonly NpgsqlDataSource _ds = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    private readonly CancellationTokenSource _stop = new();
    private NpgsqlConnection? _connection;
    private Task? _monitor;

    /// <summary>Esta instância segura a trava agora.</summary>
    public bool Held => Volatile.Read(ref _connection) is not null;

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, options.WaitSeconds));
        while (true)
        {
            var c = await TryAcquireAsync(_ds, cancellationToken).ConfigureAwait(false);
            if (c is not null)
            {
                Volatile.Write(ref _connection, c);
                break;
            }
            if (DateTime.UtcNow >= deadline)
                throw new InvalidOperationException(
                    "Outra instância da api está viva com este banco (trava de instância única, SEC-M4L-03). Esta não sobe: o " +
                    "crash recovery devolveria os escrows das mesas da outra e criaria fichas. Pare a outra antes do deploy.");
            log.LogWarning("Trava de instância ocupada por outra api; tentando de novo");
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
        }
        log.LogInformation("Trava de instância única tomada");
        _monitor = Task.Run(MonitorAsync);
    }

    /// <summary>
    /// Tenta tomar a trava numa conexão nova. Conseguiu: devolve a conexão, que segura a trava até ser fechada; senão
    /// <c>null</c> (outra sessão a tem).
    /// </summary>
    public static async Task<NpgsqlConnection?> TryAcquireAsync(NpgsqlDataSource dataSource, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        var c = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock($1, $2)", c);
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockSpace });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockKey });
            if (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
                return c;
        }
        catch
        {
            await c.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        await c.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    private async Task MonitorAsync()
    {
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.CheckIntervalSeconds));
        while (!_stop.IsCancellationRequested)
        {
            try { await Task.Delay(interval, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            var c = Volatile.Read(ref _connection);
            if (c is not null)
            {
                try
                {
                    await using var ping = new NpgsqlCommand("SELECT 1", c);
                    await ping.ExecuteScalarAsync(_stop.Token).ConfigureAwait(false);
                    continue;
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    log.LogCritical(ex, "Trava de instância: a conexão caiu e a trava foi junto; tentando retomar");
                    Volatile.Write(ref _connection, null);
                    await c.DisposeAsync().ConfigureAwait(false);
                }
            }

            try
            {
                var again = await TryAcquireAsync(_ds, _stop.Token).ConfigureAwait(false);
                if (again is not null)
                {
                    Volatile.Write(ref _connection, again);
                    log.LogWarning("Trava de instância retomada");
                    continue;
                }
                log.LogCritical("Trava de instância tomada por outra api enquanto esta estava sem conexão: parando esta instância (SEC-M4L-03)");
                lifetime?.StopApplication();
                return;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogError(ex, "Trava de instância: banco sem resposta; tentando de novo em {Interval}", interval);
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Solta a trava por último (os outros serviços param antes, ao contrário da ordem de partida).</summary>
    public async Task StoppedAsync(CancellationToken cancellationToken) => await ReleaseAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync() => await ReleaseAsync().ConfigureAwait(false);

    private async Task ReleaseAsync()
    {
        if (!_stop.IsCancellationRequested) await _stop.CancelAsync().ConfigureAwait(false);
        if (_monitor is { } m)
        {
            try { await m.ConfigureAwait(false); }
            catch (Exception ex) { log.LogDebug(ex, "Trava de instância: monitor terminou com erro"); }
        }
        if (Interlocked.Exchange(ref _connection, null) is { } c)
        {
            try
            {
                await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock($1, $2)", c);
                unlock.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockSpace });
                unlock.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockKey });
                await unlock.ExecuteScalarAsync().ConfigureAwait(false);
            }
            catch (Exception ex) { log.LogWarning(ex, "Trava de instância: unlock falhou (fechar a conexão solta a trava)"); }
            await c.DisposeAsync().ConfigureAwait(false);
            log.LogInformation("Trava de instância solta");
        }
    }
}

public static class InstanceLockServiceCollectionExtensions
{
    /// <summary>
    /// Trava de instância única (SEC-M4L-03) quando há <c>ConnectionStrings:Limiar</c> e o crash recovery está ligado; sem
    /// banco (memória, dev), nada muda.
    /// Usa o <see cref="NpgsqlDataSource"/> registrado pelo <c>AddLimiarPostgres</c>. O serviço entra na <b>frente</b> de
    /// todos os <see cref="IHostedService"/>: o host chama o <c>StartingAsync</c> na ordem de registro, então a trava vem
    /// antes do crash recovery (e das migrações) de qualquer jeito.
    /// </summary>
    public static IServiceCollection AddLimiarInstanceLock(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(PersistenceOptions.ConnectionStringName))) return services;
        // A trava protege o crash recovery. Sem ele (Persistence:RecoverEscrowOnStartup=false, só nos testes que sobem o
        // Program com um banco fictício; o 04 A6 exige o recovery ligado em staging/produção), não há o que proteger e
        // não há banco para travar.
        var persistence = configuration.GetSection(PersistenceOptions.Section).Get<PersistenceOptions>() ?? new PersistenceOptions();
        if (!persistence.RecoverEscrowOnStartup) return services;

        var options = configuration.GetSection(InstanceLockOptions.Section).Get<InstanceLockOptions>() ?? new InstanceLockOptions();
        services.AddSingleton(sp => new InstanceLock(
            sp.GetRequiredService<NpgsqlDataSource>(),
            options,
            sp.GetRequiredService<ILogger<InstanceLock>>(),
            sp.GetService<IHostApplicationLifetime>()));
        services.Insert(0, ServiceDescriptor.Singleton<IHostedService>(sp => sp.GetRequiredService<InstanceLock>()));
        return services;
    }
}
