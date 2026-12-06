using System.Collections.Immutable;
using Limiar.Bots;
using Limiar.Engine.Betting;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Projection;
using Limiar.Engine.Table;
using Limiar.Engine.Testing;

namespace Limiar.Simulator;

/// <summary>Invariante violado: interrompe a simulação (04 B3.2) com tudo o que o dump de falha precisa.</summary>
public sealed class ViolationException(IReadOnlyList<Violation> violations, FailureContext context)
    : Exception(string.Join(" | ", violations.Select(v => $"{v.Id}: {v.Message}")))
{
    public IReadOnlyList<Violation> Violations { get; } = violations;
    public FailureContext Context { get; } = context;
}

/// <summary>Estado necessário para reproduzir e depurar a falha (04 B3.2: estado completo + log de eventos).</summary>
public sealed record FailureContext(
    int Table,
    long GlobalHand,
    long TableHandNumber,
    long NowMs,
    TableCommand? Command,
    TableState Before,
    TableState? After,
    IReadOnlyList<TableCommand> HandCommands,
    IReadOnlyList<DomainEvent> HandEvents,
    IReadOnlyDictionary<string, BotProfile> Profiles);

/// <summary>
/// Simulação bot-vs-bot (04 B3.1): várias mesas, cada uma com o <b>mesmo</b> <see cref="TableEngine"/> /
/// <see cref="HandEngine"/> e a mesma <see cref="BotPolicy"/> da produção, em tempo virtual. As mesas jogam uma
/// mão por vez em rodízio, então o resultado depende só da seed (nada de threads nem de relógio real).
/// </summary>
public sealed class Simulation
{
    private readonly SimOptions _options;
    private readonly BotPolicy _policy;
    private readonly ProfileWeights _weights;
    private readonly byte[] _botSecret;
    private readonly Stats _stats = new();
    private long _globalHand;
    private long _playerCounter;

