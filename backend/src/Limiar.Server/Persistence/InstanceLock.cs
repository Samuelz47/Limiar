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

    /// <summary>
    /// Intervalo da conferência ativa da trava. A queda que o PostgreSQL ou o sistema avisam (processo da sessão encerrado,
    /// conexão fechada) é vista na hora, sem esperar o intervalo; ele vale para a que ninguém avisa (rede muda). Padrão 10 s.
    /// </summary>
    public int CheckIntervalSeconds { get; set; } = 10;
}

/// <summary>
/// O que o Matchmaker precisa saber da trava de instância única (SEC-M4L2-06, D-167): só há débito novo com ela.
/// </summary>
public interface IInstanceLease
{
    /// <summary>Esta instância acha que segura a trava (em memória, sem I/O). Reversível: volta quando ela é retomada.</summary>
    bool Held { get; }

    /// <summary>
    /// Pergunta ao PostgreSQL se a sessão que tomou a trava ainda a segura. Devolve o número dessa sessão (muda a cada
    /// retomada), ou <c>null</c> se não segura ou se não deu para conferir. Não lança. O mesmo número em duas chamadas prova
    /// que a trava foi desta instância durante todo o intervalo entre elas: é uma trava de sessão, tomada uma vez só.
    /// </summary>
    ValueTask<long?> ConfirmAsync();
}

