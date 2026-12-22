using Microsoft.AspNetCore.SignalR;

namespace Limiar.Server.Hubs;

/// <summary>
/// Log das exceções <b>inesperadas</b> do hub (SEC-H40-01). O SignalR grava toda exceção de método do hub em Error,
/// com pilha, na categoria <see cref="DispatcherCategory"/>, inclusive a <see cref="HubException"/> que o
/// <see cref="TableHub"/> lança de propósito para comando inválido. Esse volume é do cliente (até 10/s por conexão sem
/// cair no rate limit), então o <c>appsettings.json</c> põe aquela categoria em <c>Critical</c> e este filtro devolve
/// o que é erro de verdade a uma categoria <c>Limiar.*</c>:
/// <list type="bullet">
/// <item><see cref="HubException"/>: recusa esperada (comando inválido, sessão substituída) → sem log aqui; o hub já
/// grava o 4105/4106 em Debug.</item>
/// <item>Qualquer outra exceção (bug, gateway quebrado) → 1 Error (4107) com o nome do método e a exceção; nunca os
/// argumentos da invocação (payload do cliente). A exceção segue para o SignalR, que responde com erro genérico.</item>
/// <item>Exceção em <c>OnConnectedAsync</c>/<c>OnDisconnectedAsync</c> → 1 Error (4108). Aqui o motivo é outro: essas exceções
/// <b>não</b> passam pela categoria silenciada. O <c>HubConnectionHandler</c> do SignalR já as grava em Error
/// (<c>ErrorDispatchingHubEvent</c>), então saem 2 linhas; o 4108 só acrescenta uma na categoria <c>Limiar.*</c>, para o
/// alerta. Não silenciar a do SignalR (SEC-H46-01).</item>
/// </list>
/// Registrado no <see cref="HubOptions"/> <b>global</b> (o <c>HubOptions&lt;TableHub&gt;</c> sem
/// <c>UserHasSetValues</c> é ignorado pelo SignalR: SEC-H40-02).
/// </summary>
internal sealed class HubExceptionLogFilter(ILogger<HubExceptionLogFilter> logger) : IHubFilter
{
    /// <summary>Categoria do log do SignalR silenciada no <c>appsettings.json</c>.</summary>
    public const string DispatcherCategory = "Microsoft.AspNetCore.SignalR.Internal.DefaultHubDispatcher";

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(invocationContext);
        }
        catch (Exception ex) when (ex is not HubException && Log(invocationContext.HubMethodName, ex))
        {
            throw; // inalcançável: Log devolve false (o filtro de exceção só grava, sem desempilhar)
        }
    }

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex) when (ex is not HubException && LogLifetime(nameof(OnConnectedAsync), ex))
        {
            throw;
        }
    }

    public async Task OnDisconnectedAsync(
        HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        try
        {
            await next(context, exception);
        }
        catch (Exception ex) when (LogLifetime(nameof(OnDisconnectedAsync), ex))
        {
            throw;
        }
    }

    private bool Log(string method, Exception ex)
    {
        HubLog.UnexpectedHubMethodError(logger, method, ex.GetType().Name, ex);
        return false;
    }

    private bool LogLifetime(string hook, Exception ex)
    {
        HubLog.UnexpectedHubLifetimeError(logger, hook, ex.GetType().Name, ex);
        return false;
    }
}
