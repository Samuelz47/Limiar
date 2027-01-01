using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;

namespace Limiar.Simulator.Private;

/// <summary>
/// Um cenário da partida privada (<c>03</c> §3.12, PRV-28).
/// </summary>
/// <param name="People">Pessoas no começo (agentes sintéticos).</param>
/// <param name="FillWithBots">A caixa "completar com bots": completa até 4 lugares.</param>
/// <param name="MaxBotReplacements">
/// <c>Social:PrivateTables:MaxBotReplacements</c> (padrão 2, de 0 a 4): a partida tem a cota de 2 + este número de bots,
/// contando os do começo, os que entram no lugar de pessoa e os que trocam bot quebrado (<c>03</c> §3.12.6).
/// </param>
/// <param name="HumanRebuys">
/// Quantas vezes cada pessoa quer recomprar. <see cref="Unlimited"/> = sempre que zerar, até o limite de perda recusar.
/// </param>
public sealed record PrivateScenario(
    int People, bool FillWithBots, int MaxBotReplacements, int HumanRebuys, Cooperation Cooperation = Cooperation.None)
{
    public const int Unlimited = int.MaxValue;
    public int BotQuota => 2 + MaxBotReplacements;
}

/// <summary>
/// Como o grupo sintético coopera. Nas duas formas os companheiros veem as cartas uns dos outros e passam a vez quando
/// só sobrou o grupo; o resto é a política normal dos bots. Nenhuma procura a melhor jogada contra a banca.
/// </summary>
public enum Cooperation
{
    None,
    /// <summary>O companheiro continua contando como adversário na leitura da mão.</summary>
    SharedCards,
    /// <summary>O companheiro deixa de contar como adversário na leitura da mão.</summary>
    SharedCardsIgnoringMates,
}

public enum MatchEnd
{
    /// <summary>Menos de 4 lugares e a cota de bots não chega para completar.</summary>
    BotQuotaSpent,
    /// <summary>Menos de 2 pessoas.</summary>
    FewPeople,
    /// <summary>Menos de 4 lugares com os bots desligados.</summary>
    FewSeats,
    /// <summary>Teto de mãos do experimento: a regra não encerrou a partida.</summary>
    Capped,
}

/// <param name="BankLoss">Fichas que a banca pôs e não recebeu de volta. Negativo: a banca ganhou.</param>
/// <param name="BankPut">Soma das entradas de bots na partida.</param>
/// <param name="BotsUsed">Bots usados da cota na partida.</param>
/// <param name="MaxPaidByPerson">Maior total pago por uma pessoa (entrada e recompras).</param>
/// <param name="CalmMs">Duração com pessoas decidindo em 4 a 8 s.</param>
/// <param name="BriskMs">Duração com pessoas decidindo em 2 a 4 s, como os bots.</param>
public sealed record MatchResult(
    int Hands, MatchEnd End, long BankLoss, long BankPut, int BotsUsed, int HumanRebuys, long MaxPaidByPerson,
    long BriskMs, long CalmMs);

/// <summary>
/// Uma partida privada sobre o mesmo <see cref="TableEngine"/> e a mesma <see cref="BotPolicy"/> da produção, com
/// <c>TableConfig(10, 200, 200)</c>. Os invariantes do simulador são conferidos depois de cada comando.
/// Não há AFK, saída voluntária, queda nem suspensão: a partida só acaba pelas regras de fichas. Supõe contas salvas, sem
/// dívida e sem perda anterior nas últimas 24 h.
/// </summary>
public sealed class PrivateMatch
{
    public const int DefaultMaxHands = 5_000;
    public const long EntryStack = 200;
    /// <summary><c>Social:PrivateTables:DailyLossLimit</c> (<c>03</c> §3.12.3), valor padrão.</summary>
    public const long DailyLossLimit = 1_200;
    private const int TableSize = 4;
    private const int MaxSeatedBots = 2;
    public static readonly TableConfig Config = new(Ante: 10, MinBuyIn: EntryStack, MaxBuyIn: EntryStack);

    private readonly PrivateScenario _scenario;
    private readonly BotPolicy _policy;
    private readonly ProfileWeights _weights;
    private readonly int _maxHands;
    private readonly SeededRandomSource _engineRng;
    private readonly SeededRandomSource _rng;
    private readonly SeededRandomSource _timeRng;
    private readonly EngineContext _ctx;
    private readonly byte[] _botSecret;
    private readonly ProjectionChecks? _projection;
    private readonly VirtualHouse _house = new();
    private readonly Dictionary<string, BotProfile> _profiles = [];
    private readonly Dictionary<string, int> _rebuysLeft = [];
    private readonly Dictionary<string, long> _paid = [];
    private readonly HashSet<string> _bots = [];

