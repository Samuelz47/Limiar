using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Protocol;
using Microsoft.Extensions.Options;

namespace Limiar.Server.Hubs;

/// <summary>
/// Protocolo do hub que conta, por conexão, as mensagens que <b>não</b> chegam a um método do <see cref="TableHub"/>
/// (SEC-H40-03): argumento que falha no binding, método inexistente, ping, cancelamento, stream. O rate limit do hub e os
/// <see cref="IHubFilter"/> não as veem. Passou de <see cref="LimiarHubOptions.NonCommandMessagesPerMinute"/> numa janela de
/// 60 s, a conexão é fechada (exceção no parse, o mesmo caminho da mensagem acima de 4 KB: sem ack e sem linha de log em
/// Warning+). Invocação válida passa direto: quem a conta é o hub. O app manda só o ping do keep-alive (poucos por minuto).
/// <para>
/// A conexão é reconhecida pelo <see cref="IInvocationBinder"/>, que o SignalR cria um por conexão; a tabela é fraca, então a
/// contagem some com ela.
/// </para>
/// </summary>
internal sealed class NonCommandMessageGuard(IHubProtocol inner, TimeProvider time, IOptions<LimiarHubOptions> options) : IHubProtocol
{
    private const long WindowMs = 60_000;

    private readonly ConditionalWeakTable<IInvocationBinder, Window> _connections = new();
    private readonly int _max = options.Value.NonCommandMessagesPerMinute;

    public string Name => inner.Name;
    public int Version => inner.Version;
    public TransferFormat TransferFormat => inner.TransferFormat;
    public bool IsVersionSupported(int version) => inner.IsVersionSupported(version);
    public ReadOnlyMemory<byte> GetMessageBytes(HubMessage message) => inner.GetMessageBytes(message);
    public void WriteMessage(HubMessage message, IBufferWriter<byte> output) => inner.WriteMessage(message, output);

    public bool TryParseMessage(ref ReadOnlySequence<byte> input, IInvocationBinder binder, [NotNullWhen(true)] out HubMessage? message)
    {
        if (!inner.TryParseMessage(ref input, binder, out message)) return false;
        if (message is not InvocationMessage && !_connections.GetOrCreateValue(binder).TryCount(time.GetUtcNow().ToUnixTimeMilliseconds(), _max))
            throw new InvalidDataException("Mensagens fora do contrato demais nesta conexão.");
        return true;
    }

    /// <summary>Janela fixa de uma conexão. Só o leitor da conexão a toca (o SignalR lê uma mensagem por vez).</summary>
    private sealed class Window
    {
        private long _startMs = long.MinValue;
        private int _count;

        public bool TryCount(long nowMs, int max)
        {
            if (_startMs == long.MinValue || nowMs - _startMs >= WindowMs) (_startMs, _count) = (nowMs, 0);
            return ++_count <= max;
        }
    }
}
