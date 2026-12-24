using System.Collections.Concurrent;

namespace Limiar.Server.Wallet;

/// <summary>
/// Último saldo conhecido de cada conta, em memória e só para exibição (P-119, SEC-M4L2-05 c). O banco ordena as
/// movimentações de uma carteira, mas as respostas chegam aqui em qualquer ordem: sem cuidado, o resultado de uma
/// compra que demorou a voltar cobriria o de um buy-in gravado depois dela.
/// <para>
/// Quem mexe no saldo tira uma marca com <see cref="Begin"/> <b>antes</b> de ir ao banco. O valor só entra direto se
/// nenhum outro entrou na conta depois da marca. Se entrou, as duas operações se cruzaram e não dá para saber qual saldo
/// é o mais novo: o valor é descartado e o saldo é relido em segundo plano, até uma leitura que não se cruzou com nada.
/// </para>
/// </summary>
internal sealed class BalanceCache(Func<Guid, Task<long>> read)
{
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
    private readonly Lock _writes = new();
    private long _clock;

    /// <summary>Marca do início de uma operação ou leitura; tirar antes de ir ao banco.</summary>
    public long Begin() => Interlocked.Increment(ref _clock);

    public bool TryGet(Guid account, out long balance)
    {
        var known = _entries.TryGetValue(account, out var e);
        balance = known ? e!.Balance : 0;
        return known;
    }

    public void Forget(Guid account)
    {
        lock (_writes) _entries.TryRemove(account, out _);
    }

    /// <summary>
    /// Saldo lido sem mudar nada. Se cruzou com outra escrita, é só descartado: quem mudou o saldo já avisa por
    /// <see cref="Changed"/>.
    /// </summary>
    public bool Observed(Guid account, long start, long balance)
    {
        lock (_writes)
        {
            if (_entries.TryGetValue(account, out var e) && e.AppliedAt > start) return false;
            _entries[account] = new Entry(balance, Begin());
            return true;
        }
    }

    /// <summary>
    /// Saldo de uma movimentação já gravada (depois do COMMIT). Não espera o banco e nunca falha. A tarefa devolvida é a
    /// releitura, quando foi preciso (só os testes a esperam).
    /// </summary>
    public Task Changed(Guid account, long start, long balance) =>
        Observed(account, start, balance) ? Task.CompletedTask : RereadAsync(account);

    private async Task RereadAsync(Guid account)
    {
        try
        {
            // Só repete se outro valor entrou durante a leitura, então alguém sempre avança.
            while (true)
            {
                var start = Begin();
                if (Observed(account, start, await read(account).ConfigureAwait(false))) return;
            }
        }
        catch (Exception)
        {
            // Banco fora ou processo parando: a movimentação já está gravada e o cache é só exibição. O valor anterior
            // fica até a próxima leitura ou movimentação da conta.
        }
    }

    private sealed record Entry(long Balance, long AppliedAt);
}
