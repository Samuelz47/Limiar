using System.Collections.Immutable;
using Limiar.Engine.Cards;

namespace Limiar.Engine.Events;

/// <summary>Início da mão (03 §3.6 <c>HandStarted</c>). Público.</summary>
public sealed record HandStarted(
    Guid HandId, long HandNumber, int ButtonSeat, int FirstToActSeat, long Ante,
    ImmutableArray<int> Participants, int DeckCount) : DomainEvent;

/// <summary>Ante pago por um assento. <c>AllIn</c> quando o stack acabou no ante (01 §5 passo 1).</summary>
/// <param name="Stack">Stack depois do ante (P-28).</param>
public readonly record struct AntePost(int Seat, long Amount, bool AllIn, long Stack);

/// <summary>Antes debitados, na ordem de ação. Público.</summary>
public sealed record AntesPosted(ImmutableArray<AntePost> Posted) : DomainEvent;

/// <summary>Limite sorteado e revelado a todos (01 §3). Público.</summary>
public sealed record LimitRolled(int Limit) : DomainEvent;

/// <summary>3 cartas fechadas de um assento, na ordem em que foram recebidas (slot 0, 1, 2).</summary>
public readonly record struct DealtHand(int Seat, ImmutableArray<Card> Cards);

/// <summary>
/// Distribuição (01 §5 passo 3). <b>Contém cartas fechadas</b>: cada <see cref="DealtHand"/> só vai
/// para o dono; os demais recebem apenas <c>DeckCount</c>.
/// </summary>
public sealed record CardsDealt(ImmutableArray<DealtHand> Hands, int DeckCount) : DomainEvent, IContainsHiddenInfo;

/// <summary>Abertura da janela de escolha (01 §5.1). <c>TurnId</c> identifica a janela para o timeout. Público.</summary>
public sealed record RevealPhaseStarted(long TurnId, long DeadlineMs) : DomainEvent;

/// <summary>O assento já escolheu (pela primeira vez). Público: <b>não</b> diz qual carta.</summary>
public sealed record PlayerReady(int Seat) : DomainEvent;

/// <summary>Carta revelada. <c>Value</c> é público; <c>Slot</c> só vai para o dono (03 §3.6).</summary>
public readonly record struct Reveal(int Seat, int Slot, Card Card, bool Auto);

/// <summary>Revelação simultânea (01 §5.1), na ordem de ação. <c>Slot</c> de cada item é oculto para os outros.</summary>
public sealed record CardsRevealed(ImmutableArray<Reveal> Reveals) : DomainEvent, IContainsHiddenInfo;

/// <summary>
/// O servidor aplicou uma ação automática por estouro de tempo (01 §7). A mesa converte em
/// <c>afkStrikes + 1</c>; o contador atravessa mãos e não é estado da mão.
/// </summary>
public sealed record AutoActionTaken(int Seat, string Reason) : DomainEvent;

/// <summary>
/// O assento saiu da mão por <c>Forfeit</c> (01 §8, D-008). <c>FoldedNow</c> = ainda não tinha desistido
/// (este comando deu o fold). <c>StackRemoved</c> é o stack que saiu da mão para o cash-out. Público.
/// </summary>
public sealed record PlayerForfeited(int Seat, bool FoldedNow, long StackRemoved) : DomainEvent;
