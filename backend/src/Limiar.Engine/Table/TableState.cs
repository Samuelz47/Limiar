using System.Collections.Immutable;
using Limiar.Engine.Hand;

namespace Limiar.Engine.Table;

/// <summary>Fase da mesa (03 §2.1). As fases internas da mão ficam em <see cref="HandState.Phase"/>.</summary>
public enum TablePhase
{
    /// <summary>Sem mão em curso. Uma mão começa com <see cref="StartHand"/> quando há ≥ 4 prontos.</summary>
    WaitingForPlayers,

    /// <summary>Mão em curso, numa fase de decisão (<c>ChoosingReveal</c>, <c>Betting</c> ou <c>HitOrStay</c>).</summary>
    InHand,

    /// <summary>
    /// Mão liquidada (Showdown e Payout já aplicados aos stacks). A mesa espera o <see cref="HandCleanup"/>
    /// em <see cref="TableState.NextHandAtMs"/> (animações de 03 §2.2).
    /// </summary>
    HandComplete,
}

/// <summary>
/// Estado completo e imutável da mesa (03 §2.3 <c>TableState</c>, sem id e tier: são do servidor).
/// <c>Seats[i]</c> é <c>null</c> para assento vazio. <c>ButtonSeat</c> é <c>null</c> antes da 1ª mão.
/// <c>LastTurnId</c> continua entre mãos, então um <c>TurnTimeout</c> de mão anterior nunca casa (AFK-05).
/// </summary>
public sealed record TableState(
    TableConfig Config,
    TablePhase Phase,
    ImmutableArray<SeatState?> Seats,
    int? ButtonSeat,
    long HandNumber,
    long LastTurnId,
    HandState? Hand,
    long NextHandAtMs)
{
    /// <summary>Mesa vazia, aguardando jogadores.</summary>
    public static TableState Create(TableConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        return new TableState(config, TablePhase.WaitingForPlayers,
            [.. Enumerable.Repeat<SeatState?>(null, HandRules.SeatCount)], null, 0, 0, null, 0);
    }

    public IEnumerable<SeatState> Occupied => Seats.Where(s => s is not null).Select(s => s!);

    /// <summary>Assentos que recebem cartas na próxima mão: <see cref="SeatStatus.Active"/> com stack &gt; 0 (01 §4).</summary>
    public ImmutableArray<int> ReadySeats =>
        [.. Occupied.Where(s => s.Status == SeatStatus.Active && s.Stack > 0).Select(s => s.Seat)];

    /// <summary>Guarda de <c>WaitingForPlayers → Dealing</c> (03 §2.2): ≥ 4 prontos.</summary>
    public bool CanStartHand => Phase == TablePhase.WaitingForPlayers && ReadySeats.Length >= HandRules.MinPlayers;

    /// <summary>O assento recebeu cartas na mão atual (em curso ou já liquidada).</summary>
    public bool InHand(int seat) => Hand is not null && Hand.Players.ContainsKey(seat);

    /// <summary>
    /// Σ stacks + Σ potes da mesa (regra de ouro 6, INV-02): durante a mão, o stack de quem participa
    /// vem da mão (<see cref="HandState.TotalChips"/>); fora dela, dos assentos.
    /// </summary>
    public long ChipsOnTable =>
        Phase == TablePhase.InHand
            ? Hand!.TotalChips + Occupied.Where(s => !InHand(s.Seat)).Sum(s => s.Stack)
            : Occupied.Sum(s => s.Stack);
}