/// <summary>
/// Trava de instância única no PostgreSQL (SEC-M4L-03, condição da D-052; 03 §5 regra 4). O crash recovery do boot devolve
/// todo escrow às carteiras, o que só é correto se nenhuma outra api estiver jogando com esse banco: uma 2ª instância com a
/// 1ª viva devolveria os escrows das mesas vivas e a 1ª criaria fichas no cash-out (regra de ouro 6).
/// <list type="bullet">
/// <item>No <see cref="StartingAsync"/>, antes de qualquer outro serviço (é registrada na frente de todos, então roda antes
/// do crash recovery e do Kestrel), toma <c>pg_try_advisory_lock</c> de <b>sessão</b> numa conexão dedicada. Sem a trava
/// em <see cref="InstanceLockOptions.WaitSeconds"/>, a partida falha.</item>
/// <item>A conexão fica aberta enquanto o processo vive, com uma leitura pendente que acusa a queda na hora, e é conferida a
/// cada <see cref="InstanceLockOptions.CheckIntervalSeconds"/>. Se cair (o PostgreSQL reiniciou, rede), a trava some com ela:
/// a instância tenta retomá-la; se ela segue ocupada por <see cref="TakenGraceSeconds"/> (ou <c>WaitSeconds</c>, se maior),
/// outra instância a pegou e esta para (<see cref="IHostApplicationLifetime.StopApplication"/>) com log crítico. A espera
/// existe porque a sessão antiga avisa a queda <b>antes</b> de soltar a trava.</item>
/// <item>Sem a trava, o Matchmaker não faz débito novo (<see cref="IInstanceLease"/>, SEC-M4L2-06): ele confere no banco
/// antes e depois de cada débito, sem depender de o monitor ter notado a queda.</item>
/// </list>
/// As travas consultivas são por banco; a de 2 inteiros não se sobrepõe às de 1 inteiro do ledger, e o espaço
/// <see cref="LockSpace"/> é diferente dos do auth guest.
/// </summary>
public sealed class InstanceLock(
    NpgsqlDataSource dataSource,
    InstanceLockOptions options,
    ILogger<InstanceLock> log,
    IHostApplicationLifetime? lifetime = null) : IHostedLifecycleService, IInstanceLease, IAsyncDisposable
{
    /// <summary>Espaço da trava (<c>pg_advisory_lock(int, int)</c>): "LMi1".</summary>
    public const int LockSpace = 0x4C4D6931;

    public const int LockKey = 1;

    /// <summary>Quanto a trava pode seguir ocupada, depois de perdida, antes de concluir que outra instância a tem.</summary>
    public const int TakenGraceSeconds = 5;

    /// <summary>Teto de uma conferência (<see cref="ConfirmAsync"/>): o laço do Matchmaker espera por ela.</summary>
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Espera entre as tentativas de retomar a trava perdida (sem ela a api recusa entradas).</summary>
    private static readonly TimeSpan RetakeDelay = TimeSpan.FromSeconds(1);

    private const string HoldsSql = """
        SELECT EXISTS (
          SELECT 1 FROM pg_locks
          WHERE locktype = 'advisory' AND granted AND objsubid = 2
            AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            AND classid::bigint = $1 AND objid::bigint = $2 AND pid = $3)
        """;

    private readonly NpgsqlDataSource _ds = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    private readonly CancellationTokenSource _stop = new();
    private Session? _session;
    private long _sessions;
    private Task? _monitor;

    /// <summary>A sessão do PostgreSQL que tomou a trava. <c>Lost</c> dispara quando alguém descobre que ela caiu.</summary>
    private sealed class Session(NpgsqlConnection connection, long number)
    {
        public NpgsqlConnection Connection { get; } = connection;
        public int Pid { get; } = connection.ProcessID;
        public long Number { get; } = number;
        public CancellationTokenSource Lost { get; } = new();
    }

    /// <inheritdoc/>
    public bool Held => Volatile.Read(ref _session) is { Lost.IsCancellationRequested: false };

    /// <inheritdoc/>
    /// <remarks>
    /// Usa outra conexão do pool e lê <c>pg_locks</c>: vale o que o servidor sabe, mesmo que esta ponta ainda ache a conexão
    /// da trava viva. Resposta "não segura" derruba a sessão na hora (o monitor passa a retomar).
    /// </remarks>
    public async ValueTask<long?> ConfirmAsync()
    {
        if (Volatile.Read(ref _session) is not { Lost.IsCancellationRequested: false } session)
            return null;
        try
        {
            using var timeout = new CancellationTokenSource(ConfirmTimeout);
            await using var c = await _ds.OpenConnectionAsync(timeout.Token).ConfigureAwait(false);
            if (await HoldsAsync(c, session.Pid, timeout.Token).ConfigureAwait(false))
                return session.Number;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Trava de instância: sem resposta à conferência; débito novo recusado (SEC-M4L2-06)");
            return null;
        }
        log.LogCritical("Trava de instância: o PostgreSQL diz que esta instância não a segura mais; débito novo recusado até " +
            "retomá-la (SEC-M4L2-06)");
        await session.Lost.CancelAsync().ConfigureAwait(false);
        return null;
    }

    private static async Task<bool> HoldsAsync(NpgsqlConnection c, int pid, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(HoldsSql, c) { CommandTimeout = 5 };
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = LockSpace });
        cmd.Parameters.Add(new NpgsqlParameter<long> { TypedValue = LockKey });
        cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = pid });
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, options.WaitSeconds));
        while (true)
        {
            var c = await TryAcquireAsync(_ds, cancellationToken).ConfigureAwait(false);
            if (c is not null)
            {
                Volatile.Write(ref _session, new Session(c, ++_sessions));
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
        DateTime? takenSince = null;
        while (!_stop.IsCancellationRequested)
        {
            if (Volatile.Read(ref _session) is { } session)
            {
                try
                {
                    await WatchAsync(session).ConfigureAwait(false);
                    continue;
                }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    log.LogCritical(ex, "Trava de instância: a conexão caiu e a trava foi junto; entradas e recompras recusadas " +
                        "até retomá-la (SEC-M4L2-06)");
                    await session.Lost.CancelAsync().ConfigureAwait(false);
                    Volatile.Write(ref _session, null);
                    // Fecha de verdade em vez de devolver ao pool: uma conexão ainda viva seguiria segurando a trava.
                    NpgsqlConnection.ClearPool(session.Connection);
                    await session.Connection.DisposeAsync().ConfigureAwait(false);
                }
            }

            try
            {
                var again = await TryAcquireAsync(_ds, _stop.Token).ConfigureAwait(false);
                if (again is not null)
                {
                    takenSince = null;
                    Volatile.Write(ref _session, new Session(again, ++_sessions));
                    log.LogWarning("Trava de instância retomada");
                    continue;
                }
                takenSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - takenSince >= TimeSpan.FromSeconds(Math.Max(TakenGraceSeconds, options.WaitSeconds)))
                {
                    log.LogCritical("Trava de instância tomada por outra api enquanto esta estava sem conexão: parando esta instância (SEC-M4L-03)");
                    lifetime?.StopApplication();
                    return;
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                log.LogError(ex, "Trava de instância: banco sem resposta; tentando de novo em {Interval}", RetakeDelay);
            }

            try { await Task.Delay(RetakeDelay, _stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Um intervalo de vigia: a leitura pendente lança assim que a conexão cai (ou que <see cref="ConfirmAsync"/> descobre a
    /// perda); passado o intervalo sem queda, confere a trava na própria sessão. Lança se ela não a segura mais.
    /// </summary>
    private async Task WatchAsync(Session session)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, session.Lost.Token);
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.CheckIntervalSeconds));
        await session.Connection.WaitAsync(interval, stop.Token).ConfigureAwait(false);
        if (!await HoldsAsync(session.Connection, session.Pid, stop.Token).ConfigureAwait(false))
            throw new InvalidOperationException("A sessão está viva, mas não segura mais a trava de instância.");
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
        if (Interlocked.Exchange(ref _session, null) is { } session)
        {
            var c = session.Connection;
            try
            {
                await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock($1, $2)", c);
                unlock.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockSpace });
                unlock.Parameters.Add(new NpgsqlParameter<int> { TypedValue = LockKey });
                await unlock.ExecuteScalarAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Trava de instância: unlock falhou (fechar a conexão solta a trava)");
                NpgsqlConnection.ClearPool(c);
            }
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
