using Limiar.Bots;
using Limiar.Engine.Rng;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Tables;

/// <summary>
/// Dependências compartilhadas pelos <see cref="TableActor"/>.
/// </summary>
/// <param name="Clock">Relógio do servidor (prazos, timers).</param>
/// <param name="GameRng">RNG do jogo (baralho, limite, botão): <see cref="CryptoRandomSource"/> em produção (regra de ouro 7).</param>
/// <param name="BotDelayRng">Sorteia o atraso dos bots, independente da decisão (04 A2).</param>
/// <param name="BotPolicy">Política stateless dos bots (01 §9), com os parâmetros de <c>bots.json</c>.</param>
/// <param name="BotSecret">Chave do servidor em <c>BotSeed.Compute</c>: sem ela, quem vê o <c>handId</c> preveria os blefes.</param>
/// <param name="Sink">Destino dos eventos de domínio.</param>
/// <param name="Logger">Log da mesa (opcional).</param>
/// <param name="HandIdFactory">Gera o <c>handId</c> de cada mão; padrão <see cref="Guid.NewGuid"/>. Testes injetam ids fixos para reproduzir as decisões dos bots.</param>
public sealed record TableActorServices(
    IClock Clock,
    IRandomSource GameRng,
    IRandomSource BotDelayRng,
    BotPolicy BotPolicy,
    byte[] BotSecret,
    ITableEventSink Sink,
    ILogger? Logger = null,
    Func<Guid>? HandIdFactory = null)
{
    /// <summary>Atraso mínimo de decisão do bot (01 §9.1).</summary>
    public const long BotMinDelayMs = 2_000;

    /// <summary>Atraso máximo de decisão do bot (01 §9.1), inclusivo.</summary>
    public const long BotMaxDelayMs = 4_000;

    /// <summary>Mensagens de um mesmo cliente que podem esperar na fila da mesa (P-03 b).</summary>
    public int ClientInboxPerPlayer { get; init; } = 16;

    /// <summary>Mensagens de clientes, somadas, que podem esperar na fila da mesa (P-03 b): &gt; 6 × a do jogador.</summary>
    public int ClientInboxPerTable { get; init; } = 128;

    internal ILogger Log => Logger ?? NullLogger.Instance;

    internal Guid NewHandId() => HandIdFactory?.Invoke() ?? Guid.NewGuid();

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Clock);
        ArgumentNullException.ThrowIfNull(GameRng);
        ArgumentNullException.ThrowIfNull(BotDelayRng);
        ArgumentNullException.ThrowIfNull(BotPolicy);
        ArgumentNullException.ThrowIfNull(Sink);
        ArgumentOutOfRangeException.ThrowIfLessThan(ClientInboxPerPlayer, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(ClientInboxPerTable, 1);
        if (BotSecret is null || BotSecret.Length < 32)
            throw new ArgumentException("BotSecret precisa de ≥ 32 bytes.", nameof(BotSecret));
    }
}
