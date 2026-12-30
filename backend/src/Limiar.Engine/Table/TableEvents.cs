using System.Collections.Immutable;
using Limiar.Engine.Cards;
using Limiar.Engine.Events;
using Limiar.Engine.Pots;

namespace Limiar.Engine.Table;

/// <summary>Jogador sentou (03 §3.6 <c>SeatChanged</c>). Público.</summary>
public sealed record PlayerSeated(int Seat, string PlayerId, bool IsBot, long Stack, SeatStatus Status) : DomainEvent;

/// <summary>Mudança de status do assento (cleanup, recompra). Público.</summary>
public sealed record SeatStatusChanged(int Seat, SeatStatus Status) : DomainEvent;

/// <summary>Contador de estouros de tempo mudou (03 §3.6 <c>AfkStrike</c>); 0 = zerado por ação voluntária. Público.</summary>
public sealed record AfkStrikeChanged(int Seat, int Strikes) : DomainEvent;

/// <summary>Motivo de saída da mesa (03 §3.6 <c>PlayerRemoved.reason</c>).</summary>
public enum RemovalReason
{
    Afk,
    Left,
    Broke,
}

/// <summary>
/// Jogador saiu da mesa (03 §3.6 <c>PlayerRemoved</c>). <c>CashOut</c> é o que volta para a carteira
/// (<c>table_cashout</c>, regra de ouro 5); o servidor lança no ledger. Público.
/// </summary>
public sealed record PlayerRemoved(int Seat, string PlayerId, RemovalReason Reason, long CashOut) : DomainEvent;

/// <summary>Assento ficou vazio (03 §3.6 <c>SeatChanged</c> com <c>status: empty</c>). Público.</summary>
public sealed record SeatFreed(int Seat) : DomainEvent;

/// <summary>Oferta de recompra para quem zerou (03 §3.6 <c>RebuyOffer</c>; o servidor acrescenta o saldo da carteira). Individual.</summary>
public sealed record RebuyOffered(int Seat, long DeadlineMs, long Min, long Max) : DomainEvent;

/// <summary>Recompra/top-up aplicada (01 §8). Público.</summary>
public sealed record PlayerRebought(int Seat, long Amount, long Stack) : DomainEvent;

/// <summary>Mão de um não desistente no showdown (03 §3.6 <c>ShowdownRevealed.hands</c>). <c>Rank</c> 1 = melhor; empate = mesmo rank.</summary>
public sealed record ShowdownHand(
    int Seat, ImmutableArray<Card> Initial, int RevealedSlot, ImmutableArray<Card> Hits,
    int Total, bool Busted, int CardCount, int Rank);

/// <summary>
/// Showdown (01 §5.4, §6): cartas fechadas dos não desistentes, na ordem de ação. Público a partir deste
/// ponto; nunca inclui desistentes (PROJ-04) e não existe em vitória por W.O. (PROJ-03).
/// </summary>
public sealed record ShowdownRevealed(int Limit, ImmutableArray<ShowdownHand> Hands) : DomainEvent;

/// <summary>
/// Pagamento (03 §3.6 <c>PotsAwarded</c>). <c>Stacks</c> = stack final de cada participante, na ordem de
/// ação. <c>ByForfeit</c> = W.O. (sem showdown). Público.
/// </summary>
public sealed record PotsAwarded(bool ByForfeit, ImmutableArray<PotAward> Pots, ImmutableArray<SeatAmount> Stacks) : DomainEvent
{
    /// <summary>Resumo por participante, na ordem de ação (01 §10, D-305); o mesmo de <c>HandState.Results</c>.</summary>
    public ImmutableArray<SeatResult> Results { get; init; } = [];
}

/// <summary>
/// <c>HandCleanup</c> aplicado: a mão <c>HandId</c> saiu da mesa (P-29). Um por cleanup, sempre o 1º evento dele, mesmo que
/// nenhum assento mude. <c>Seat</c> é o botão da mão, só para o evento ter forma no contrato
/// (<c>SeatChanged.handCleared</c>). Público.
/// </summary>
public sealed record HandCleared(Guid HandId, int Seat) : DomainEvent;

/// <summary>Fim da mão (03 §3.6 <c>HandEnded</c>): o <c>HandCleanup</c> acontece em <c>NextHandAtMs</c>. Público.</summary>
public sealed record HandEnded(Guid HandId, long NextHandAtMs) : DomainEvent;
