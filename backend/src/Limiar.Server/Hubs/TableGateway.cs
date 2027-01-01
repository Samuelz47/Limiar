using Limiar.Contracts;
using Limiar.Contracts.Private;
using Limiar.Engine.Table;
using Limiar.Server.Matchmaking;
using Limiar.Server.Tables;

namespace Limiar.Server.Hubs;

/// <summary>
/// <see cref="ITableGateway"/> real (D-023) sobre <see cref="Matchmaker"/>, <see cref="TableRegistry"/> e
/// <see cref="TableActor"/>:
/// <list type="bullet">
/// <item><c>JoinMatchmaking</c>/<c>CancelMatchmaking</c> → Matchmaker (saldo, buy-in, <c>ALREADY_SEATED</c> e fila são
/// dele). <c>Queued</c> é sucesso sem <c>stateVersion</c>: o snapshot chega quando o Matchmaker sentar (listener).</item>
/// <item><c>LeaveTable</c> e <c>Rebuy</c> → Matchmaker (cash-out e débito na carteira pelo ledger; recompra direta no
/// actor criaria fichas sem débito). A recompra leva o <c>commandId</c> como chave até o ledger (M4-T18).</item>
/// <item><c>LeaveSettledHand</c> → Matchmaker, como a saída normal; <c>SetLeaveAfterHand</c> → actor. Mão, fase e ocupante
/// são conferidos na fila da mesa (D-305), sem a janela descrita abaixo.</item>
/// <item><c>ChooseReveal</c>/<c>PlaceBet</c>/<c>HitOrStay</c> → actor da mesa, depois de conferir que o <c>handId</c> é
/// o da mão atual (<c>STALE_TURN</c> sem efeito, 04 A1 regra 3) e que o assento ainda é do mesmo ocupante.</item>
/// </list>
/// <para>
/// <c>SeatLocation.PlayerId</c> aqui é o id <b>interno</b> do assento (<c>SeatState.PlayerId</c>, o mesmo do
/// <see cref="TableRegistry"/>): só circula no servidor; o <c>playerId</c> do fio é o opaco do <c>IPlayerDirectory</c>.
/// </para>
/// <para>
/// Limite conhecido: as checagens de <c>handId</c> e ocupante leem o último estado publicado (<c>TableActor.Current</c>)
/// e o comando é aplicado logo depois pela fila da mesa; entre as duas coisas a mesa pode mudar de mão. Para
/// <c>PlaceBet</c>/<c>HitOrStay</c> o <c>turnId</c> (monótono por mesa) fecha a janela no engine; para
/// <c>ChooseReveal</c> o efeito possível é escolher a própria carta da mão nova (intenção do próprio dono, sem ganho).
/// Fechar de vez exige um "submit condicional" no <c>TableActor</c> (registrado no relatório da M2-T6).
/// </para>
/// </summary>
public sealed class TableGateway(Matchmaker matchmaker, TableRegistry tables, SnapshotBuilder snapshots, ILogger<TableGateway> log)
    : ITableGateway
{
    public const string FallbackDisplayName = "Jogador";

    public ValueTask<SeatLocation?> FindSeatAsync(string userId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(tables.TryGetSeat(userId, out var a) ? new SeatLocation(a.TableId, a.Seat, a.PlayerId) : null);

    public async Task<GatewayResult> SubmitAsync(
        SeatLocation seat, TableCommand command, Guid commandId, Guid? handId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seat);
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            switch (command)
            {
                case LeaveTable:
                    return UserOf(seat) is { } leaving
                        ? From(await matchmaker.LeaveAsync(leaving).ConfigureAwait(false))
                        : GatewayResult.Fail(ErrorCodes.NotSeated);

                case LeaveSettledHand settled:
                    return UserOf(seat) is { } user
                        ? From(await matchmaker.LeaveSettledHandAsync(user, seat.TableId, seat.PlayerId, settled.HandId).ConfigureAwait(false))
                        : GatewayResult.Fail(ErrorCodes.NotSeated);

                case SetLeaveAfterHand mark:
                    return await SetLeaveAfterHandAsync(seat, mark).ConfigureAwait(false);

                case Rebuy rebuy:
                    // C1 (M4-T18): o commandId tipado do hub vira a chave da recompra no ledger, montada no Matchmaker.
                    return UserOf(seat) is { } buyer
                        ? From(await matchmaker.RebuyAsync(buyer, rebuy.Amount, commandId).ConfigureAwait(false))
                        : GatewayResult.Fail(ErrorCodes.NotSeated);

                case PlayHand:
                    return await PlayAsync(seat, command, handId).ConfigureAwait(false);

                default:
                    log.LogError("Gateway: comando {Command} não vem do hub", command.GetType().Name);
                    return GatewayResult.Fail(ErrorCodes.WrongPhase);
            }
        }
        catch (ObjectDisposedException)
        {
            return GatewayResult.Fail(ErrorCodes.NotSeated); // mesa encerrada no meio do caminho
        }
    }

    public async Task<GatewayResult> JoinMatchmakingAsync(PlayerContext player, string tier, long buyIn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(player);
        var request = new JoinRequest(
            new MatchmakingPlayer(player.UserId, string.IsNullOrWhiteSpace(player.DisplayName) ? FallbackDisplayName : player.DisplayName,
                player.DeviceHash, player.RemoteIp, player.SignupDeviceHash),
            tier, buyIn);
        try
        {
            var result = await matchmaker.JoinAsync(request).ConfigureAwait(false);
            return result.Status switch
            {
                JoinStatus.Seated => GatewayResult.Success(result.StateVersion),
                JoinStatus.Queued => GatewayResult.Success(),
                _ => GatewayResult.Fail(result.ErrorCode ?? ErrorCodes.WrongPhase),
            };
        }
        catch (ObjectDisposedException)
        {
            return GatewayResult.Fail(ErrorCodes.ServerDraining); // servidor desligando
        }
    }

    public async Task<GatewayResult> CancelMatchmakingAsync(PlayerContext player, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(player);
        try
        {
            return From(await matchmaker.CancelAsync(player.UserId).ConfigureAwait(false));
        }
        catch (ObjectDisposedException)
        {
            return GatewayResult.Fail(ErrorCodes.ServerDraining);
        }
    }

    public async Task<EventEnvelope<TableSnapshotPayload>?> GetSnapshotAsync(SeatLocation seat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seat);
        if (!tables.TryGetTable(seat.TableId, out var table)) return null;
        var frame = await snapshots.ReadAsync(table.Actor, table.Tier, seat.Seat, seat.PlayerId, table.IsPrivate).ConfigureAwait(false);
        return frame is null ? null : SnapshotBuilder.ToEnvelope(frame);
    }

    private async Task<GatewayResult> PlayAsync(SeatLocation seat, TableCommand command, Guid? handId)
    {
        if (tables.GetActor(seat.TableId) is not { } actor)
            return GatewayResult.Fail(ErrorCodes.NotSeated);

        var state = actor.Current.State;
        if (state.Seats[seat.Seat] is not { } occupant || occupant.PlayerId != seat.PlayerId)
            return GatewayResult.Fail(ErrorCodes.NotSeated);
        if (handId is null || state.Phase != TablePhase.InHand || ClientHandCommands.CurrentHandId(state) != handId)
            return GatewayResult.Fail(ErrorCodes.StaleTurn);

        try
        {
            var result = await actor.SubmitFromClientAsync(seat.PlayerId, command).ConfigureAwait(false);
            return GatewayResult.FromTable(result, actor.Current.StateVersion);
        }
        catch (TableBusyException)
        {
            return GatewayResult.Fail(ErrorCodes.RateLimited); // teto da fila (P-03 b): a mesa não viu o comando
        }
    }

    private async Task<GatewayResult> SetLeaveAfterHandAsync(SeatLocation seat, SetLeaveAfterHand mark)
    {
        if (tables.GetActor(seat.TableId) is not { } actor)
            return GatewayResult.Fail(ErrorCodes.NotSeated);
        try
        {
            var result = await actor.SetLeaveAfterHandAsync(seat.Seat, seat.PlayerId, mark.HandId, mark.Enabled).ConfigureAwait(false);
            return GatewayResult.FromTable(result, actor.Current.StateVersion);
        }
        catch (TableBusyException)
        {
            return GatewayResult.Fail(ErrorCodes.RateLimited);
        }
    }

    /// <summary>Dono humano do assento (o <c>LeaveTable</c>/<c>Rebuy</c> do Matchmaker é por usuário).</summary>
    private string? UserOf(SeatLocation seat) => tables.FindUserId(seat.TableId, seat.PlayerId);

    private static GatewayResult From(MatchmakingResult r) =>
        r.Ok ? GatewayResult.Success(r.StateVersion) : GatewayResult.Fail(r.ErrorCode!, r.Reason);
}
