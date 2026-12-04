using System.Collections.Immutable;
using Limiar.Engine.Hand;

namespace Limiar.Engine.Projection;

/// <summary>
/// Um assento da mão como o observador o enxerga. Só carrega informação pública ou do próprio
/// observador (04 A2.1). <c>total</c>, <c>busted</c> e <c>rank</c> não existem aqui: dependem de
/// cartas fechadas e só saem no <c>ShowdownRevealed</c> (04 A2.3).
/// </summary>
/// <param name="HasChosenReveal">Já escolheu a carta a mostrar? Público (<c>PlayerReady</c>), sem dizer qual.</param>
/// <param name="ChosenSlot">Escolha pendente durante <see cref="HandPhase.ChoosingReveal"/>. Só para o dono; <c>null</c> para os outros.</param>
/// <param name="RevealAuto">A carta mostrada foi escolhida pelo servidor no timeout. Público após a revelação.</param>
/// <param name="Cards">
/// Dono: as 3 iniciais na ordem dos slots, depois as compradas. Outros: as fechadas (não mostradas)
/// primeiro, depois a mostrada, depois as compradas — a posição não revela o slot escolhido.
/// </param>
public sealed record PlayerView(
    int Seat,
    bool IsYou,
    long Stack,
    long HandContrib,
    long RoundContrib,
    bool Folded,
    bool AllIn,
    bool Stayed,
    bool HasChosenReveal,
    int? ChosenSlot,
    bool RevealAuto,
    ImmutableArray<SeatCard> Cards)
{
    public int CardCount => Cards.Length;
}

/// <summary>
/// Projeção pura de uma <see cref="HandState"/> para um assento (03 §6 <c>Projection/</c>): é o que
/// um humano naquele assento pode saber. Base do <c>BotContext</c> (01 §9.1, BOT-04) e do
/// <c>Projector</c>/<c>TableSnapshot</c> do servidor (M2-T4). Nunca contém o baralho (só
/// <see cref="DeckCount"/>) nem valor de carta fechada de outro assento (regra de ouro 3).
/// </summary>
/// <param name="ViewerSeat">Assento do observador; <c>null</c> = visão pública (nenhuma carta fechada).</param>
/// <param name="Players">Assentos da mão na ordem de ação.</param>
public sealed record SeatView(
    Guid HandId,
    long HandNumber,
    int? ViewerSeat,
    HandPhase Phase,
    int? BettingRound,
    long Ante,
    int ButtonSeat,
    int FirstToActSeat,
    int Limit,
    int DeckCount,
    ImmutableArray<int> ActionOrder,
    ImmutableArray<PlayerView> Players,
    int? ToActSeat,
    long TurnId,
    long TurnDeadlineMs)
{
    /// <summary>O próprio observador, se ele participa da mão.</summary>
    public PlayerView? You => Players.FirstOrDefault(p => p.IsYou);

    /// <summary>Assento <paramref name="seat"/> da mão, ou <c>null</c> se ele não participa.</summary>
    public PlayerView? Player(int seat) => Players.FirstOrDefault(p => p.Seat == seat);

    public bool IsYourTurn => ViewerSeat is { } v && ToActSeat == v;
}
