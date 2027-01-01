using Limiar.Bots;
using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>
/// Mensagem da fila de um <see cref="TableActor"/> (03 §1: <c>Channel&lt;TableMessage&gt;</c> com um único
/// leitor). Comandos externos e disparos de timer viram mensagens e são processados um por vez.
/// </summary>
internal abstract record TableMessage
{
    /// <summary>Quem enviou pode desistir (Matchmaker, P-08); <c>null</c>: a mensagem é sempre processada.</summary>
    public TableClaim? Claim { get; init; }

    /// <summary>Dono da vaga no teto de mensagens de clientes (P-03 b); <c>null</c>: mensagem interna, fora do teto.</summary>
    public string? ClientKey { get; init; }
}

/// <summary>Comando vindo de fora da mesa (hub, matchmaker). <c>Profile</c> só para bot sentando.</summary>
internal sealed record CommandMessage(
    TableCommand Command, BotProfile? Profile, TaskCompletionSource<TableResult> Reply) : TableMessage;

/// <summary>O prazo do turno <c>TurnId</c> venceu (agendado por <see cref="TurnScheduler"/>).</summary>
internal sealed record TurnTimeoutDue(long TurnId, long DueAtMs) : TableMessage;

/// <summary>Hora de o bot do assento agir no turno <c>TurnId</c> (atraso de 2–4 s, 01 §9.1).</summary>
internal sealed record BotActDue(int Seat, long TurnId, long DueAtMs) : TableMessage;

/// <summary>Fim das animações de Showdown/Payout da mão <c>HandNumber</c> (03 §2.2): hora do cleanup.</summary>
internal sealed record HandCleanupDue(long HandNumber, long DueAtMs) : TableMessage;

/// <summary>Fim da janela de recompra do assento (01 §8, CASH-04).</summary>
internal sealed record RebuyTimeoutDue(int Seat, long DueAtMs) : TableMessage;

/// <summary>
/// Pedido do Matchmaker (03 §4 passo 5): tirar o bot do assento no próximo <c>HandCleanup</c> (ou já, se a
/// mesa está em <c>WaitingForPlayers</c>) e segurar o início da próxima mão até <see cref="ResumeStartMessage"/>.
/// </summary>
internal sealed record BotSwapMessage(int Seat, TaskCompletionSource<bool> Reply) : TableMessage;

/// <summary>Libera o início automático da mão segurado por uma troca bot → humano.</summary>
internal sealed record ResumeStartMessage(long HoldId) : TableMessage;

/// <summary>Libera a trava inicial própria de mesa privada (03 §3.12.2, SEC-S1-179; sem timer de 3 s).</summary>
internal sealed record ReleaseInitialHoldMessage : TableMessage;

/// <summary>Executa uma leitura na thread da mesa (snapshot consistente com a sequência de eventos).</summary>
internal sealed record InvokeMessage(Action<TableActorState> Action) : TableMessage;

/// <summary>Modo drain (03 §9): a mesa não começa mais mão e tira todos no próximo <c>HandCleanup</c>.</summary>
internal sealed record DrainMessage(TaskCompletionSource<bool> Reply) : TableMessage;