    public Simulation(SimOptions options, BotParameters parameters)
    {
        _options = options;
        _policy = new BotPolicy(parameters);
        _weights = options.Profiles ?? parameters.ProfileWeights;
        Projection = options.ProjectionChecks ? new ProjectionChecks() : null;
        // 04 A3 (D-017): semente do bot = HMAC com segredo de ≥ 32 bytes. No simulador o "segredo" é derivado da
        // seed para manter a reprodutibilidade; não é segredo de produção.
        _botSecret = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"limiar-simulator:{options.Seed}"));
    }

    /// <summary>Soma das casas de todas as mesas (cada mesa tem a sua: o INV-02 é por mesa).</summary>
    public static VirtualHouse Total(IEnumerable<TableRunner> tables)
    {
        var total = new VirtualHouse();
        foreach (var t in tables)
            total.Add(t.House);
        return total;
    }
    public Stats Stats => _stats;

    /// <summary>INV-12 (04 B3.2): projeções do servidor conferidas a cada lote de eventos; <c>null</c> se desligado.</summary>
    public ProjectionChecks? Projection { get; }

    /// <summary>Joga <see cref="SimOptions.Hands"/> mãos. Lança <see cref="ViolationException"/> na 1ª violação.</summary>
    public IReadOnlyList<TableRunner> Run()
    {
        var tables = Enumerable.Range(0, _options.Tables).Select(i => new TableRunner(this, i)).ToList();
        while (_globalHand < _options.Hands)
            foreach (var t in tables)
            {
                if (_globalHand >= _options.Hands)
                    break;
                t.PlayOneHand(++_globalHand);
            }
        return tables;
    }

    /// <summary>Uma mesa: estado, RNGs próprios (derivados da seed e do índice) e relógio virtual.</summary>
    public sealed class TableRunner
    {
        private const long Epoch = 1_796_320_800_000; // 2026-12-04T00:00:00Z, fixo para reprodutibilidade
        private const double RebuyBelowFraction = 0.30; // 02 §6: bot com stack < 30% do buy-in inicial recompra

        private readonly Simulation _sim;
        private readonly int _index;
        private readonly SeededRandomSource _engineRng;
        private readonly SeededRandomSource _rng;
        private readonly EngineContext _ctx;
        private readonly int _target;
        private readonly Dictionary<string, (BotProfile Profile, long BuyIn)> _players = [];

        private readonly List<TableCommand> _handCommands = [];
        private readonly List<DomainEvent> _handEvents = [];
        private HandLedger? _ledger;
        private long _now = Epoch;
        private long _nextVersion = 1; // stateVersion do próximo evento desta mesa (03 §3.2)

        public TableState State { get; private set; }

        /// <summary>Buy-ins, recompras e cash-outs desta mesa (04 B3.1 <c>VirtualHouse</c>).</summary>
        public VirtualHouse House { get; } = new();

        internal TableRunner(Simulation sim, int index)
        {
            _sim = sim;
            _index = index;
            var seed = sim._options.Seed;
            // Fluxos independentes: o motor (limite, baralho, botão) e as escolhas do simulador (churn, AFK, buy-ins).
            _engineRng = new SeededRandomSource(Mix(seed, (ulong)index * 2 + 1));
            _rng = new SeededRandomSource(Mix(seed, (ulong)index * 2 + 2));
            _ctx = EngineContext.Create(_engineRng);
            _target = _rng.NextInt(sim._options.MaxPlayers - sim._options.MinPlayers + 1) + sim._options.MinPlayers;
            State = TableState.Create(sim._options.TableConfig);
        }

        private static ulong Mix(ulong seed, ulong stream)
        {
            var z = seed + stream * 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        private Stats S => _sim._stats;
        private SimOptions O => _sim._options;
        private TableConfig Config => State.Config;

        public void PlayOneHand(long globalHand)
        {
            _handCommands.Clear();
            _handEvents.Clear();
            _ledger = null;

            PrepareSeats(globalHand);
            var churnDuringHand = Chance(O.Churn) && _rng.NextInt(2) == 0;
            var churnAtStep = churnDuringHand ? _rng.NextInt(12) : -1;

            var startStacks = State.ReadySeats.ToImmutableDictionary(s => s, s => State.Seats[s]!.Stack);
            var profiles = startStacks.Keys.ToDictionary(s => s, s => _players[State.Seats[s]!.PlayerId].Profile);
            _ledger = new HandLedger(startStacks);

            Exec(new StartHand(NewGuid()), globalHand);

            var step = 0;
            while (State.Phase == TablePhase.InHand)
            {
                if (step == churnAtStep)
                    ChurnDuringHand(globalHand);
                if (State.Phase != TablePhase.InHand)
                    break;

                var hand = State.Hand!;
                if (hand.Phase == HandPhase.ChoosingReveal)
                    PlayRevealWindow(hand, globalHand);
                else if (hand.ToActSeat is { } seat)
                    PlayTurn(hand, seat, globalHand);
                else
                    Fail(globalHand, new Violation("INV-08", $"Mão em {hand.Phase} sem ninguém para agir."), null);

                if (++step > 10_000)
                    Fail(globalHand, new Violation("INV-11", "Mão não terminou em 10.000 passos."), null);
            }

            var settled = State.Hand!;
            if (O.InjectViolationAtHand == globalHand)
                Fail(globalHand, new Violation("INJECTED", "Violação forçada por --inject-violation-at-hand."), null);
            S.RecordHand(settled, _handEvents, _ledger, profiles);

            _now = Math.Max(_now, State.NextHandAtMs);
            _ledger = null;
            Exec(new HandCleanup(), globalHand);
        }

        // ------------------------------------------------------------ entre mãos

        private void PrepareSeats(long globalHand)
        {
            for (var seat = 0; seat < HandRules.SeatCount; seat++)
            {
                if (State.Seats[seat] is not { } s)
                    continue;
                var buyIn = _players[s.PlayerId].BuyIn;
                if (s.Status == SeatStatus.SittingOut)
                {
                    // Zerou (01 §8): metade recompra na janela, metade deixa a oferta expirar (CASH-04).
                    if (_rng.NextInt(2) == 0)
                    {
                        Exec(new Rebuy(seat, buyIn), globalHand);
                    }
                    else
                    {
                        _now = Math.Max(_now, s.RebuyDeadlineMs!.Value);
                        Exec(new RebuyTimeout(seat), globalHand);
                    }
                }
                else if (s.Status == SeatStatus.Active && s.Stack < RebuyBelowFraction * buyIn)
                {
                    Exec(new Rebuy(seat, buyIn - s.Stack), globalHand); // top-up até o buy-in inicial (02 §6)
                }
            }

            if (Chance(O.Churn) && State.Occupied.Any())
            {
                var leaving = Pick(State.Occupied.Select(s => s.Seat).ToList());
                Exec(new LeaveTable(leaving), globalHand);
            }

            while (State.Occupied.Count() < _target)
                SitNewPlayer(globalHand);
        }

        private void ChurnDuringHand(long globalHand)
        {
            var inHand = State.Occupied.Where(s => s.Status != SeatStatus.Leaving && State.InHand(s.Seat)).Select(s => s.Seat).ToList();
            if (inHand.Count == 0)
                return;
            Exec(new LeaveTable(Pick(inHand)), globalHand);
            if (State.Seats.Any(s => s is null))
                SitNewPlayer(globalHand); // entra no meio da mão: Waiting até a próxima (CASH-03)
        }

        private void SitNewPlayer(long globalHand)
        {
            var empty = Enumerable.Range(0, HandRules.SeatCount).Where(i => State.Seats[i] is null).ToList();
            var seat = Pick(empty);
            // Buy-in uniforme entre o mínimo e o máximo da sala, arredondado ao ante (02 §6).
            var steps = (Config.MaxBuyIn - Config.MinBuyIn) / Config.Ante;
            var buyIn = Config.MinBuyIn + _rng.NextInt((int)steps + 1) * Config.Ante;
            var profile = BotProfilePicker.Pick(_rng, _sim._weights);
            var id = $"t{_index}-p{++_sim._playerCounter}";
            _players[id] = (profile, buyIn);
            Exec(new SitDown(seat, id, buyIn, IsBot: true), globalHand);
        }

        // ------------------------------------------------------------ mão

        /// <summary>Janela de escolha (01 §5.1): cada um escolhe ou fica AFK; se alguém ficou AFK, o prazo estoura.</summary>
        private void PlayRevealWindow(HandState hand, long globalHand)
        {
            var turn = hand.TurnId;
            foreach (var seat in hand.ActionOrder)
            {
                var h = State.Hand;
                if (State.Phase != TablePhase.InHand || h!.Phase != HandPhase.ChoosingReveal || h.TurnId != turn)
                    return;
                var p = h.Players[seat];
                if (p.Folded || p.ChosenSlot is not null)
                    continue;
                if (Chance(O.AfkRate))
                    continue;
                _now += Think();
                BotAct(h, seat, globalHand);
            }

            if (State.Phase == TablePhase.InHand && State.Hand!.Phase == HandPhase.ChoosingReveal && State.Hand.TurnId == turn)
            {
                _now = Math.Max(_now, State.Hand.TurnDeadlineMs);
                S.AfkTimeouts++;
                Exec(new PlayHand(new TurnTimeout(turn)), globalHand);
            }
        }

        private void PlayTurn(HandState hand, int seat, long globalHand)
        {
            if (Chance(O.AfkRate))
            {
                _now = Math.Max(_now, hand.TurnDeadlineMs);
                S.AfkTimeouts++;
                Exec(new PlayHand(new TurnTimeout(hand.TurnId)), globalHand);
                return;
            }
            _now += Think();
            BotAct(hand, seat, globalHand);
        }

        /// <summary>
        /// O bot recebe a mesma projeção filtrada que um humano no assento e manda a intenção pela mesma
        /// validação (regra de ouro 8). Fallback ou comando recusado = INV-10.
        /// </summary>
        private void BotAct(HandState hand, int seat, long globalHand)
        {
            var profile = _players[State.Seats[seat]!.PlayerId].Profile;
            var ctx = new BotContext(
                SeatViewProjector.Project(hand, seat),
                BettingRules.Legal(hand, seat),
                profile,
                new SeededRandomSource(BotSeed.Compute(hand.HandId, seat, hand.TurnId, _sim._botSecret)));

            var decision = _sim._policy.Decide(ctx);
            if (decision is null)
            {
                Fail(globalHand, new Violation("INV-10", $"Bot do assento {seat} não decidiu na vez dele ({hand.Phase})."), null);
                return;
            }
            S.BotCommands++;
            if (decision.IsFallback)
            {
                S.BotFallbacks++;
                Fail(globalHand, new Violation("INV-10", $"BOT_FALLBACK no assento {seat}: {decision.FallbackReason}"), new PlayHand(decision.Command));
            }

            Exec(new PlayHand(decision.Command), globalHand, botCommand: true);
        }

        // ------------------------------------------------------------ execução + invariantes

        private void Exec(TableCommand command, long globalHand, bool botCommand = false)
        {
            var before = State;
            TableResult r;
            try
            {
                r = TableEngine.Apply(before, command, _ctx with { NowMs = _now });
            }
            catch (Exception e) when (e is not ViolationException)
            {
                Fail(globalHand, new Violation("ENGINE", $"{e.GetType().Name}: {e.Message}"), command, before);
                return;
            }

            _handCommands.Add(command);
            if (!r.Ok)
            {
                var id = botCommand ? "INV-10" : "SIM";
                Fail(globalHand, new Violation(id, $"Comando {Describe(command)} recusado: {r.Error} ({r.Code})."), command, before);
            }

            State = r.State;
            _handEvents.AddRange(r.Events);
            House.Post(r.Events);
            S.RecordTableEvents(r.Events);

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

            var ledger = State.Phase == TablePhase.WaitingForPlayers ? null : _ledger;
            var violations = Invariants.Check(before, State, r.Events, House, ledger);
            if (_sim.Projection is { } projection && !r.Events.IsDefaultOrEmpty)
            {
                violations.AddRange(projection.Check($"sim{_index}", _nextVersion, _now, before, State, r.Events));
                _nextVersion += r.Events.Length;
            }
            if (violations.Count > 0)
                throw new ViolationException(violations, Context(globalHand, command, before, State));
        }

        private void Fail(long globalHand, Violation violation, TableCommand? command, TableState? before = null) =>
            throw new ViolationException([violation], Context(globalHand, command, before ?? State, before is null ? null : State));

        private FailureContext Context(long globalHand, TableCommand? command, TableState before, TableState? after) =>
            new(_index, globalHand, before.HandNumber, _now, command, before, after,
                [.. _handCommands], [.. _handEvents],
                _players.ToDictionary(kv => kv.Key, kv => kv.Value.Profile));

        private static string Describe(TableCommand c) => c is PlayHand p ? p.Command.ToString() : c.ToString();

        // ------------------------------------------------------------ aleatoriedade do simulador

        private bool Chance(double p) => p > 0 && (p >= 1 || _rng.NextInt(1_000_000) < p * 1_000_000);

        private int Pick(List<int> items) => items[_rng.NextInt(items.Count)];

        private long Think()
        {
            var t = _sim._policy.Parameters.ThinkTimeMs;
            return t.Min + _rng.NextInt(t.Max - t.Min + 1);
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
}
