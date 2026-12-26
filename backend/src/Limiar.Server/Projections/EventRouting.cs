using System.Collections.Frozen;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;

namespace Limiar.Server.Projections;

/// <summary>Como um tipo de evento de domínio sai para os clientes (04 A2.2 item 4).</summary>
public enum EventRoute
{
    /// <summary>"Mesa" (03 §3.6): sem dado privado, projetado uma vez para <see cref="FrameRecipient.Group"/>.</summary>
    Table,

    /// <summary>
    /// "Individual": projetado por destinatário. Um frame <see cref="FrameRecipient.Player"/> por assento sentado
    /// (humano ou bot) e um frame público para <see cref="FrameRecipient.GroupExcept"/> (quem está no grupo sem
    /// estar sentado), de modo que todo destinatário recebe a versão (03 §3.2).
    /// </summary>
    PerSeat,

    /// <summary>
    /// "Mesa + individual" (03 §3.6 <c>PlayerRemoved</c>): o mesmo payload público vai para o grupo sem o sujeito
    /// (<see cref="FrameRecipient.GroupExcept"/>) e para o sujeito por <see cref="FrameRecipient.Player"/>, que
    /// recebe mesmo que já tenha sido tirado do grupo — e uma vez só.
    /// </summary>
    TableAndSubject,
}

/// <param name="Route">Decisão estática de destinatário.</param>
/// <param name="WireType">`type` do envelope (<see cref="EventTypes"/>) para o dono ou para todos.</param>
/// <param name="OthersWireType">
/// Em <see cref="EventRoute.PerSeat"/>, o `type` para quem não é o dono, quando o contrato não tem forma pública
/// do evento (ex.: <c>RebuyOffer</c> só existe para o dono; os outros recebem <c>SeatChanged</c>).
/// </param>
public sealed record EventRouteInfo(EventRoute Route, string WireType, string? OthersWireType = null);

/// <summary>
/// Tabela estática <c>DomainEvent</c> → destinatários e `type` do contrato (03 §3.6, 04 A2.2 item 4). Coberta por
/// teste: todo tipo concreto de <see cref="DomainEvent"/> do engine precisa estar aqui.
/// <para>
/// <b>Nenhum evento deixa de ser enviado.</b> O <c>stateVersion</c> sobe 1 por evento de domínio e todo destinatário
/// recebe todas as versões (03 §3.2), então pular um evento abriria um buraco de versão e forçaria um
/// <c>Resync</c>. Eventos internos sem forma própria no contrato (<see cref="AutoActionTaken"/>,
/// <see cref="PlayerForfeited"/>) e os de assento (<see cref="PlayerSeated"/>, <see cref="SeatStatusChanged"/>,
/// <see cref="SeatFreed"/>, <see cref="PlayerRebought"/>, <see cref="HandCleared"/>) saem como <c>SeatChanged</c> com o estado público do
/// assento — payload existente, idempotente e sem dado oculto.
/// </para>
/// </summary>
public static class EventRouting
{
    public static FrozenDictionary<Type, EventRouteInfo> Routes { get; } = new Dictionary<Type, EventRouteInfo>
    {
        // Mão (Engine/Events)
        [typeof(HandStarted)] = new(EventRoute.Table, EventTypes.HandStarted),
        [typeof(AntesPosted)] = new(EventRoute.Table, EventTypes.AntesPosted),
        [typeof(LimitRolled)] = new(EventRoute.Table, EventTypes.LimitRolled),
        [typeof(CardsDealt)] = new(EventRoute.PerSeat, EventTypes.CardsDealt),
        [typeof(RevealPhaseStarted)] = new(EventRoute.Table, EventTypes.RevealPhaseStarted),
        [typeof(PlayerReady)] = new(EventRoute.Table, EventTypes.PlayerReady),
        [typeof(CardsRevealed)] = new(EventRoute.PerSeat, EventTypes.CardsRevealed),
        [typeof(TurnStarted)] = new(EventRoute.PerSeat, EventTypes.TurnStarted),
        [typeof(BetPlaced)] = new(EventRoute.Table, EventTypes.BetPlaced),
        [typeof(BettingRoundEnded)] = new(EventRoute.Table, EventTypes.BettingRoundEnded),
        [typeof(PlayerHit)] = new(EventRoute.Table, EventTypes.PlayerHit),
        [typeof(PlayerStayed)] = new(EventRoute.Table, EventTypes.PlayerStayed),
        [typeof(HitPhaseEnded)] = new(EventRoute.Table, EventTypes.HitPhaseEnded),
        [typeof(AutoActionTaken)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(PlayerForfeited)] = new(EventRoute.Table, EventTypes.SeatChanged),

        // Mesa (Engine/Table)
        [typeof(PlayerSeated)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(SeatStatusChanged)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(SeatFreed)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(PlayerRebought)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(AfkStrikeChanged)] = new(EventRoute.Table, EventTypes.AfkStrike),
        [typeof(PlayerRemoved)] = new(EventRoute.TableAndSubject, EventTypes.PlayerRemoved),
        [typeof(RebuyOffered)] = new(EventRoute.PerSeat, EventTypes.RebuyOffer, OthersWireType: EventTypes.SeatChanged),
        [typeof(ShowdownRevealed)] = new(EventRoute.Table, EventTypes.ShowdownRevealed),
        [typeof(PotsAwarded)] = new(EventRoute.Table, EventTypes.PotsAwarded),
        [typeof(HandCleared)] = new(EventRoute.Table, EventTypes.SeatChanged),
        [typeof(HandEnded)] = new(EventRoute.Table, EventTypes.HandEnded),
    }.ToFrozenDictionary();

    /// <summary>Rota do evento; lança se o tipo não está na tabela (bug: evento novo sem decisão de visibilidade).</summary>
    public static EventRouteInfo For(DomainEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        return Routes.TryGetValue(evt.GetType(), out var route)
            ? route
            : throw new InvalidOperationException($"Evento {evt.GetType().Name} sem rota em EventRouting (04 A2.2).");
    }
}
