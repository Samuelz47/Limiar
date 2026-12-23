using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.HeadlessClient;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Limiar.LoadTest;

/// <summary>Uma tentativa de abrir o WebSocket do hub.</summary>
public readonly record struct ConnectAttempt(double AtSec, string UserId, ConnectOutcome Outcome);

public enum ConnectOutcome
{
    Ok,

    /// <summary>HTTP 429 antes do WebSocket (limite de conexões por usuário ou IP, 03 §3.1).</summary>
    TooMany,

    /// <summary>Outra falha (api fora do ar, rede).</summary>
    Failed,
}

/// <summary>
/// Recusas vistas pelos clientes de um grupo (os jogadores da carga, ou os abusadores): acks <c>RATE_LIMITED</c> de
/// qualquer método, <c>429</c> na conexão e quedas não pedidas. Também guarda a linha do tempo das tentativas de conexão
/// (a volta em massa depois de uma queda) e as quedas.
/// </summary>
public sealed class RefusalStats(Func<double> nowSec)
{
    private long _rateLimitedAcks, _droppedAfterRateLimited;
    private readonly ConcurrentQueue<ConnectAttempt> _attempts = new();
    private readonly ConcurrentQueue<double> _drops = new();

    public double Now => nowSec();
    public long RateLimitedAcks => Interlocked.Read(ref _rateLimitedAcks);
    public long DroppedAfterRateLimited => Interlocked.Read(ref _droppedAfterRateLimited);
    public long Connect429 => _attempts.Count(a => a.Outcome == ConnectOutcome.TooMany);
    public IReadOnlyList<ConnectAttempt> Attempts => [.. _attempts];
    public IReadOnlyList<double> Drops => [.. _drops];

    public void RateLimited() => Interlocked.Increment(ref _rateLimitedAcks);
    public void Attempt(string userId, ConnectOutcome outcome) => _attempts.Enqueue(new ConnectAttempt(Now, userId, outcome));

    public void Closed(bool afterRateLimited)
    {
        _drops.Enqueue(Now);
        if (afterRateLimited) Interlocked.Increment(ref _droppedAfterRateLimited);
    }

    /// <summary>
    /// A volta depois da primeira queda: quantas conexões reabriram, em quanto tempo (contado do 1º WebSocket aceito
    /// depois da queda, que é quando a api voltou a atender) e quantos <c>429</c> houve no caminho. Nulo se nada caiu.
    /// </summary>
    public object? MassReturn()
    {
        if (_drops.IsEmpty) return null;
        var dropAt = _drops.Min();
        var after = _attempts.Where(a => a.AtSec >= dropAt).OrderBy(a => a.AtSec).ToList();
        var ok = after.Where(a => a.Outcome == ConnectOutcome.Ok).ToList();
        var refused = after.Where(a => a.Outcome == ConnectOutcome.TooMany).ToList();
        var firstOk = ok.Count > 0 ? ok[0].AtSec : dropAt;
        // 1ª reconexão de cada usuário: quem caiu de novo depois não conta duas vezes.
        var back = ok.GroupBy(a => a.UserId).Select(g => g.First().AtSec - firstOk).Order().ToArray();
        double At(double p) => back.Length == 0 ? 0 : Math.Round(LatencySummary.Percentile(back, p), 1);
        int Within(double sec) => back.Count(v => v <= sec);
        return new
        {
            droppedAtSec = Math.Round(dropAt, 1),
            firstAcceptedAfterSec = Math.Round(firstOk - dropAt, 1),
            usersBack = back.Length,
            backAfterFirstAcceptedSec = new { p50 = At(0.50), p90 = At(0.90), p95 = At(0.95), max = At(1.0) },
            backWithin = new { s1 = Within(1), s5 = Within(5), s10 = Within(10), s20 = Within(20), s30 = Within(30), s60 = Within(60) },
            connect429 = refused.Count,
            usersRefused = refused.Select(a => a.UserId).Distinct().Count(),
            max429PerUser = refused.Count == 0 ? 0 : refused.GroupBy(a => a.UserId).Max(g => g.Count()),
            otherFailedAttempts = after.Count(a => a.Outcome == ConnectOutcome.Failed),
        };
    }
}

