using Limiar.Engine.Hand;

namespace Limiar.Engine.Table;

/// <summary>Comando aplicado à mesa por <see cref="TableEngine.Apply"/>.</summary>
public abstract record TableCommand;

/// <summary>
/// Sentar com buy-in (01 §8, 02 §2). O servidor já reservou o assento e debitou a carteira. Com a mão em
/// andamento, o jogador fica <see cref="SeatStatus.Waiting"/> até a próxima (CASH-03).
/// </summary>
public sealed record SitDown(int Seat, string PlayerId, long BuyIn, bool IsBot = false) : TableCommand;

/// <summary>Sair da mesa (01 §8). Durante a mão: fold imediato, cash-out e assento livre no cleanup (CASH-01).</summary>
public sealed record LeaveTable(int Seat) : TableCommand;

/// <summary>
/// Agenda ou cancela a saída ao fim da mão <paramref name="HandId"/> (D-305, 01 §8). Só muda a marca privada do assento, sem
/// evento: quem aplica é a fila da mesa no servidor, não o <see cref="TableEngine"/>.
/// </summary>
public sealed record SetLeaveAfterHand(int Seat, Guid HandId, bool Enabled) : TableCommand;

/// <summary>
/// Sair no intervalo da mão já liquidada <paramref name="HandId"/> (D-305, 01 §8). A mesa confere mão e fase e então aplica um
/// <see cref="LeaveTable"/>; nunca vira desistência. Não é aplicado direto pelo <see cref="TableEngine"/>.
/// </summary>
public sealed record LeaveSettledHand(int Seat, Guid HandId) : TableCommand;

/// <summary>Recompra/top-up (01 §8, 03 §3.3): só fora da mão; stack final ≤ buy-in máximo (CASH-02).</summary>
public sealed record Rebuy(int Seat, long Amount) : TableCommand;

/// <summary>
/// Fim da janela de <c>RebuyOffer</c> (CASH-04), agendado pelo servidor. Só vale se o assento ainda está
/// <see cref="SeatStatus.SittingOut"/> e o prazo passou (<c>EngineContext.NowMs ≥ RebuyDeadlineMs</c>).
/// </summary>
public sealed record RebuyTimeout(int Seat) : TableCommand;

/// <summary>
/// <c>WaitingForPlayers → Dealing</c> (03 §2.2): avança o botão e chama <see cref="HandEngine.Start"/>.
/// <c>HandId</c> é gerado pelo servidor.
/// </summary>
public sealed record StartHand(Guid HandId) : TableCommand;

/// <summary>
/// Intenção ou timeout da mão em curso (<c>ChooseReveal</c>, <c>PlaceBet</c>, <c>HitOrStay</c>,
/// <c>TurnTimeout</c>). <see cref="Forfeit"/> é recusado: só a própria mesa o emite.
/// </summary>
public sealed record PlayHand(EngineCommand Command) : TableCommand;

/// <summary>
/// <c>HandCleanup</c> (03 §2.2): libera assentos de quem saiu, promove quem esperava e oferece recompra
/// a quem zerou. Agendado pelo servidor para <see cref="TableState.NextHandAtMs"/>.
/// </summary>
public sealed record HandCleanup : TableCommand;
