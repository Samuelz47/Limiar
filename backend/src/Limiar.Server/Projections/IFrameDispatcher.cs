namespace Limiar.Server.Projections;

/// <summary>
/// Porta de saída dos frames projetados (D-023: dono M2-T4; a implementação sobre SignalR é da M2-T6). É chamada
/// pelo <see cref="ProjectingEventSink"/> <b>na thread da mesa</b>, uma vez por lote de eventos e na ordem dos
/// <c>stateVersion</c>; os frames de cada chamada já estão em ordem de versão.
/// <para>Contrato da implementação:</para>
/// <list type="bullet">
/// <item><b>Não pode bloquear</b> (no máximo enfileirar; o envio real é assíncrono e fora da thread da mesa).</item>
/// <item><b>Não pode lançar</b>: falha de entrega de uma conexão não afeta as outras nem a mesa (o cliente se
/// recupera por <c>Resync</c> ao ver um buraco de versão, 03 §3.2).</item>
/// <item>Preservar a ordem dos frames por conexão.</item>
/// <item>Respeitar a semântica de <see cref="FrameRecipient"/> para que cada conexão receba uma única versão de
/// cada <c>stateVersion</c>. Frames para jogadores sem conexão (bots, desconectados) são descartados.</item>
/// <item>Enviar <see cref="OutboundFrame.Envelope"/> sem reserializar com outras opções (o JSON já é o do fio).</item>
/// </list>
/// </summary>
public interface IFrameDispatcher
{
    void Dispatch(string tableId, IReadOnlyList<OutboundFrame> frames);
}
