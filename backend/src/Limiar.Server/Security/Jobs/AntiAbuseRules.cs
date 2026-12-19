namespace Limiar.Server.Security.Jobs;

/// <summary>Tipos de flag (<c>security_flags.kind</c>, varchar(40)). Os três primeiros já estavam nomeados em 03 §5.</summary>
public static class SecurityFlagKinds
{
    public const string ChipDump = "chip_dump_suspect";
    public const string SsvInvalid = "ssv_invalid";
    public const string GuestFarm = "guest_farm";
    public const string SoftPlay = "soft_play_suspect";
    public const string AfkFarm = "afk_farm";
}

/// <summary>
/// Uma flag a gravar. <paramref name="Subject"/> identifica o alvo da regra (par, conta, grupo) e é a chave da deduplicação:
/// o job roda a cada hora sobre janelas de 24 h e 7 dias, e o mesmo alvo não ganha outra flag enquanto a anterior estiver
/// dentro de <paramref name="DedupWindow"/>. <paramref name="UserId"/> null = flag de grupo ou sem conta (SSV sem assinatura).
/// </summary>
public sealed record FlagCandidate(string Kind, Guid? UserId, string Subject, TimeSpan DedupWindow, IReadOnlyDictionary<string, object?> Details);

/// <summary>Limiares de 04 A5 (<c>SecurityJobs:*</c>). Os padrões são os números da tabela; nenhum deles bane (só fila de revisão).</summary>
public sealed class SecurityJobsOptions
{
    public const string Section = "SecurityJobs";

    /// <summary>Liga o job (só existe com <c>ConnectionStrings:Limiar</c>).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>04 A5: "jobs a cada 1 h".</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Atraso da 1ª rodada depois do boot (não disputa a partida com o crash recovery).</summary>
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromMinutes(5);

    // Chip dumping: A fichou para aposta de B ≥ 5× em 24 h com H_estimado(A) ≥ 0,8.
    public int ChipDumpMinFolds { get; set; } = 5;
    public double ChipDumpMinStrength { get; set; } = 0.8;

    // Soft play: par que divide mesa ≥ 20 mãos em 24 h e nunca aumentou um contra o outro.
    public int SoftPlayMinSharedHands { get; set; } = 20;

    // Multi-conta: > 3 contas com mesmo device_hash ou mesma rede /24 (/64) recebendo bônus em 7 dias.
    public int GuestFarmMaxAccounts { get; set; } = 3;

    // AFK farming: > 30% das mãos terminadas por remoção AFK em 7 dias.
    public double AfkFarmMinRatio { get; set; } = 0.30;

    /// <summary>
    /// Amostra mínima do AFK farming (P-155): sem ela, quem jogou 1 mão e caiu por tempo já teria 100%. Não está em 04 A5;
    /// o Security propõe 10 e registra para formalizar no A5 depois da M4-T20.
    /// </summary>
    public int AfkFarmMinHands { get; set; } = 10;
}

/// <summary>As regras de 04 A5 sobre <see cref="HandFacts"/>: puras, sem banco e sem relógio próprio (recebem <c>now</c>).</summary>
public static class AntiAbuseRules
{
    public static readonly TimeSpan PairWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan AfkWindow = TimeSpan.FromDays(7);
    public static readonly TimeSpan GuestFarmWindow = TimeSpan.FromDays(7);
    private const int MaxHandIds = 20; // amostra de mãos para o revisor; o resto fica no hand_history