/// <summary>
/// O protocolo JSON do cliente embrulhado para contar <c>RATE_LIMITED</c> em qualquer ack (ações, <c>JoinMatchmaking</c>,
/// <c>Rebuy</c>, <c>Resync</c>, <c>SyncClock</c>, <c>LeaveTable</c>) sem mudar o <c>HeadlessPlayer</c>. Uma instância por
/// conexão: <see cref="SawRateLimited"/> diz se aquela conexão já teve recusa antes de cair.
/// </summary>
public sealed class CountingHubProtocol(IHubProtocol inner, RefusalStats stats) : IHubProtocol
{
    private int _saw;

    public bool SawRateLimited => Volatile.Read(ref _saw) != 0;

    public string Name => inner.Name;
    public int Version => inner.Version;
    public TransferFormat TransferFormat => inner.TransferFormat;
    public bool IsVersionSupported(int version) => inner.IsVersionSupported(version);
    public void WriteMessage(HubMessage message, IBufferWriter<byte> output) => inner.WriteMessage(message, output);
    public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message) => inner.GetMessageBytes(message);

    public bool TryParseMessage(ref ReadOnlySequence<byte> input, IInvocationBinder binder, [NotNullWhen(true)] out HubMessage? message)
    {
        if (!inner.TryParseMessage(ref input, binder, out message)) return false;
        if (message is CompletionMessage { Result: var result } && CodeOf(result) == ErrorCodes.RateLimited)
        {
            Volatile.Write(ref _saw, 1);
            stats.RateLimited();
        }
        return true;
    }

    private static string? CodeOf(object? result) => result switch
    {
        CommandAck a => a.Error?.Code,
        CommandAck<SyncClockResult> s => s.Error?.Code,
        CommandAck<JsonElement> j => j.Error?.Code,
        _ => null,
    };
}

/// <summary>
/// A mesma conexão do <see cref="HeadlessRunner.UrlConnector"/> (só WebSocket, <c>?access_token=…&amp;pv=1</c>, JSON do
/// contrato), com a contagem de recusas, e guardando os sockets vivos para o <c>--drop-all-at-min</c>.
/// </summary>
public sealed class CountingConnector(Uri baseAddress, TokenSource tokens, RefusalStats stats)
{
    private readonly ConcurrentDictionary<ClientWebSocket, string> _sockets = new();
    private volatile bool _closing;

    /// <summary>Daqui em diante, fechar uma conexão é o encerramento, não uma queda.</summary>
    public void Closing() => _closing = true;

    public async Task<HubConnection> ConnectAsync(string userId)
    {
        var token = await tokens.GetAsync(userId);
        var url = new Uri(baseAddress, $"{HubNames.Path}?access_token={Uri.EscapeDataString(token)}&pv={ProtocolInfo.ProtocolVersion}");
        var protocol = new CountingHubProtocol(
            new JsonHubProtocol(Options.Create(new JsonHubProtocolOptions { PayloadSerializerOptions = ContractJson.Options })), stats);
        var builder = new HubConnectionBuilder()
            .WithUrl(url, c =>
            {
                c.Transports = HttpTransportType.WebSockets;
                c.SkipNegotiation = true;
                c.WebSocketFactory = async (context, ct) => await OpenAsync(userId, context.Uri, ct);
            });
        builder.Services.AddSingleton<IHubProtocol>(protocol); // vale o último registro: substitui o JSON padrão
        var connection = builder.Build();
        connection.Closed += error =>
        {
            // Queda pedida pelo próprio cliente (StopAsync/Dispose) chega sem erro durante o encerramento.
            if (!_closing) stats.Closed(protocol.SawRateLimited);
            return Task.CompletedTask;
        };
        return connection;
    }

    private async ValueTask<WebSocket> OpenAsync(string userId, Uri uri, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            var ws = new UriBuilder(uri) { Scheme = uri.Scheme is "https" or "wss" ? "wss" : "ws" }.Uri;
            await socket.ConnectAsync(ws, ct);
        }
        catch
        {
            stats.Attempt(userId, socket.HttpStatusCode == HttpStatusCode.TooManyRequests ? ConnectOutcome.TooMany : ConnectOutcome.Failed);
            socket.Dispose();
            throw;
        }
        stats.Attempt(userId, ConnectOutcome.Ok);
        _sockets[socket] = userId;
        return socket;
    }

    /// <summary>Corta todas as conexões abertas de uma vez, sem aviso, como uma queda de rede ou do proxy (a api segue no ar).</summary>
    public int AbortAll()
    {
        var n = 0;
        foreach (var socket in _sockets.Keys)
        {
            if (!_sockets.TryRemove(socket, out _) || socket.State != WebSocketState.Open) continue;
            socket.Abort();
            n++;
        }
        return n;
    }
}
