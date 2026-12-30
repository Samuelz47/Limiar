using System.Globalization;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;
using Limiar.Engine.Table;
using Limiar.Server.Auth;
using Limiar.Server.Tables;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using EngineLeaveTable = Limiar.Engine.Table.LeaveTable;
using EngineLeaveSettledHand = Limiar.Engine.Table.LeaveSettledHand;
using EngineSetLeaveAfterHand = Limiar.Engine.Table.SetLeaveAfterHand;
using EngineRebuy = Limiar.Engine.Table.Rebuy;

namespace Limiar.Server.Hubs;

/// <summary>
/// Hub SignalR da mesa (03 §3). Só traduz mensagem ↔ comando (AGENTS.md regra 1): identidade vem do JWT, assento
/// vem do <see cref="ITableGateway"/>, e toda decisão de jogo é da mesa. Os comandos de jogo da mão são montados em
/// <c>Tables/ClientHandCommands</c>: o hub não referencia <c>Limiar.Engine.Hand</c> (04 A2.2 item 3). Cada comando
/// passa, nesta ordem, por:
/// <list type="number">
/// <item>validação estrita do JSON (no protocolo, <see cref="HubJson.Options"/>: campo extra, tipo errado ou campo
/// obrigatório ausente → erro de invocação, sem ack e sem tocar a mesa);</item>
/// <item><c>pv</c> da conexão (<c>CLIENT_OUTDATED</c>) e rate limit por conexão e por usuário (<c>RATE_LIMITED</c>;
/// o 3º excesso em 60 s fecha a conexão). O do usuário (<see cref="HubLimits"/>) soma as conexões e não zera na reconexão;</item>
/// <item>idempotência por <c>(userId, commandId)</c> por 60 s (<see cref="CommandIdempotencyCache"/>);</item>
/// <item><c>tableId</c> = mesa onde o usuário está sentado, senão <c>NOT_SEATED</c> + log de segurança (04 A1);</item>
/// <item>envio ao gateway e conversão do resultado em <see cref="CommandAck"/>.</item>
/// </list>
/// Conexão (M2-T6): ao conectar, a conexão vira a atual do usuário no <see cref="ConnectionRegistry"/> (a anterior
/// recebe <c>SessionReplaced</c> e é fechada) e, se ele está sentado, entra no grupo da mesa com
/// <c>TableSnapshot</c> automático (<see cref="ITableSubscriptions"/>). Os eventos saem pela
/// <see cref="SignalRFrameDispatcher"/>, nunca direto do hub.
/// </summary>
[Authorize]
public sealed class TableHub(
    ITableGateway gateway,
    CommandIdempotencyCache idempotency,
    ConnectionRegistry connections,
    ITableSubscriptions subscriptions,
    HubLimits limits,
    AccountGate gate,
    TimeProvider time,
    IOptions<LimiarHubOptions> options,
    ILogger<TableHub> logger) : Hub
{
    /// <summary>Rota do hub (03 §3.1).</summary>
    public const string Path = "/hubs/table";

    /// <summary>Único método de cliente (03 §3.2).</summary>
    public const string ClientEventMethod = "Event";

    /// <summary>Query string da versão do protocolo (03 §3.1).</summary>
    public const string ProtocolVersionQuery = "pv";

    private const string RateLimiterItem = "limiar.rateLimiter";
    private const string OutdatedItem = "limiar.outdated";

    private readonly LimiarHubOptions _options = options.Value;

    public override async Task OnConnectedAsync()
    {
        Context.Items[RateLimiterItem] = new ConnectionRateLimiter(time, _options);

        var pv = ReadProtocolVersion();
        if (pv < _options.MinProtocolVersion)
        {
            // 03 §3.1: aceita, avisa e fecha.
            Context.Items[OutdatedItem] = true;
            HubLog.ClientOutdated(logger, UserId, pv, _options.MinProtocolVersion);
            var envelope = new EventEnvelope<ClientOutdatedPayload>(
                EventTypes.ClientOutdated, "", null, 0, NowMs, new ClientOutdatedPayload());
            await Clients.Caller.SendAsync(ClientEventMethod, envelope, Context.ConnectionAborted);
            Context.Abort();
            return;
        }

        // 03 §3.1: a conexão nova substitui a anterior e, se sentado, recebe o TableSnapshot (reconexão transparente).
        var connection = connections.Register(Context);
        // A conta foi bloqueada entre a autenticação e o registro: quem bloqueia derruba o que já está registrado, e aqui cai o resto.
        if (gate.IsBlocked(UserId))
        {
            connection.Abort();
            return;
        }
        await subscriptions.SubscribeAsync(connection);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.UserIdentifier is { Length: > 0 } userId)
            connections.Unregister(userId, Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    // ---- Matchmaking ----

    public Task<CommandAck> JoinMatchmaking(JoinMatchmakingCommand command) =>
        RunIdempotent(nameof(JoinMatchmaking), command?.CommandId, () =>
        {
            RequireText(nameof(JoinMatchmaking), command!.Tier, "tier");
            return ToAckAsync(command.CommandId,
                gateway.JoinMatchmakingAsync(Player(), command.Tier, command.BuyIn, CancellationToken.None));
        });

    public Task<CommandAck> CancelMatchmaking(CancelMatchmakingCommand command) =>
        RunIdempotent(nameof(CancelMatchmaking), command?.CommandId, () =>
            ToAckAsync(command!.CommandId, gateway.CancelMatchmakingAsync(Player(), CancellationToken.None)));

    // ---- Mesa ----

    public Task<CommandAck> LeaveTable(LeaveTableCommand command) =>
        RunSeated(nameof(LeaveTable), command?.CommandId, command?.TableId, null,
            seat => new EngineLeaveTable(seat.Seat));

    /// <summary>D-305: agenda ou cancela a saída ao fim da mão identificada. Nunca vira <see cref="LeaveTable"/>.</summary>
    public Task<CommandAck> SetLeaveAfterHand(SetLeaveAfterHandCommand command) =>
        RunSeated(nameof(SetLeaveAfterHand), command?.CommandId, command?.TableId, command?.HandId,
            seat => new EngineSetLeaveAfterHand(seat.Seat, command!.HandId, command.Enabled));

    /// <summary>D-305: sai no intervalo da mão identificada; com a mão em curso ou já limpa, é recusado sem efeito.</summary>
    public Task<CommandAck> LeaveSettledHand(LeaveSettledHandCommand command) =>
        RunSeated(nameof(LeaveSettledHand), command?.CommandId, command?.TableId, command?.HandId,
            seat => new EngineLeaveSettledHand(seat.Seat, command!.HandId));

    public Task<CommandAck> Rebuy(RebuyCommand command) =>
        RunSeated(nameof(Rebuy), command?.CommandId, command?.TableId, null,
            seat => new EngineRebuy(seat.Seat, command!.Amount),
            // SEC-T8-04. Só o comando que vai executar conta: a repetição do mesmo commandId (reenvio depois de reconectar)
            // sai do cache, com o ack da 1ª vez. A recusa não fica no cache.
            admit: () => limits.TryRebuy(UserId));

    public Task<CommandAck> ChooseReveal(ChooseRevealCommand command) =>
        RunSeated(nameof(ChooseReveal), command?.CommandId, command?.TableId, command?.HandId,
            seat => ClientHandCommands.ChooseReveal(seat.Seat, command!.Slot));

    public Task<CommandAck> PlaceBet(PlaceBetCommand command) =>
        RunSeated(nameof(PlaceBet), command?.CommandId, command?.TableId, command?.HandId,
            seat => ClientHandCommands.PlaceBet(seat.Seat, command!.TurnId, command.Action, command.Amount)
                ?? throw UnknownEnumValue());

    public Task<CommandAck> HitOrStay(HitOrStayCommand command) =>
        RunSeated(nameof(HitOrStay), command?.CommandId, command?.TableId, command?.HandId,
            seat => ClientHandCommands.HitOrStay(seat.Seat, command!.TurnId, command.Decision)
                ?? throw UnknownEnumValue());

    // ---- Sempre válidos (sem commandId: não são idempotentes, não mudam estado) ----

    public async Task<CommandAck<EventEnvelope<TableSnapshotPayload>>> Resync(ResyncCommand command)
    {
        // SEC-T12-04: o rate limit vem antes da validação (comando malformado também consome e conta excesso).
        if (Guard() is { } code) return HubAcks.Fail<EventEnvelope<TableSnapshotPayload>>(Guid.Empty, code);
        if (command is null) throw Invalid(nameof(Resync), "payload ausente");
        RefuseIfReplaced(nameof(Resync));

        var seat = await FindSeatOrLogAsync(nameof(Resync), command.TableId);
        EventEnvelope<TableSnapshotPayload>? snapshot;
        try
        {
            snapshot = seat is null ? null : await gateway.GetSnapshotAsync(seat, Context.ConnectionAborted);
        }
        catch (TableBusyException)
        {
            return HubAcks.Fail<EventEnvelope<TableSnapshotPayload>>(Guid.Empty, ErrorCodes.RateLimited);
        }
        RefuseIfReplaced(nameof(Resync)); // substituída enquanto lia o snapshot: o ack não sai por esta conexão
        return snapshot is null
            ? HubAcks.Fail<EventEnvelope<TableSnapshotPayload>>(Guid.Empty, ErrorCodes.NotSeated)
            : new CommandAck<EventEnvelope<TableSnapshotPayload>>(true, Guid.Empty, snapshot, snapshot.StateVersion);
    }

    public CommandAck<SyncClockResult> SyncClock(SyncClockCommand command)
    {
        if (Guard() is { } code) return HubAcks.Fail<SyncClockResult>(Guid.Empty, code);
        if (command is null) throw Invalid(nameof(SyncClock), "payload ausente");
        return new CommandAck<SyncClockResult>(true, Guid.Empty, new SyncClockResult(NowMs));
    }

    // ---- Pipeline ----

    private Task<CommandAck> RunSeated(
        string method, Guid? commandId, string? tableId, Guid? handId, Func<SeatLocation, TableCommand> build, Func<bool>? admit = null) =>
        RunIdempotent(method, commandId, async () =>
        {
            RequireText(method, tableId, "tableId");
            var seat = await FindSeatOrLogAsync(method, tableId!);
            if (seat is null) return HubAcks.Fail(commandId!.Value, ErrorCodes.NotSeated);
            if (admit is not null && !admit()) return HubAcks.Fail(commandId!.Value, ErrorCodes.RateLimited);
            return await ToAckAsync(commandId!.Value,
                gateway.SubmitAsync(seat, build(seat), commandId!.Value, handId, CancellationToken.None));
        });

    private Task<CommandAck> RunIdempotent(string method, Guid? commandId, Func<Task<CommandAck>> execute)
    {
        // SEC-T12-04: Guard antes da validação — comando malformado também consome token e conta excesso (inclusive o
        // que fecha a conexão). Recusa por limite não entra no cache: repetir depois vale.
        if (Guard() is { } code) return Task.FromResult(HubAcks.Fail(commandId ?? Guid.Empty, code));
        if (commandId is not { } id || id == Guid.Empty) throw Invalid(method, "commandId ausente ou vazio");
        return idempotency.GetOrExecuteAsync(UserId, id, execute);
    }

    /// <summary><c>CLIENT_OUTDATED</c> / <c>RATE_LIMITED</c> (fechando a conexão no excesso final), ou <c>null</c>.</summary>
    private string? Guard()
    {
        if (Context.Items.ContainsKey(OutdatedItem)) return ErrorCodes.ClientOutdated;
        var limiter = (ConnectionRateLimiter)Context.Items[RateLimiterItem]!;
        var decision = limiter.TryAcquire();
        // A conexão primeiro: o que ela já recusou não gasta o balde do usuário.
        if (decision == RateLimitDecision.Allowed && !limits.Commands.TryAcquire(UserId).Allowed)
            decision = limiter.Exceeded();
        switch (decision)
        {
            case RateLimitDecision.Allowed:
                return null;
            case RateLimitDecision.Disconnect:
                HubLog.RateLimitDisconnect(logger, UserId, Context.ConnectionId);
                Context.Abort();
                return ErrorCodes.RateLimited;
            default:
                return ErrorCodes.RateLimited;
        }
    }

    /// <summary>
    /// Conexão substituída por outra do mesmo usuário (SEC-T12-07): já recebeu <c>SessionReplaced</c> e está sendo
    /// fechada; não devolve estado. Erro de invocação (como comando inválido), sem código novo no contrato.
    /// </summary>
    private void RefuseIfReplaced(string method)
    {
        if (connections.IsCurrent(UserId, Context.ConnectionId)) return;
        HubLog.ReplacedConnectionCommand(logger, method, UserId, Context.ConnectionId);
        Context.Abort();
        throw new HubException("Sessão substituída.");
    }

    /// <summary>Assento do usuário se for na mesa pedida; senão <c>null</c> + log de segurança (04 A1, regra 2).</summary>
    private async Task<SeatLocation?> FindSeatOrLogAsync(string method, string tableId)
    {
        var seat = await gateway.FindSeatAsync(UserId, Context.ConnectionAborted);
        if (seat is not null && string.Equals(seat.TableId, tableId, StringComparison.Ordinal)) return seat;
        HubLog.TableMismatch(logger, method, UserId, tableId, seat?.TableId);
        return null;
    }

    private async Task<CommandAck> ToAckAsync(Guid commandId, Task<GatewayResult> pending)
    {
        var result = await pending;
        if (result.Ok) return HubAcks.Ok(commandId, result.StateVersion);
        var code = result.ErrorCode!;
        if (!HubAcks.IsKnown(code))
        {
            HubLog.UnknownErrorCode(logger, code);
            code = ErrorCodes.WrongPhase;
        }
        return HubAcks.Fail(commandId, code, result.Reason);
    }

    private PlayerContext Player()
    {
        var user = Context.User;
        return new PlayerContext(
            UserId,
            user?.FindFirst(HubClaims.DisplayName)?.Value,
            user?.FindFirst(HubClaims.DeviceHash)?.Value,
            Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString(),
            user?.FindFirst(HubClaims.SignupDeviceHash)?.Value);
    }

    /// <summary>Identidade: só o claim <c>sub</c> do JWT (04 A1, regra 1). Nunca o payload nem o ConnectionId.</summary>
    private string UserId =>
        Context.UserIdentifier is { Length: > 0 } id ? id : throw new HubException("Não autenticado.");

    private long NowMs => time.GetUtcNow().ToUnixTimeMilliseconds();

    private int ReadProtocolVersion()
    {
        var raw = Context.GetHttpContext()?.Request.Query[ProtocolVersionQuery].ToString();
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var pv) ? pv : 0;
    }

    private void RequireText(string method, string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw Invalid(method, $"{field} vazio");
    }

    private HubException Invalid(string method, string reason)
    {
        HubLog.InvalidCommand(logger, method, Context.UserIdentifier ?? "?", reason);
        return new HubException("Comando inválido.");
    }

    /// <summary>Enum fora do contrato. O JSON do hub só aceita nomes (<see cref="HubJson.Options"/>); defesa em profundidade.</summary>
    private static HubException UnknownEnumValue() => new("Comando inválido.");
}
