using System.Collections.Immutable;
using Limiar.Engine.Betting;
using Limiar.Engine.Cards;
using Limiar.Engine.Pots;
using Limiar.Engine.Table;

namespace Limiar.Engine.Hand;

/// <summary>
/// Estado de um assento dentro da mão (03 §2.3). Imutável.
/// <c>ChosenSlot</c> é a escolha pendente durante <see cref="HandPhase.ChoosingReveal"/>;
/// <c>RevealedSlot</c> só é preenchido na revelação simultânea.
/// </summary>
public sealed record PlayerHand(
    int Seat,
    long Stack,
    ImmutableArray<Card> Initial,
    int? ChosenSlot,
    int? RevealedSlot,
    bool RevealAuto,
    ImmutableArray<Card> Hits,
    bool Folded,
    bool Stayed,
    bool AllIn,
    long HandContrib,
    long RoundContrib)
{
    /// <summary>Situação pública do assento na mão (03 §3.5 <c>status</c>), na ordem desistiu → all-in → parou → ativo.</summary>
    public PlayerStatus Status =>
        Folded ? PlayerStatus.Folded : AllIn ? PlayerStatus.AllIn : Stayed ? PlayerStatus.Stayed : PlayerStatus.Active;
}

/// <summary>Situação de um assento dentro da mão. Só depende de ações e fichas, nunca de cartas.</summary>
public enum PlayerStatus
{
    Active,
    Stayed,
    AllIn,
    Folded,
}

/// <summary>Fichas e situação de um assento logo depois de um evento (P-28): valores finais, para o cliente só copiar.</summary>
public readonly record struct SeatChips(int Seat, long Stack, long HandContrib, PlayerStatus Status)
{
    public static SeatChips Of(PlayerHand p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return new SeatChips(p.Seat, p.Stack, p.HandContrib, p.Status);
    }
}

/// <summary>
/// Estado completo e imutável de uma mão (03 §2.3). <c>Deck</c> é o restante (índice 0 = topo).
/// <c>ActionOrder</c> começa no primeiro a agir e segue no sentido horário (01 §4).
/// <c>Betting</c> só existe durante <see cref="HandPhase.Betting"/>; <c>Pots</c> é o resultado do
/// último <c>BuildPots</c> (fim de cada rodada de apostas, 01 §10).
/// </summary>
public sealed record HandState(
    Guid HandId,
    long HandNumber,
    long Ante,
    int ButtonSeat,
    int Limit,
    ImmutableArray<Card> Deck,
    ImmutableArray<int> ActionOrder,
    ImmutableDictionary<int, PlayerHand> Players,
    HandPhase Phase,
    int? BettingRound,
    int? ToActSeat,
    long TurnId,
    long TurnDeadlineMs)
{
    /// <summary>Rodada de apostas em curso (M1-T4); <c>null</c> fora de <see cref="HandPhase.Betting"/>.</summary>
    public BettingState? Betting { get; init; }

    /// <summary>Potes do último fim de rodada de apostas, já sem a aposta não paga. Vazio antes da 1ª rodada.</summary>
    public ImmutableArray<Pot> Pots { get; init; } = [];

    /// <summary>
    /// Resumo por participante, congelado na liquidação (D-305): recompra e saída posteriores não o alteram. Vazio antes dela.
    /// </summary>
    public ImmutableArray<SeatResult> Results { get; init; } = [];

    public int FirstToActSeat => ActionOrder[0];

    /// <summary>Jogadores na ordem de ação.</summary>
    public IEnumerable<PlayerHand> PlayersInOrder => ActionOrder.Select(s => Players[s]);

    /// <summary>Σ stacks + Σ contribuições da mão (base do invariante de conservação, regra de ouro 6).</summary>
    public long TotalChips => Players.Values.Sum(p => p.Stack + p.HandContrib);
}
