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
}