    /// <summary>Chip dumping: um candidato por par ordenado (A → B), com A como conta da flag (quem entregou as fichas).</summary>
    public static IEnumerable<FlagCandidate> ChipDumping(IEnumerable<HandFacts> hands, DateTimeOffset now, SecurityJobsOptions o)
    {
        var since = now - PairWindow;
        return hands.Where(h => h.EndedAt > since && h.EndedAt <= now)
            .SelectMany(h => h.Folds.Where(f => f.Strength >= o.ChipDumpMinStrength).Select(f => (h.HandId, Fold: f)))
            .GroupBy(x => (x.Fold.Folder, x.Fold.Aggressor))
            .Where(g => g.Count() >= o.ChipDumpMinFolds)
            .Select(g => new FlagCandidate(SecurityFlagKinds.ChipDump, g.Key.Folder, $"{g.Key.Folder:N}>{g.Key.Aggressor:N}", PairWindow,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 chip dumping",
                    ["from"] = g.Key.Folder,
                    ["to"] = g.Key.Aggressor,
                    ["folds"] = g.Count(),
                    ["autoFolds"] = g.Count(x => x.Fold.Auto),
                    ["minStrength"] = Math.Round(g.Min(x => x.Fold.Strength), 3),
                    ["windowHours"] = PairWindow.TotalHours,
                    ["hands"] = g.Select(x => x.HandId).Distinct().Take(MaxHandIds).ToArray(),
                }));
    }

    /// <summary>Soft play: um candidato por par (sem ordem); a conta da flag é a de menor id, e o par inteiro vai no detalhe.</summary>
    public static IEnumerable<FlagCandidate> SoftPlay(IEnumerable<HandFacts> hands, DateTimeOffset now, SecurityJobsOptions o)
    {
        var since = now - PairWindow;
        var shared = new Dictionary<(Guid, Guid), List<Guid>>();
        var aggressed = new HashSet<(Guid, Guid)>();
        foreach (var h in hands.Where(h => h.EndedAt > since && h.EndedAt <= now))
        {
            aggressed.UnionWith(h.Aggressions);
            for (var i = 0; i < h.Humans.Count; i++)
                for (var j = i + 1; j < h.Humans.Count; j++)
                {
                    var pair = HandFacts.Pair(h.Humans[i], h.Humans[j]);
                    if (!shared.TryGetValue(pair, out var list)) shared[pair] = list = [];
                    list.Add(h.HandId);
                }
        }

        return shared.Where(kv => kv.Value.Count >= o.SoftPlayMinSharedHands && !aggressed.Contains(kv.Key))
            .OrderBy(kv => kv.Key)
            .Select(kv => new FlagCandidate(SecurityFlagKinds.SoftPlay, kv.Key.Item1, $"{kv.Key.Item1:N}~{kv.Key.Item2:N}", PairWindow,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 soft play",
                    ["pair"] = new[] { kv.Key.Item1, kv.Key.Item2 },
                    ["sharedHands"] = kv.Value.Count,
                    ["windowHours"] = PairWindow.TotalHours,
                    ["hands"] = kv.Value.Take(MaxHandIds).ToArray(),
                }));
    }

    /// <summary>
    /// AFK farming de pote: conta com &gt; 30% das mãos em 7 dias "terminadas por remoção AFK". A regra de A5 não diz de que
    /// lado a conta está (P-155), então o job olha os dois: <c>removed</c> (ela mesma caiu por tempo, o padrão de quem
    /// estaciona contas para entregar antes) e <c>beneficiary</c> (ela levou o pote de uma mão que acabou em W.O. porque outro
    /// saiu por tempo). Cada papel é uma flag à parte.
    /// </summary>
    public static IEnumerable<FlagCandidate> AfkFarming(IEnumerable<HandFacts> hands, DateTimeOffset now, SecurityJobsOptions o)
    {
        var since = now - AfkWindow;
        var played = new Dictionary<Guid, int>();
        var removed = new Dictionary<Guid, List<Guid>>();
        var beneficiary = new Dictionary<Guid, List<Guid>>();
        foreach (var h in hands.Where(h => h.EndedAt > since && h.EndedAt <= now))
        {
            foreach (var u in h.Humans) played[u] = played.GetValueOrDefault(u) + 1;
            foreach (var u in h.AfkRemoved) Add(removed, u, h.HandId);
            foreach (var u in h.AfkPotWinners) Add(beneficiary, u, h.HandId);
        }

        foreach (var (role, map) in new[] { ("removed", removed), ("beneficiary", beneficiary) })
            foreach (var (user, list) in map.OrderBy(kv => kv.Key))
            {
                var total = played.GetValueOrDefault(user);
                if (total < o.AfkFarmMinHands) continue;
                var ratio = (double)list.Count / total;
                if (ratio <= o.AfkFarmMinRatio) continue;
                yield return new FlagCandidate(SecurityFlagKinds.AfkFarm, user, $"{role}:{user:N}", AfkWindow,
                    new Dictionary<string, object?>
                    {
                        ["rule"] = "04 A5 AFK farming",
                        ["role"] = role,
                        ["afkHands"] = list.Count,
                        ["hands"] = total,
                        ["ratio"] = Math.Round(ratio, 3),
                        ["windowDays"] = AfkWindow.TotalDays,
                        ["sample"] = list.Take(MaxHandIds).ToArray(),
                    });
            }
    }

    /// <summary>Um grupo de contas que dividem aparelho ou rede (consulta do <see cref="PgSecurityJobStore"/>).</summary>
    public sealed record AccountGroup(string Basis, byte[] Hash, IReadOnlyList<Guid> Accounts);

    /// <summary>
    /// Multi-conta: &gt; 3 contas no grupo em 7 dias. <c>device</c>: contas criadas com o mesmo <c>device_hash</c> (o bônus é
    /// 1× por aparelho, então a 2ª conta em diante já nasce sem bônus: o sinal é a tentativa). <c>net</c>: contas da mesma rede
    /// /24 (IPv6 /64, <c>signup_net_hash</c>) que receberam <c>signup_grant</c>. Flag de grupo: <c>user_id</c> null, contas no detalhe.
    /// </summary>
    public static IEnumerable<FlagCandidate> GuestFarm(IEnumerable<AccountGroup> groups, SecurityJobsOptions o) =>
        groups.Where(g => g.Accounts.Count > o.GuestFarmMaxAccounts)
            .Select(g => new FlagCandidate(SecurityFlagKinds.GuestFarm, null, $"{g.Basis}:{Convert.ToHexStringLower(g.Hash)}",
                GuestFarmWindow,
                new Dictionary<string, object?>
                {
                    ["rule"] = "04 A5 multi-conta",
                    ["basis"] = g.Basis,
                    ["hash"] = Convert.ToHexStringLower(g.Hash), // hash com pepper (D-050): nunca o IP nem o deviceId
                    ["accounts"] = g.Accounts.Take(50).ToArray(),
                    ["count"] = g.Accounts.Count,
                    ["windowDays"] = GuestFarmWindow.TotalDays,
                }));

    private static void Add(Dictionary<Guid, List<Guid>> map, Guid user, Guid hand)
    {
        if (!map.TryGetValue(user, out var list)) map[user] = list = [];
        list.Add(hand);
    }
}
