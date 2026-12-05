using Limiar.Server.Tables;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Projections;

/// <summary>
/// Saída de eventos da mesa para os clientes (D-023): projeta cada <see cref="TableUpdate"/> com o
/// <see cref="Projector"/> e entrega os frames ao <see cref="IFrameDispatcher"/>. Roda na thread da mesa, então
/// <b>nunca lança</b>: erro do projector ou do dispatcher vira log de erro e o lote é descartado (os clientes veem
/// o buraco de <c>stateVersion</c> e chamam <c>Resync</c>, 03 §3.2); a mesa segue jogando. O log nunca contém
/// payload nem evento (cartas fechadas, 04 A2.3): só mesa, versões e a exceção (cujas mensagens, no projector, não
/// carregam valores de carta).
/// </summary>
public sealed class ProjectingEventSink : ITableEventSink
{
    private readonly Projector _projector;
    private readonly IFrameDispatcher _dispatcher;
    private readonly ILogger _log;

    public ProjectingEventSink(Projector projector, IFrameDispatcher dispatcher, ILogger<ProjectingEventSink>? logger = null)
    {
        _projector = projector ?? throw new ArgumentNullException(nameof(projector));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = logger ?? (ILogger)NullLogger.Instance;
    }

    public void Publish(TableUpdate update)
    {
        if (update is null || update.Events.IsEmpty)
            return;

        IReadOnlyList<OutboundFrame> frames;
        try
        {
            frames = _projector.Project(update);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Mesa {TableId}: falha ao projetar as versões {First}..{Last}; lote descartado",
                update.TableId, update.FirstVersion, update.LastVersion);
            return;
        }

        try
        {
            _dispatcher.Dispatch(update.TableId, frames);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Mesa {TableId}: o dispatcher lançou nas versões {First}..{Last}",
                update.TableId, update.FirstVersion, update.LastVersion);
        }
    }
}
