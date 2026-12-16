using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;

namespace Limiar.Server.Persistence;

/// <summary>Uma mão encerrada para o <c>hand_history</c> (03 §5). <c>SummaryJson</c> contém cartas: só servidor (04 A1).</summary>
public sealed record HandRecord(
    Guid HandId, string TableId, string Tier, long HandNumber, int LimitValue, long StartedAtMs, long EndedAtMs, string SummaryJson);

/// <summary>
/// <c>PersistenceWorker</c> (03 §1, §5 regra 2, D-049): grava o <c>hand_history</c> fora do loop do Matchmaker e da
/// thread da mesa. Fila limitada a <see cref="Capacity"/> itens; <see cref="TryEnqueue"/> nunca bloqueia: fila cheia
/// descarta a mão com log de erro (<see cref="Dropped"/>). Um leitor só, em lotes, com
/// <c>ON CONFLICT (hand_id) DO NOTHING</c> (regravar a mesma mão não duplica). Erro do banco: tenta de novo com espera
/// crescente, até <see cref="MaxAttempts"/>; depois descarta o lote com log de erro. No desligamento, esvazia a fila.
/// <para>O stack de cada fim de mão (escrow) não passa por aqui: o Matchmaker grava na hora, porque a
/// <c>INV-02-LEDGER</c> daquela versão precisa dele (regra 2).</para>
/// </summary>
public sealed class PersistenceWorker : BackgroundService
{
    public const int Capacity = 1_000;
    public const int MaxBatch = 100;
    public const int MaxAttempts = 5;

    private readonly NpgsqlDataSource _ds;
    private readonly ILogger _log;
    private readonly Channel<HandRecord> _queue = Channel.CreateBounded<HandRecord>(new BoundedChannelOptions(Capacity)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait, // com TryWrite: fila cheia devolve false (descarte explícito)
    });

    private long _written;
    private long _dropped;

    public PersistenceWorker(NpgsqlDataSource dataSource, ILogger<PersistenceWorker>? log = null)
    {
        _ds = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        _log = (ILogger?)log ?? NullLogger.Instance;
    }

    /// <summary>Mãos gravadas (inclui as que já existiam).</summary>
    public long Written => Interlocked.Read(ref _written);

    /// <summary>Mãos descartadas (fila cheia ou erro do banco depois das tentativas).</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Enfileira sem bloquear (chamado na thread da mesa). Fila cheia ou fechada: descarta e devolve false.</summary>
    public bool TryEnqueue(HandRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_queue.Writer.TryWrite(record)) return true;
        Interlocked.Increment(ref _dropped);
        _log.LogError("PersistenceWorker: fila cheia ou fechada; mão {HandId} da mesa {TableId} fora do hand_history",
            record.HandId, record.TableId);
        return false;
    }

    /// <summary>Espera a fila esvaziar (testes e desligamento).</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        while (_queue.Reader.Count > 0 || Volatile.Read(ref _inFlight) > 0)
            await Task.Delay(5, ct).ConfigureAwait(false);
    }

    private int _inFlight;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = _queue.Reader;
        var batch = new List<HandRecord>(MaxBatch);
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
                await DrainOnceAsync(reader, batch, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Writer.TryComplete();
        // Esvazia o que ficou, sem o token de parada do loop (que já foi cancelado pelo host).
        var batch = new List<HandRecord>(MaxBatch);
        while (_queue.Reader.Count > 0 && !cancellationToken.IsCancellationRequested)
            await DrainOnceAsync(_queue.Reader, batch, cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task DrainOnceAsync(ChannelReader<HandRecord> reader, List<HandRecord> batch, CancellationToken ct)
    {
        batch.Clear();
        Interlocked.Increment(ref _inFlight);
        try
        {
            while (batch.Count < MaxBatch && reader.TryRead(out var r)) batch.Add(r);
            if (batch.Count == 0) return;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await WriteAsync(batch, ct).ConfigureAwait(false);
                    Interlocked.Add(ref _written, batch.Count);
                    return;
                }
                catch (Exception ex) when (ex is NpgsqlException or TimeoutException && attempt < MaxAttempts)
                {
                    _log.LogWarning(ex, "PersistenceWorker: falha ao gravar {Count} mãos (tentativa {Attempt})", batch.Count, attempt);
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Add(ref _dropped, batch.Count);
                    _log.LogError(ex, "PersistenceWorker: {Count} mãos descartadas do hand_history", batch.Count);
                    return;
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private async Task WriteAsync(List<HandRecord> batch, CancellationToken ct)
    {
        await using var cmd = _ds.CreateCommand("""
            INSERT INTO hand_history (hand_id, table_id, tier, hand_number, limit_value, started_at, ended_at, summary)
            SELECT h, t, r::room_tier, n, l, to_timestamp(s / 1000.0), to_timestamp(e / 1000.0), j::jsonb
            FROM unnest($1::uuid[], $2::varchar[], $3::text[], $4::bigint[], $5::smallint[], $6::bigint[], $7::bigint[], $8::text[])
                 AS x(h, t, r, n, l, s, e, j)
            ON CONFLICT (hand_id) DO NOTHING
            """);
        cmd.Parameters.Add(new NpgsqlParameter<Guid[]> { TypedValue = [.. batch.Select(b => b.HandId)] });
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. batch.Select(b => b.TableId)] });
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. batch.Select(b => b.Tier)], NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        cmd.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = [.. batch.Select(b => b.HandNumber)] });
        cmd.Parameters.Add(new NpgsqlParameter<short[]> { TypedValue = [.. batch.Select(b => checked((short)b.LimitValue))] });
        cmd.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = [.. batch.Select(b => b.StartedAtMs)] });
        cmd.Parameters.Add(new NpgsqlParameter<long[]> { TypedValue = [.. batch.Select(b => b.EndedAtMs)] });
        cmd.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. batch.Select(b => b.SummaryJson)], NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
