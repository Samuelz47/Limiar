using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>Estado publicado da mesa: <see cref="TableState"/> imutável + <c>stateVersion</c> do último evento (03 §3.2).</summary>
public sealed record TableActorState(string TableId, TableState State, long StateVersion);

/// <summary>
/// Lote de eventos de domínio de um comando aplicado. O <c>stateVersion</c> sobe 1 por evento (03 §3.2):
/// o evento <c>Events[i]</c> tem versão <c>FirstVersion + i</c>. <c>State</c> já é o estado depois do lote.
/// Contém informação oculta (cartas fechadas): só o Projector (M2-T4) decide o que sai para cada destinatário.
/// </summary>
public sealed record TableUpdate(
    string TableId, long FirstVersion, long ServerTimeMs, TableState State, ImmutableArray<DomainEvent> Events)
{
    public long LastVersion => FirstVersion + Events.Length - 1;
}

/// <summary>
/// Saída de eventos da mesa (Projector/hub em M2-T4, persistência em M4). Chamado na thread da mesa, na
/// ordem dos <c>stateVersion</c>: a implementação não pode bloquear nem lançar.
/// </summary>
public interface ITableEventSink
{
    void Publish(TableUpdate update);
}

/// <summary>Descarta os eventos (mesa sem ouvintes).</summary>
public sealed class NullTableEventSink : ITableEventSink
{
    public static readonly NullTableEventSink Instance = new();
    public void Publish(TableUpdate update) { }
}