    private TableState _state = TableState.Create(Config);
    private HandLedger? _ledger;
    private long _now = 1_796_320_800_000; // 2026-12-04T00:00:00Z, fixo para reprodutibilidade
    private long _nextVersion = 1;
    private long _briskMs;
    private long _calmMs;
    private long _botIn;
    private long _botOut;
    private long _humanIn;
    private long _humanOut;
    private int _hands;
    private int _rebuys;

    public PrivateMatch(PrivateScenario scenario, BotParameters parameters, ulong seed, int matchIndex,
        bool projectionChecks = false, int maxHands = DefaultMaxHands)
    {
        if (scenario.People is < 2 or > TableSize)
            throw new ArgumentOutOfRangeException(nameof(scenario), scenario.People, "2 a 4 pessoas.");
        if (scenario.People < TableSize && !scenario.FillWithBots)
            throw new ArgumentException("Com menos de 4 pessoas a partida só começa com bots (03 §3.12.2).");

        _scenario = scenario;
        _policy = new BotPolicy(parameters);
        _weights = parameters.ProfileWeights;
        _maxHands = maxHands;
        _projection = projectionChecks ? new ProjectionChecks() : null;
        // Mesmos fluxos para a mesma (seed, partida) em qualquer regra: as variantes jogam as mesmas cartas até divergirem.
        _engineRng = new SeededRandomSource(Mix(seed, (ulong)matchIndex * 3 + 1));
        _rng = new SeededRandomSource(Mix(seed, (ulong)matchIndex * 3 + 2));
        _timeRng = new SeededRandomSource(Mix(seed, (ulong)matchIndex * 3 + 3));
        _ctx = EngineContext.Create(_engineRng);
        _botSecret = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"limiar-simulator-private:{seed}"));
    }

    private static ulong Mix(ulong seed, ulong stream)
    {
        var z = seed + stream * 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public MatchResult Play()
    {
        for (var i = 0; i < _scenario.People; i++)
            SitPerson($"h{i}", i);
        if (_scenario.FillWithBots)
            while (_state.Occupied.Count() < TableSize)
                SitBot();

        MatchEnd? end = null;
        while (end is null)
        {
            PlayOneHand();
            end = BetweenHands() ?? (_hands >= _maxHands ? MatchEnd.Capped : null);
        }

        // Acabar: todos recebem o stack pelo cash-out normal.
        foreach (var seat in _state.Occupied.Select(s => s.Seat).ToList())
            Exec(new LeaveTable(seat));

        if (_house.BuyIns + _house.Rebuys != _house.CashOuts || _humanOut - _humanIn != _botIn - _botOut)
            throw Broken($"Conservação no fim da partida: entradas {_house.BuyIns + _house.Rebuys}, saídas {_house.CashOuts}, " +
                         $"pessoas {_humanOut - _humanIn}, banca {_botOut - _botIn}.");

        return new MatchResult(_hands, end.Value, _botIn - _botOut, _botIn, _bots.Count, _rebuys, _paid.Values.Max(),
            _briskMs, _calmMs);
    }

    // ---------------------------------------------------------------- entre mãos (03 §3.12.5 e §3.12.6)

    /// <summary>
    /// A tabela "quando a partida acaba", na ordem do contrato (parada, drain e mesa suspensa não são simulados).
    /// </summary>
    /// <param name="people">Pessoas sentadas, contando quem está nos 10 s da recompra.</param>
    /// <param name="seated">Lugares ocupados, sem bot sem fichas.</param>
    /// <returns>Motivo do fim, ou <c>null</c> e quantos bots entram agora.</returns>
    public static (MatchEnd? End, int BotsToAdd) Decide(int people, int seated, bool fillWithBots, int botsUsed, int botQuota)
    {
        if (people < 2)
            return (MatchEnd.FewPeople, 0);
        if (seated >= TableSize)
            return (null, 0);
        if (!fillWithBots)
            return (MatchEnd.FewSeats, 0);
        var missing = TableSize - seated;
        return botQuota - botsUsed < missing ? (MatchEnd.BotQuotaSpent, 0) : (null, missing);
    }

    private MatchEnd? BetweenHands()
    {
        // Bot quebrado sai assim que a mão é limpa, sem esperar a janela de recompra dos outros.
        foreach (var seat in _state.Occupied.Where(s => s.IsBot && s.Stack == 0).Select(s => s.Seat).ToList())
            Exec(new LeaveTable(seat));

        // Quem está na janela de recompra conta: o bot novo entra já.
        if (CheckTable() is { } end)
            return end;

        var broke = _state.Occupied.Where(s => s.Status == SeatStatus.SittingOut).ToList();
        if (broke.Count == 0)
            return null;

        // Recompra de exatamente 200, se couber no limite de perda; sem ela, a pessoa sai no fim da janela.
        long briskWait = 0, calmWait = 0;
        foreach (var s in broke)
        {
            // Sentada, tudo o que pagou conta como perdido.
            if (_rebuysLeft[s.PlayerId] > 0 && _paid[s.PlayerId] + EntryStack <= DailyLossLimit)
            {
                _rebuysLeft[s.PlayerId]--;
                _paid[s.PlayerId] += EntryStack;
                _rebuys++;
                var delay = Delay();
                briskWait = Math.Max(briskWait, delay);
                calmWait = Math.Max(calmWait, 2 * delay);
                Exec(new Rebuy(s.Seat, EntryStack));
            }
            else
            {
                briskWait = Math.Max(briskWait, TableRules.RebuyWindowMs);
                calmWait = Math.Max(calmWait, TableRules.RebuyWindowMs);
                _now = Math.Max(_now, s.RebuyDeadlineMs!.Value);
                Exec(new RebuyTimeout(s.Seat));
            }
        }
        _briskMs += briskWait;
        _calmMs += calmWait;
        return CheckTable();
    }

    private MatchEnd? CheckTable()
    {
        var (end, botsToAdd) = Decide(_state.Occupied.Count(s => !s.IsBot), _state.Occupied.Count(),
            _scenario.FillWithBots, _bots.Count, _scenario.BotQuota);
        for (var i = 0; i < botsToAdd; i++)
            SitBot();
        return end;
    }

    private void SitPerson(string id, int seat)
    {
        _profiles[id] = BotProfilePicker.Pick(_rng, _weights);
        _rebuysLeft[id] = _scenario.HumanRebuys;
        _paid[id] = EntryStack;
        Exec(new SitDown(seat, id, EntryStack, IsBot: false));
    }

    private void SitBot()
    {
        var seat = Enumerable.Range(0, HandRules.SeatCount).First(i => _state.Seats[i] is null);
        var id = $"b{_bots.Count}";
        _bots.Add(id);
        _profiles[id] = BotProfilePicker.Pick(_rng, _weights);
        Exec(new SitDown(seat, id, EntryStack, IsBot: true));
        if (_bots.Count > _scenario.BotQuota || _state.Occupied.Count(x => x.IsBot) > MaxSeatedBots)
            throw Broken($"Cota de bots estourada: {_bots.Count} usados, {_state.Occupied.Count(x => x.IsBot)} sentados.");
    }

    // ---------------------------------------------------------------- mão

    private void PlayOneHand()
    {
        _hands++;
        var startStacks = _state.ReadySeats.ToImmutableDictionary(s => s, s => _state.Seats[s]!.Stack);
        if (startStacks.Count < TableSize)
            throw Broken($"Mão com {startStacks.Count} prontos.");
        _ledger = new HandLedger(startStacks);
        Exec(new StartHand(NewGuid()));

        var step = 0;
        while (_state.Phase == TablePhase.InHand)
        {
            var hand = _state.Hand!;
            if (hand.Phase == HandPhase.ChoosingReveal)
            {
                // Escolha simultânea: a janela dura o tempo de quem demora mais.
                long brisk = 0, calm = 0;
                foreach (var seat in hand.ActionOrder)
                {
                    var (b, c) = Act(_state.Hand!, seat);
                    brisk = Math.Max(brisk, b);
                    calm = Math.Max(calm, c);
                }
                _briskMs += brisk;
                _calmMs += calm;
            }
            else if (hand.ToActSeat is { } seat)
            {
                var (b, c) = Act(hand, seat);
                _briskMs += b;
                _calmMs += c;
            }
            else
            {
                throw Broken($"Mão em {hand.Phase} sem ninguém para agir.");
            }

            if (++step > 10_000)
                throw Broken("Mão não terminou em 10.000 passos.");
        }

        var wait = _state.NextHandAtMs - _now; // contagem e pagamento (01 §5.4)
        _briskMs += wait;
        _calmMs += wait;
        _now = _state.NextHandAtMs;
        _ledger = null;
        Exec(new HandCleanup());
    }

    /// <summary>Uma decisão. Devolve o tempo gasto nas duas hipóteses.</summary>
    private (long Brisk, long Calm) Act(HandState hand, int seat)
    {
        var seated = _state.Seats[seat]!;
        var delay = Delay();
        _now += delay;

        var view = SeatViewProjector.Project(hand, seat);
        var legal = BettingRules.Legal(hand, seat);
        EngineCommand? command = null;
        if (_scenario.Cooperation != Cooperation.None && !seated.IsBot)
        {
            var team = _state.Occupied.Where(s => !s.IsBot && hand.Players.ContainsKey(s.Seat)).Select(s => s.Seat).ToHashSet();
            view = Share(view, hand, seat, team, _scenario.Cooperation == Cooperation.SharedCardsIgnoringMates);
            // Só sobraram companheiros: ninguém aumenta o pote contra o outro.
            var onlyTeam = hand.Players.Values.All(p => p.Folded || team.Contains(p.Seat));
            if (onlyTeam && hand.Phase == HandPhase.Betting && legal is { CanCheck: true })
                command = new PlaceBet(seat, hand.TurnId, BetAction.Check);
        }

        if (command is null)
        {
            var decision = _policy.Decide(new BotContext(view, legal, _profiles[seated.PlayerId],
                new SeededRandomSource(BotSeed.Compute(hand.HandId, seat, hand.TurnId, _botSecret))));
            if (decision is null || decision.IsFallback)
                throw Broken($"INV-10 no assento {seat} ({hand.Phase}): {decision?.FallbackReason ?? "sem decisão"}.");
            command = decision.Command;
        }

        Exec(new PlayHand(command));
        return (delay, seated.IsBot ? delay : 2 * delay);
    }

    /// <summary>
    /// O que um companheiro vê quando o grupo troca as cartas por fora: as dos outros do grupo passam a abertas, e
    /// com <paramref name="ignoreMates"/>, eles deixam de contar como adversários. Nada das cartas de quem está fora do grupo.
    /// </summary>
    /// <remarks>
    /// As cartas abertas saem do próprio <see cref="SeatViewProjector"/>, sobre uma cópia do estado no showdown, e só
    /// as linhas do grupo são aproveitadas: o motor continua sendo o único que cria carta aberta.
    /// </remarks>
    public static SeatView Share(SeatView view, HandState hand, int viewer, IReadOnlySet<int> team, bool ignoreMates)
    {
        var mates = team.Where(s => s != viewer && hand.Players.ContainsKey(s)).ToList();
        if (mates.Count == 0)
            return view;

        var players = hand.Players;
        foreach (var seat in mates.Append(viewer))
            players = players.SetItem(seat, players[seat] with { Folded = false });
        var open = SeatViewProjector.Project(hand with { Players = players, Phase = HandPhase.Showdown }, viewer);

        return view with
        {
            Players =
            [
                .. view.Players.Select(p =>
                    mates.Contains(p.Seat) ? p with { Folded = p.Folded || ignoreMates, Cards = open.Player(p.Seat)!.Cards } : p),
            ],
        };
    }

    // ---------------------------------------------------------------- execução e invariantes

    private void Exec(TableCommand command)
    {
        var before = _state;
        var r = TableEngine.Apply(before, command, _ctx with { NowMs = _now });
        if (!r.Ok)
            throw Broken($"Comando {command} recusado: {r.Error} ({r.Code}).");

        _state = r.State;
        _house.Post(r.Events);
        foreach (var e in r.Events)
        {
            switch (e)
            {
                case PlayerSeated s when _bots.Contains(s.PlayerId): _botIn += s.Stack; break;
                case PlayerSeated s: _humanIn += s.Stack; break;
                case PlayerRebought rebought: _humanIn += rebought.Amount; break; // só pessoas recompram aqui
                case PlayerRemoved p when _bots.Contains(p.PlayerId): _botOut += p.CashOut; break;
                case PlayerRemoved p: _humanOut += p.CashOut; break;
            }
        }

        if (_ledger is not null && command is PlayHand)
        {
            switch (before.Hand?.Phase)
            {
                case HandPhase.ChoosingReveal: _ledger.RevealCommands++; break;
                case HandPhase.HitOrStay: _ledger.HitCommands++; break;
                case HandPhase.Betting: _ledger.BettingCommands++; break;
                default: _ledger.OtherCommands++; break;
            }
        }

        var ledger = _state.Phase == TablePhase.WaitingForPlayers ? null : _ledger;
        var violations = Invariants.Check(before, _state, r.Events, _house, ledger);
        if (_projection is { } projection && !r.Events.IsDefaultOrEmpty)
        {
            violations.AddRange(projection.Check("private", _nextVersion, _now, before, _state, r.Events));
            _nextVersion += r.Events.Length;
        }
        if (violations.Count > 0)
            throw Broken(string.Join(" | ", violations.Select(v => $"{v.Id}: {v.Message}")));
    }

    private InvalidOperationException Broken(string message) =>
        new($"Partida privada, mão {_hands}: {message}");

    private long Delay()
    {
        var t = _policy.Parameters.ThinkTimeMs;
        return t.Min + _timeRng.NextInt(t.Max - t.Min + 1);
    }

    private Guid NewGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)_rng.NextInt(256);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40); // versão 4
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variante RFC 4122
        return new Guid(bytes);
    }
}
