using Limiar.Contracts;

namespace Limiar.Server.Hubs;

/// <summary>Parâmetros do <see cref="TableHub"/> (03 §3.1 e §3.3). Seção de configuração <c>Hub</c>.</summary>
public sealed class LimiarHubOptions
{
    public const string Section = "Hub";

    /// <summary><c>pv</c> mínimo aceito; abaixo disso → <c>ClientOutdated</c> e fechamento (03 §3.1).</summary>
    public int MinProtocolVersion { get; set; } = ProtocolInfo.ProtocolVersion;

    /// <summary>Janela de idempotência de <c>commandId</c> (03 §3.3: 60 s).</summary>
    public TimeSpan IdempotencyWindow { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Comandos por segundo por conexão (03 §3.3: 10).</summary>
    public int CommandsPerSecond { get; set; } = 10;

    /// <summary>Excessos tolerados na <see cref="ExcessWindow"/>; o N-ésimo fecha a conexão (03 §3.3: 3).</summary>
    public int ExcessesBeforeDisconnect { get; set; } = 3;

    /// <summary>Janela de contagem dos excessos (03 §3.3: 60 s).</summary>
    public TimeSpan ExcessWindow { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Tamanho máximo de uma mensagem recebida. Comandos têm poucas centenas de bytes.</summary>
    public long MaximumReceiveMessageSize { get; set; } = 4 * 1024;

    // ---- P-03 / P-08 (D-136): por usuário e por IP, valem entre conexões e não zeram na reconexão. ----

    /// <summary>
    /// Comandos por segundo do usuário, somadas as conexões. Igual ao da conexão: reconectar não rende mais comandos.
    /// </summary>
    public int UserCommandsPerSecond { get; set; } = 10;

    /// <summary>
    /// Comandos do usuário de uma vez. O dobro do limite da conexão: uma conexão sozinha (≤ 10 em qualquer 1 s) nunca chega
    /// aqui, e sobra para a rajada de <c>SyncClock</c> e o reenvio de quem acabou de reconectar.
    /// </summary>
    public int UserCommandBurst { get; set; } = 20;

    /// <summary><c>Rebuy</c> por segundo do usuário (SEC-T8-04): cada um custa idas à carteira e à mesa no laço do Matchmaker.</summary>
    public int RebuysPerSecond { get; set; } = 1;

    /// <summary><c>Rebuy</c> por minuto do usuário: 10 seguidos e depois 1 a cada 6 s. Uma mão dura mais que isso.</summary>
    public int RebuysPerMinute { get; set; } = 10;

    /// <summary>
    /// Conexões por minuto do usuário: 20 seguidas e depois 1 a cada 3 s. O backoff do app (0, 1, 2, 5, 10, 10… s) faz ≤ 9
    /// tentativas no 1º minuto, e a recusa (<c>429</c>) o mantém no backoff, então ele volta sozinho.
    /// </summary>
    public int ConnectsPerMinutePerUser { get; set; } = 20;

    /// <summary>
    /// Conexões por minuto de um IP (IPv6: /64): 600 seguidas e depois 10 por segundo. Folgado de propósito: operadora móvel
    /// (CGNAT) e Wi-Fi compartilhado põem muitos jogadores no mesmo IP, e um reinício da api os reconecta todos de uma vez.
    /// </summary>
    public int ConnectsPerMinutePerIp { get; set; } = 600;

    /// <summary>Chaves (usuários ou IPs) guardadas por limitador: 20 × a meta de 1.000 conexões (03 §7), ≈ 3 MB cada.</summary>
    public int LimiterMaxKeys { get; set; } = 20_000;

    /// <summary>Entradas do cache de idempotência por usuário. Uma pessoa jogando gera poucas dezenas por minuto.</summary>
    public int IdempotencyMaxPerUser { get; set; } = 300;

    /// <summary>
    /// Área comum do cache de idempotência: 1.000 jogadores a 50 comandos por minuto. Cheia, valem só as reservas.
    /// </summary>
    public int IdempotencyMaxTotal { get; set; } = 50_000;

    /// <summary>
    /// Entradas que cada usuário ainda pode guardar com a área comum cheia (SEC-R176-01): poucas contas insistentes não travam
    /// quem joga, que gera poucas dezenas por minuto.
    /// </summary>
    public int IdempotencyReservedPerUser { get; set; } = 100;

    /// <summary>
    /// Entradas além da área comum, só para as reservas: 1.000 usuários (a meta de conexões, 03 §7) com a reserva inteira. O
    /// cache nunca passa de <see cref="IdempotencyMaxTotal"/> + este valor (150.000 entradas, ≈ 40 MB).
    /// </summary>
    public int IdempotencyReservedTotal { get; set; } = 100_000;

    /// <summary>Pedidos do mesmo jogador na fila da mesa (comando, inscrição, snapshot). A conexão tem no máximo 1 comando em voo.</summary>
    public int TableInboxPerPlayer { get; set; } = 16;

    /// <summary>Pedidos de clientes na fila da mesa: mais que 6 × <see cref="TableInboxPerPlayer"/>, então um jogador não tira a vez dos outros.</summary>
    public int TableInboxPerTable { get; set; } = 128;

    /// <summary>
    /// Mensagens por minuto e por conexão que não chegam a um método do hub (binding inválido, ping; SEC-H40-03); a seguinte
    /// fecha a conexão. O keep-alive do cliente manda 4 por minuto.
    /// </summary>
    public int NonCommandMessagesPerMinute { get; set; } = 30;
}
