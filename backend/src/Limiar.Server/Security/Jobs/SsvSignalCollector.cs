using Limiar.Server.Ads;

namespace Limiar.Server.Security.Jobs;

/// <summary>
/// Sinal "SSV inválido" de 04 A5 (P-112, D-081). O pedido do SSV <b>nunca</b> grava no banco por causa de uma recusa: só
/// conta aqui, em memória, e o job de hora em hora (<see cref="SecurityJobsService"/>) grava as contagens em
/// <c>security_flags</c>. Assim:
/// <list type="bullet">
/// <item>assinatura inválida (log <c>4201</c>) continua sem acesso ao banco no pedido (04 A4: assinatura antes de tudo);</item>
/// <item>recusa com assinatura válida (log <c>4202</c>) também fica fora do pedido: um callback assinado capturado pode ser
/// repetido à vontade (o SSV não tem rate limit), e uma linha por repetição seria um jeito de encher o banco;</item>
/// <item>a memória é limitada: no máximo <see cref="MaxKeys"/> chaves distintas por janela; o que passar vira
/// <c>overflow</c> (só a contagem).</item>
/// </list>
/// <c>KeysUnavailable</c> (503, falha nossa ao buscar as chaves) não é sinal de abuso e não conta.
/// </summary>
public sealed class SsvSignalCollector
{
    public const int MaxKeys = 256;
    private const int MaxUserIdLength = 64;

    private readonly object _gate = new();
    private Dictionary<string, long> _rejected = new(StringComparer.Ordinal);
    private Dictionary<(string UserId, string Outcome), long> _refused = [];
    private long _overflow;

    /// <summary>Assinatura recusada antes do banco (<c>4201</c>).</summary>
    public void Rejected(SsvVerdict verdict)
    {
        if (verdict is SsvVerdict.Valid or SsvVerdict.KeysUnavailable) return;
        lock (_gate)
            _rejected[verdict.ToString()] = _rejected.GetValueOrDefault(verdict.ToString()) + 1;
    }

    /// <summary>Assinatura válida sem crédito (<c>4202</c>): nonce desconhecido/usado/vencido/de outro usuário, <c>ad_unit</c> fora…</summary>
    public void Refused(string userId, string outcome)
    {
        var key = (userId.Length > MaxUserIdLength ? userId[..MaxUserIdLength] : userId, outcome);
        lock (_gate)
        {
            if (_refused.TryGetValue(key, out var n)) _refused[key] = n + 1;
            else if (_refused.Count < MaxKeys) _refused[key] = 1;
            else _overflow++;
        }
    }

    /// <summary>Uma janela fechada: o que o job grava.</summary>
    public sealed record Window(
        IReadOnlyDictionary<string, long> Rejected,
        IReadOnlyDictionary<(string UserId, string Outcome), long> Refused,
        long Overflow)
    {
        public bool IsEmpty => Rejected.Count == 0 && Refused.Count == 0 && Overflow == 0;
    }

    /// <summary>Fecha a janela atual e começa outra (troca atômica).</summary>
    public Window Drain()
    {
        lock (_gate)
        {
            var w = new Window(_rejected, _refused, _overflow);
            _rejected = new(StringComparer.Ordinal);
            _refused = [];
            _overflow = 0;
            return w;
        }
    }

    /// <summary>Devolve uma janela que não foi gravada (banco fora): soma de volta, respeitando o limite de chaves.</summary>
    public void Restore(Window w)
    {
        ArgumentNullException.ThrowIfNull(w);
        lock (_gate)
        {
            foreach (var (k, n) in w.Rejected) _rejected[k] = _rejected.GetValueOrDefault(k) + n;
            foreach (var (k, n) in w.Refused)
                if (_refused.TryGetValue(k, out var cur)) _refused[k] = cur + n;
                else if (_refused.Count < MaxKeys) _refused[k] = n;
                else _overflow += n;
            _overflow += w.Overflow;
        }
    }

    /// <summary>
    /// As flags de uma janela. Assinatura inválida: uma flag só, sem conta (o pedido não tem dono confiável). Recusa com
    /// assinatura válida: uma flag por (usuário, motivo), com a conta quando o <c>user_id</c> do callback é um uuid.
    /// </summary>
    public static IEnumerable<FlagCandidate> ToFlags(Window w, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(w);
        var stamp = to.ToUnixTimeMilliseconds();
        if (w.Rejected.Count > 0)
            yield return new FlagCandidate(SecurityFlagKinds.SsvInvalid, null, $"signature@{stamp}", TimeSpan.Zero,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 SSV inválido",
                    ["source"] = "signature",
                    ["log"] = 4201,
                    ["counts"] = w.Rejected.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value),
                    ["total"] = w.Rejected.Values.Sum(),
                    ["from"] = from.ToUnixTimeMilliseconds(),
                    ["to"] = stamp,
                });

        foreach (var ((user, outcome), n) in w.Refused.OrderBy(kv => kv.Key.UserId, StringComparer.Ordinal).ThenBy(kv => kv.Key.Outcome, StringComparer.Ordinal))
            yield return new FlagCandidate(SecurityFlagKinds.SsvInvalid, Guid.TryParse(user, out var g) ? g : null,
                $"refused:{user}:{outcome}@{stamp}", TimeSpan.Zero,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 SSV inválido",
                    ["source"] = "refused",
                    ["log"] = 4202,
                    ["outcome"] = outcome,
                    ["callbackUserId"] = user,
                    ["count"] = n,
                    ["from"] = from.ToUnixTimeMilliseconds(),
                    ["to"] = stamp,
                });

        if (w.Overflow > 0)
            yield return new FlagCandidate(SecurityFlagKinds.SsvInvalid, null, $"overflow@{stamp}", TimeSpan.Zero,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 SSV inválido",
                    ["source"] = "overflow",
                    ["log"] = 4202,
                    ["count"] = w.Overflow,
                    ["maxKeys"] = MaxKeys,
                    ["from"] = from.ToUnixTimeMilliseconds(),
                    ["to"] = stamp,
                });
    }
}
