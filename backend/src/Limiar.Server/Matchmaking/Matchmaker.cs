using System.Security.Cryptography;
using System.Threading.Channels;
using Limiar.Bots;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Config;
using Limiar.Server.Persistence;
using Limiar.Server.Projections;
using Limiar.Server.Tables;
using Limiar.Server.Wallet;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Limiar.Server.Matchmaking;

/// <summary>Dependências do <see cref="Matchmaker"/>.</summary>
/// <param name="Economy">Salas (tier, ante, buy-in, saldo mínimo) e fração de recompra dos bots (02 §2, §6).</param>
/// <param name="BotProfileWeights">Pesos do sorteio de perfil dos bots (01 §9.1, <c>bots.json</c>).</param>
/// <param name="Wallet">Carteira + banca (buy-in, recompra, cash-out com idempotency key).</param>
/// <param name="Escrow">Escrow por assento; recebe os stacks de cada mão (03 §5 regra 2).</param>
/// <param name="Registry">Índice público das mesas (lido pelo hub).</param>
/// <param name="TableServices">Modelo das dependências de cada <see cref="TableActor"/>. O <c>Sink</c> dele é o destino
/// externo dos eventos (Projector); o Matchmaker se pendura depois dele para cuidar de cash-out e assentos.</param>
/// <param name="Names">Nome de cada ocupante na mesa, lido pelo <c>IPlayerDirectory</c> (M4-T35).</param>
/// <param name="Rng">Sorteio de perfil e buy-in dos bots (CSPRNG em produção; semeado em testes).</param>
/// <param name="Listener">Notificações para a camada de conexão (M2-T6).</param>
/// <param name="Options">Opções (exclusão por rede).</param>
/// <param name="TableIdFactory">Gera o id da mesa (≤ 16 caracteres, 03 §5); padrão aleatório.</param>
/// <param name="BuyInNonceFactory">
/// <b>Só para testes</b> (P-136, D-074; como o <paramref name="TableIdFactory"/>): gera o nonce da chave do buy-in do humano,
/// <c>buyin:{mesa}:{assento}:{nonce}</c>, para os testes que repetem a chave de propósito (SEC-M4L2-01, SEC-FX). Em
/// produção é <c>null</c> e o nonce é aleatório do servidor (CSPRNG): nenhuma entrada do cliente entra na chave.
/// </param>
/// <param name="InstanceLease">
/// Trava de instância única (SEC-M4L2-06, D-167): sem ela não há débito novo. <c>null</c> sem banco (memória, dev): não existe
/// outra instância com esta carteira, e nada é conferido.
/// </param>
public sealed record MatchmakerServices(
    EconomyConfig Economy,
    ProfileWeights BotProfileWeights,
    IWalletService Wallet,
    IEscrowStore Escrow,
    TableRegistry Registry,
    TableActorServices TableServices,
    SeatNames Names,
    IRandomSource Rng,
    IMatchmakingListener? Listener = null,
    MatchmakingOptions? Options = null,
    Func<string>? TableIdFactory = null,
    Func<string>? BuyInNonceFactory = null,
    IInstanceLease? InstanceLease = null,
    PrivateTableOptions? PrivateTables = null,
    INicknamePolicy? NicknamePolicy = null);

/// <summary>
/// Matchmaking (03 §4), actor único: uma <see cref="Channel{T}"/> com um leitor, então reservar assento,
/// debitar e sentar não têm corrida e o estado abaixo não tem locks (mesmo padrão do <see cref="TableActor"/>).
/// <list type="number">
/// <item>Valida buy-in e saldo; escolhe a mesa do tier por (humanos desc, assentos livres asc), sem outro jogador
/// do mesmo aparelho (cadastro ou sessão, 03 §3.8.5) ou da mesma rede (<see cref="NetworkPrefix"/>); cria a mesa se não achar.</item>
/// <item>Reserva o assento, faz o buy-in (carteira → escrow, atômico) e senta; falha libera a reserva.</item>
/// <item>10 s depois do 1º humano, mesa em <c>WaitingForPlayers</c> com menos de 4 recebe bots até 4 (nunca a 5ª/6ª vaga).</item>
/// <item>Mesa cheia com bot e sem vaga para o humano do tier: o humano entra na fila e o bot sai no próximo
/// <c>HandCleanup</c> (<see cref="TableActor.ReleaseBotAtCleanupAsync"/>).</item>
/// <item>Observa os eventos das mesas: <c>PlayerRemoved</c> → cash-out para carteira/banca; <c>PotsAwarded</c> →
/// stacks no escrow e recompra dos bots (02 §6); mesa sem humanos em <c>WaitingForPlayers</c> → bots devolvem o
/// stack à banca e a mesa é destruída (03 §2.2).</item>
/// </list>
/// <para>
/// <b>Falha da carteira no laço (SEC-M4L-01, M4-T25).</b> No PostgreSQL, toda chamada de carteira/escrow pode lançar
/// (timeout, conexão caída, pool esgotado). O laço é global, então: (1) cada chamada tem poucas tentativas curtas
/// (<see cref="WalletAttempts"/>), com o timeout curto do ledger; (2) cada evento de um <c>TableUpdate</c> é tratado à
/// parte, e um que falha não derruba os seguintes; (3) um cash-out (ou o estorno de um buy-in incerto) que esgota as
/// tentativas põe o assento em <b>quarentena</b>: o jogador sai do registro e recebe <c>OnUnseated</c> na hora, o
/// assento fica bloqueado (o escrow ainda existe) e o cash-out é repetido <b>fora do laço</b>, com a mesma chave, até
/// dar certo (<see cref="QuarantineBackoffMs"/>). A <c>INV-02-LEDGER</c> da mesa segue valendo, contando o que está em voo
/// (SEC-M4L2-07), e a quarentena que passa de <see cref="HeldSeatAlertMs"/> vira alerta (<see cref="LongHeldSeats"/>). Uma repetição que volta como replay depois de uma
/// tentativa que lançou é o efeito da própria tentativa (commit com a resposta perdida), não um replay de outra operação.
/// </para>
/// <para>
/// <b>Reação à violação da INV-02 (04 A7, M4-T20, D-079).</b> INV-02 da mesa, <c>INV-02-LEDGER</c>, cash-out recusado pela
/// carteira (SEC-T8-03) e estorno de recompra recusado (SEC-T8-07) <b>suspendem</b> a mesa (<see cref="SuspendAsync"/>):
/// sem mão nova nem dinheiro novo, escrow congelado e todo cash-out dela pago pelo escrow do assento
/// (<see cref="RefundEscrowAsync"/>), como um crash recovery de uma mesa só. Alerta: <see cref="IntegrityLog"/> (4401–4404).
/// </para>
/// <para>
/// <b>Mesa lenta (P-08, SEC-T8-04).</b> O laço espera uma mesa no máximo <see cref="MatchmakingOptions.TableWaitMs"/>
/// (<see cref="AskTableAsync"/>). A desistência é atômica (<see cref="TableClaim"/>): ou a mesa pegou o comando, ou ele está
/// cancelado e nunca será aplicado, então o estorno de um débito não cria fichas. Depois da 1ª desistência a mesa fica
/// <see cref="Slot.Stalled"/>: nada mais espera por ela, nem é debitado, até ela responder a uma sonda. O que não pode ser
/// cancelado (drain, saída dos bots) fica na fila dela e o laço segue (<see cref="PostToTableAsync"/>). A mesa que trava
/// <b>aplicando</b> um comando é esperada sem prazo, com alerta (<see cref="AwaitApplyingAsync"/>, P-362).
/// </para>
/// <para>
/// <b>Trava de instância perdida (SEC-M4L2-06, D-167).</b> Sem a trava, outra api pode ter subido e devolvido os escrows
/// destas mesas. Todo débito (entrada direta ou pela fila, bot, recompra do humano e do bot) confere a trava no banco antes
/// (<see cref="ConfirmLeaseAsync"/>) e depois (<see cref="SameLeaseAsync"/>): perdida antes, recusa sem debitar; perdida
/// durante, estorna e não entrega as fichas à mesa. A recusa é <c>SERVER_DRAINING</c>, mas não é o modo drain: acaba quando a
/// trava é retomada, a fila e as mesas ficam, e cash-out, estorno, quarentena e gravação de mão seguem. A devolução de escrow
/// órfão também exige a trava: é ela que garante que a mesa do órfão está morta.
/// </para>
/// </summary>
public sealed partial class Matchmaker : IAsyncDisposable, IPrivateTables
{
    /// <summary>Espera, desde o 1º humano sentado, antes de completar a mesa com bots (03 §2.2, §4 passo 4).</summary>
    public const long BotFillDelayMs = 3_000;

    /// <summary>Tentativas de uma chamada de carteira/escrow dentro do laço (SEC-M4L-01).</summary>
    public const int WalletAttempts = 3;

    /// <summary>Espera entre as tentativas dentro do laço (curta: o laço é global).</summary>
    private static readonly int[] InLoopRetryDelaysMs = [50, 200];

    /// <summary>Espera entre as repetições de um cash-out em quarentena, fora do laço (a última se repete).</summary>
    public static readonly long[] QuarantineBackoffMs = [1_000, 2_000, 5_000, 10_000, 30_000];

    /// <summary>
    /// Teto de cada leitura da rodada da regravação do escrow atrasado no laço (P-201, SEC-R128-01): uma tentativa só, curta.
    /// Passou do teto, a rodada falha (a leitura não tem efeito) e a mesa tenta de novo na próxima; o laço global não fica
    /// esperando o banco. A gravação não tem esse teto (só o do ledger, 5 s): abandonada, ela poderia gravar depois.
    /// </summary>
    public const int CatchUpRoundReadTimeoutMs = 500;

    /// <summary>
    /// Um assento em quarentena (ou retido) por mais que isto vira alerta (<see cref="LongHeldSeats"/>, SEC-M4L2-07): o mesmo
    /// limite de 5 min de 04 A7.4.
    /// </summary>
    public const long HeldSeatAlertMs = 300_000;

    /// <summary>Espera para tentar de novo o preenchimento com bots recusado por falta da trava de instância.</summary>
    private const long LeaseRetryMs = 2_000;

    /// <summary>Tentativas de sortear um id de mesa que o banco ainda não conhece (SEC-M4L-02).</summary>
    private const int TableIdAttempts = 8;

    private readonly MatchmakerServices _s;
    private readonly ILogger _log;
    private readonly IMatchmakingListener _listener;
    private readonly bool _excludeNetwork;
    private readonly long _tableWaitMs;
    private readonly Dictionary<string, RoomConfig> _rooms;
    private readonly Channel<Message> _inbox;
    private readonly Task _loop;

    // Estado abaixo: só a thread do leitor da fila toca (sem locks).
    private readonly Dictionary<string, Slot> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queued> _queue = new(StringComparer.Ordinal);

    /// <summary>Chave de recompra → desfecho "estorno pendente" (recompra incerta, P-94/C3; 03 §5 regra 7).</summary>
    private readonly Dictionary<string, PendingRebuy> _pendingRebuys = new(StringComparer.Ordinal);

    /// <summary>
    /// Todo id de mesa que este processo já criou, inclusive das encerradas (P-402): só o escrow de uma mesa <b>fora</b> daqui é
    /// órfão de outro processo. Não encolhe: são ~100 bytes por mesa e o processo reinicia a cada deploy.
    /// </summary>
    private readonly HashSet<string> _ownTables = new(StringComparer.Ordinal);
    private long _tableSequence;
    private bool _draining;
    private int _disposed;
    private readonly long _startedAtMs;

    public Matchmaker(MatchmakerServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(services.Economy);
        ArgumentNullException.ThrowIfNull(services.BotProfileWeights);
        ArgumentNullException.ThrowIfNull(services.Wallet);
        ArgumentNullException.ThrowIfNull(services.Escrow);
        ArgumentNullException.ThrowIfNull(services.Registry);
        ArgumentNullException.ThrowIfNull(services.TableServices);
        ArgumentNullException.ThrowIfNull(services.Names);
        ArgumentNullException.ThrowIfNull(services.Rng);
        services.PrivateTables?.Validate();

        _s = services;
        _log = services.TableServices.Logger ?? NullLogger.Instance;
        _listener = services.Listener ?? NullMatchmakingListener.Instance;
        var options = services.Options ?? new MatchmakingOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TableWaitMs, 1);
        _excludeNetwork = options.ExcludeSameNetwork;
        _tableWaitMs = options.TableWaitMs;
        _rooms = services.Economy.Rooms.ToDictionary(r => r.Tier, StringComparer.Ordinal);
        _startedAtMs = services.TableServices.Clock.NowMs;
        _inbox = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _loop = Task.Run(RunAsync);
    }

    public TableRegistry Registry => _s.Registry;

    /// <summary>Termina quando a fila é fechada por <see cref="DisposeAsync"/> e esvaziada.</summary>
    public Task Completion => _loop;

    /// <summary>
    /// <c>JoinMatchmaking</c> (03 §3.3, §4). Erros: <c>INVALID_BUYIN</c> (tier desconhecido ou fora de
    /// <c>[min,max]</c>), <c>INSUFFICIENT_BALANCE</c>, <c>ALREADY_SEATED</c> (sentado ou na fila).
    /// </summary>
    public Task<JoinResult> JoinAsync(JoinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Player);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Player.UserId);
        ArgumentNullException.ThrowIfNull(request.Tier);
        return Ask<JoinResult>(reply => new JoinMessage(request, reply));
    }

    /// <summary><c>CancelMatchmaking</c>: sai da fila. Não está na fila → <c>ALREADY_SEATED</c> se sentado, senão <c>NOT_SEATED</c>.</summary>
    public Task<MatchmakingResult> CancelAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Ask<MatchmakingResult>(reply => new CancelMessage(userId, reply));
    }

    /// <summary><c>LeaveTable</c> pelo usuário. O cash-out para a carteira acontece ao processar o <c>PlayerRemoved</c>.</summary>
    public Task<MatchmakingResult> LeaveAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Ask<MatchmakingResult>(reply => new LeaveMessage(userId, reply));
    }

    /// <summary>
    /// <c>LeaveSettledHand</c> (D-305): sai só se <paramref name="handId"/> é a mão liquidada e ainda não limpa da mesa. Com a
    /// mão em curso dá <c>WRONG_PHASE</c>, e com outra mão <c>STALE_TURN</c>; nunca desiste de uma mão.
    /// </summary>
    public Task<MatchmakingResult> LeaveSettledHandAsync(string userId, string tableId, string playerId, Guid handId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Ask<MatchmakingResult>(reply => new LeaveSettledHandMessage(userId, tableId, playerId, handId, reply));
    }

    /// <summary>
    /// <c>Rebuy</c> (03 §3.3, 01 §8): debita a carteira para o escrow e só então manda a recompra à mesa;
    /// recusa da mesa desfaz o débito. Recompra precisa passar por aqui (nunca direto no <see cref="TableActor"/>),
    /// senão a mesa criaria fichas sem débito.
    /// <para>
    /// <paramref name="commandId"/> (o <c>commandId</c> do hub, M4-T18) vira a chave <see cref="RebuyKey"/>, montada aqui
    /// (C1: nunca de texto livre, nunca nula), e vale para a operação inteira, presa a <c>(userId, mesa, assento, valor)</c>:
    /// repetir devolve o desfecho gravado (aplicada ou a recusa da mesa) sem débito novo e sem mandar nada à mesa, sem prazo
    /// (inclusive depois da janela de 60 s do hub ou de reconectar); a mesma chave com outro conteúdo dá
    /// <c>INVALID_AMOUNT</c> (SEC-T8-01). Recompra incerta (débito ou estorno sem resposta): ver <see cref="UncertainRebuys"/>.
    /// </para>
    /// </summary>
    public Task<MatchmakingResult> RebuyAsync(string userId, long amount, Guid commandId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (commandId == Guid.Empty)
            throw new ArgumentException("Recompra de cliente sem commandId (C1 da M4-T18).", nameof(commandId));
        var key = RebuyKey(userId, commandId);
        return Ask<MatchmakingResult>(reply => new RebuyMessage(userId, amount, key, reply));
    }

    /// <summary>
    /// Chave da recompra no ledger (03 §5 regra 5, C1): <c>rebuy:{userId}:{commandId:D}</c>. O <c>commandId</c> tem
    /// formato fixo no fim, então a chave é injetiva por usuário mesmo com <c>:</c> no <c>userId</c> (SEC-T8-08 a).
    /// </summary>
    public static string RebuyKey(string userId, Guid commandId) => $"rebuy:{userId}:{commandId:D}";

    /// <summary>
    /// Devolve o escrow que um processo morto deixou para este usuário (P-402), para quem é recusado por causa dele fora do
    /// matchmaking (P-417: a sessão de anúncio). <c>true</c> se devolveu. Escrow de uma mesa <b>deste</b> processo (sentado, em
    /// quarentena, mesa suspensa, buy-in em voo) nunca é tocado e dá <c>false</c>. Passa pelo laço, como o pedido de mesa.
    /// </summary>
    public Task<bool> ReturnOrphanEscrowAsync(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        return Ask<bool>(reply => new ReturnOrphanMessage(userId, reply));
    }

    /// <summary>Servidor em drain (03 §9): sem novos assentos.</summary>
    public bool IsDraining => Volatile.Read(ref _drainingFlag);

    /// <summary>
    /// Hora (epoch ms UTC, relógio do servidor) em que este Matchmaker nasceu: um por processo da api. Os contadores abaixo
    /// valem desde ela; o monitor (<c>infra/monitor/integrity-watch.sh</c>) a usa para saber de um reinício sem adivinhar
    /// pelos números (SEC-R127-01, P-204).
    /// </summary>
    public long StartedAtMs => _startedAtMs;

    private long _conservationViolations;

    /// <summary>
    /// Gatilho 1 de 04 A7.1 acumulado desde o boot (P-192): soma das violações da INV-02 de todas as mesas
    /// (<see cref="TableActor.ConservationViolations"/>), inclusive das já encerradas. Sempre 0. O total por mesa ativa
    /// cai quando a mesa suspensa fecha; este não cai. Atualizado no laço a cada lote da mesa e no encerramento dela.
    /// </summary>
    public long ConservationViolations => Volatile.Read(ref _conservationViolations);

    private long _ledgerViolations;

    /// <summary>
    /// Fins de mão em que a conferência mesa × ledger × escrow (<c>INV-02-LEDGER</c>, SEC-T8-02) falhou desde a
    /// criação. Sempre 0; diferente disso é bug crítico (regra de ouro 6): alerta 4401 e a mesa é suspensa (04 A7).
    /// </summary>
    public long LedgerViolations => Volatile.Read(ref _ledgerViolations);

    private long _suspendedTables;

    /// <summary>Mesas suspensas desde a criação (04 A7.2; sempre 0, diferente disso é bug crítico e já saiu como 4402).</summary>
    public long SuspendedTables => Volatile.Read(ref _suspendedTables);

    private long _cashOutRefusals;

    /// <summary>
    /// Cash-outs (e devoluções de escrow) que a carteira <b>recusou</b> (SEC-T8-03, gatilho 3 de 04 A7.1): sempre 0. Cada um
    /// suspende a mesa e devolve o escrow do assento com a chave <c>{chave}:e</c>, em vez de deixar o escrow órfão.
    /// </summary>
    public long CashOutRefusals => Volatile.Read(ref _cashOutRefusals);

    private long _cashOutReplays;

    /// <summary>
    /// Cash-outs que voltaram como replay já na 1ª tentativa (SEC-M4L-02): a chave já existia no banco, de outra operação.
    /// Sempre 0; diferente disso é bug crítico (log <c>Critical</c>). O assento é liberado por um cash-out com chave nova.
    /// </summary>
    public long CashOutReplays => Volatile.Read(ref _cashOutReplays);

    private long _uncertainBuyIns;

    /// <summary>
    /// Buy-ins (humano ou bot) que voltaram como replay depois de uma tentativa que lançou (SEC-M4L2-01): incertos, porque
    /// o replay pode ser do commit da própria tentativa ou de uma operação antiga com a mesma chave. Ninguém senta: o escrow
    /// (se existir) volta pela chave <c>revert:</c> e o pedido é recusado. Raro (falha transitória da carteira); um número
    /// que cresce é falha da carteira recorrente ou tentativa de repetir chave antiga. Conta também o replay <b>não</b>
    /// <c>Ok</c> (SEC-FX-01, P-138: chave de outra conta, recusa gravada), que não debita nada: é sinal de observação, não
    /// de perda de fichas (04 A7.4).
    /// </summary>
    public long UncertainBuyIns => Volatile.Read(ref _uncertainBuyIns);

    private long _uncertainRebuys;

    /// <summary>
    /// Recompras incertas desde a criação (P-94, C3 da M4-T18, D-075; 03 §5 regra 7): o débito esgotou as tentativas (pode
    /// ter sido gravado sem resposta), ou a mesa recusou e o estorno esgotou as tentativas ou voltou com erro. A mesa não
    /// recebe nada; a chave fica com o desfecho "estorno pendente" (repetir devolve a recusa, nunca "aplicada", e não
    /// debita de novo). Sem resposta, o assento fica retido até o estorno, repetido fora do laço, responder: o stack dele
    /// não vai ao escrow, nova recompra nele é recusada e o cash-out espera. Raro; um número que cresce é carteira instável.
    /// </summary>
    public long UncertainRebuys => Volatile.Read(ref _uncertainRebuys);

    /// <summary>Assentos retidos agora por uma recompra incerta esperando o estorno (P-94).</summary>
    public int RetainedSeats => Volatile.Read(ref _retained);

    private int _retained;

    private int _quarantined;

    /// <summary>Assentos em quarentena agora (cash-out ou estorno esperando a carteira voltar, SEC-M4L-01).</summary>
    public int QuarantinedSeats => Volatile.Read(ref _quarantined);

    private long _longHeldSeats;

    /// <summary>
    /// Assentos que passaram <see cref="HeldSeatAlertMs"/> em quarentena ou retidos, desde a criação (SEC-M4L2-07, D-167). Uma
    /// vez por cash-out, estorno ou recompra parada. Só sobe: o monitor alerta quando ela sobe, sem se confundir com
    /// quarentenas curtas em sequência, que também deixam <see cref="QuarantinedSeats"/> &gt; 0.
    /// </summary>
    public long LongHeldSeats => Volatile.Read(ref _longHeldSeats);

    private long _tableTimeouts;

    /// <summary>
    /// Vezes em que uma mesa não respondeu ao Matchmaker em <see cref="MatchmakingOptions.TableWaitMs"/> (P-08). Uma por
    /// travamento, não por comando. Nenhuma ficha está em risco; um número que cresce é mesa ou processo sobrecarregado.
    /// </summary>
    public long TableTimeouts => Volatile.Read(ref _tableTimeouts);

    private bool _drainingFlag;

    /// <summary>
    /// Modo drain (03 §9): recusa novos assentos (<c>SERVER_DRAINING</c>), solta a fila e manda cada mesa encerrar no
    /// próximo <c>HandCleanup</c> (cash-out de todos pelos eventos). Idempotente. Devolve quantas mesas estavam ativas.
    /// </summary>
    public Task<int> DrainAsync() => Ask<int>(reply => new DrainMessage(reply));

    /// <summary>Espera o Matchmaker processar tudo o que já está na fila (testes, drenagem).</summary>
    public Task SyncAsync() => Ask<bool>(reply => new SyncMessage(reply));

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _inbox.Writer.TryComplete();
        await _loop.ConfigureAwait(false);

        foreach (var slot in _tables.Values.ToList())
        {
            slot.FillTimer?.Dispose();
            CancelStallTimer(slot);
            await slot.Actor.DisposeAsync().ConfigureAwait(false);
        }
        _tables.Clear();
    }

    private Task<T> Ask<T>(Func<TaskCompletionSource<T>, Message> create)
    {
        var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _inbox.Writer.TryWrite(create(reply))
            ? reply.Task
            : Task.FromException<T>(new ObjectDisposedException(nameof(Matchmaker)));
    }

    private void Post(Message message) => _inbox.Writer.TryWrite(message);

    // ---------------------------------------------------------------- leitor único

    private async Task RunAsync()
    {
        await foreach (var message in _inbox.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await HandleAsync(message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Matchmaker: falha ao processar {Message}", message.GetType().Name);
                message.Fail(ex);
            }
        }
    }

    private async Task HandleAsync(Message message)
    {
        switch (message)
        {
            case JoinMessage m:
                m.Reply.TrySetResult(await JoinCoreAsync(m.Request).ConfigureAwait(false));
                break;
            case CancelMessage m:
                m.Reply.TrySetResult(Cancel(m.UserId));
                break;
            case LeaveSettledHandMessage m:
                m.Reply.TrySetResult(await LeaveSettledHandCoreAsync(m).ConfigureAwait(false));
                break;
            case LeaveMessage m:
                m.Reply.TrySetResult(await LeaveCoreAsync(m.UserId).ConfigureAwait(false));
                break;
            case RebuyMessage m:
                m.Reply.TrySetResult(await RebuyCoreAsync(m.UserId, m.Amount, m.Key).ConfigureAwait(false));
                break;
            case ReturnOrphanMessage m:
                m.Reply.TrySetResult(await RefundOrphanEscrowAsync(m.UserId).ConfigureAwait(false));
                break;
            case UpdateMessage m:
                await OnTableUpdateAsync(m.Update).ConfigureAwait(false);
                break;
            case FillDueMessage m:
                if (_tables.TryGetValue(m.TableId, out var slot))
                {
                    slot.FillTimer = null;
                    await ReviewAsync(slot).ConfigureAwait(false);
                }
                break;
            case SwapDoneMessage m:
                await OnSwapDoneAsync(m).ConfigureAwait(false);
                break;
            case QuarantineDoneMessage m:
                await OnQuarantineDoneAsync(m).ConfigureAwait(false);
                break;
            case RetentionDoneMessage m:
                await OnRetentionDoneAsync(m).ConfigureAwait(false);
                break;
            case CatchUpDueMessage m:
                await OnCatchUpDueAsync(m).ConfigureAwait(false);
                break;
            case SeatHeldMessage m:
                OnSeatHeld(m);
                break;
            case TableBackMessage m:
                await OnTableBackAsync(m).ConfigureAwait(false);
                break;
            case TableDisposedMessage m:
                CountConservationViolations(m.Slot);
                break;
            case DrainMessage m:
                m.Reply.TrySetResult(await DrainCoreAsync().ConfigureAwait(false));
                break;
            case StartPrivateMessage m:
                m.Reply.TrySetResult(await StartPrivateCoreAsync(m.Start).ConfigureAwait(false));
                break;
            case RemoveAfterHandMessage m:
                m.Reply.TrySetResult(await RemoveAfterHandCoreAsync(m.TableId, m.UserId).ConfigureAwait(false));
                break;
            case StopPrivateMessage m:
                m.Reply.TrySetResult(await StopPrivateCoreAsync().ConfigureAwait(false));
                break;
            case PrivateStallDueMessage m:
                await OnPrivateStallDueAsync(m).ConfigureAwait(false);
                break;
            case SyncMessage m:
                m.Reply.TrySetResult(true);
                break;
        }
    }

    private async Task<int> DrainCoreAsync()
    {
        _draining = true;
        Volatile.Write(ref _drainingFlag, true);
        foreach (var (user, _) in _queue.ToList())
        {
            DequeueUser(user, out _);
            _listener.OnQueueFailed(user, ErrorCodes.ServerDraining);
        }
        // O drain vai para todas as mesas antes de esperar qualquer uma: uma mesa lenta não atrasa a saída das outras.
        var drains = new List<(Slot Slot, Task Drain)>();
        foreach (var slot in _tables.Values.ToList())
        {
            slot.FillTimer?.Dispose();
            slot.FillTimer = null;
            CancelStallTimer(slot);
            if (slot.Private is { } priv) priv.EndReason ??= PrivateEndReason.Stopped;
            slot.Swap = null;
            slot.Closing = true; // sem bots novos; a mesa é destruída quando o último assento esvaziar
            drains.Add((slot, slot.Actor.DrainAsync()));
        }
        await CompletesInTimeAsync(Task.WhenAll(drains.Where(d => !d.Slot.Stalled).Select(d => d.Drain))).ConfigureAwait(false); // uma espera para todas
        foreach (var (slot, drain) in drains)
        {
            if (!drain.IsCompleted) MarkStalled(slot, "drain");
            _ = drain.Exception; // mesa já encerrada: nada a fazer
            if (slot.Seats.All(o => o is null)) await DestroyAsync(slot).ConfigureAwait(false);
        }
        _log.LogWarning("Matchmaker: modo drain ligado ({Tables} mesas)", _tables.Count);
        return _tables.Count;
    }

    // ---------------------------------------------------------------- entrada (03 §4 passos 1–3)

    private async Task<JoinResult> JoinCoreAsync(JoinRequest r)
    {
        if (_draining)
            return JoinResult.Rejected(ErrorCodes.ServerDraining);
        if (!_rooms.TryGetValue(r.Tier, out var room) || r.BuyIn < room.MinBuyIn || r.BuyIn > room.MaxBuyIn)
            return JoinResult.Rejected(ErrorCodes.InvalidBuyIn);

        var user = r.Player.UserId;
        if (_s.Registry.TryGetSeat(user, out _) || _queue.ContainsKey(user) || IsAtAnyTable(user))
            return JoinResult.Rejected(ErrorCodes.AlreadySeated);
        if (LeaseLost)
            return JoinResult.Rejected(ErrorCodes.ServerDraining); // SEC-M4L2-06; antes do saldo, que pode depender de um órfão

        var needed = Math.Max(r.BuyIn, room.MinBalance);
        var balance = await _s.Wallet.GetBalanceAsync(user).ConfigureAwait(false);
        // P-402: o que falta no saldo pode estar num escrow órfão; sem isto ele nem chegaria ao buy-in que o descobre.
        if (balance < needed && await RefundOrphanEscrowAsync(user).ConfigureAwait(false))
            balance = await _s.Wallet.GetBalanceAsync(user).ConfigureAwait(false);
        if (balance < needed)
            return JoinResult.Rejected(ErrorCodes.InsufficientBalance);

        return await PlaceAsync(r, room).ConfigureAwait(false);
    }

    private bool IsAtAnyTable(string userId) =>
        _tables.Values.Any(t =>
            t.Seats.Any(o => o is Human { Left: false } h && h.Player.UserId == userId
                          || o is Reserved res && res.Player.UserId == userId
                          || o is Quarantined q && q.UserId == userId)
            || t.Quarantine.Values.Any(q => q.UserId == userId)
            || t.Retained.Values.Any(r => r.Removal is not null && r.UserId == userId));

    private bool IsQuarantined(string userId) =>
        _tables.Values.Any(t =>
            t.Seats.Any(o => o is Quarantined q && q.UserId == userId)
            || t.Quarantine.Values.Any(q => q.UserId == userId)
            || t.Retained.Values.Any(r => r.Removal is not null && r.UserId == userId));

    private bool IsSeatedOrReserved(string userId) =>
        _s.Registry.TryGetSeat(userId, out _)
        || _queue.ContainsKey(userId)
        || _tables.Values.Any(t => t.Seats.Any(o =>
            o is Human { Left: false } h && h.Player.UserId == userId
            || o is Reserved res && res.Player.UserId == userId));

    private async Task<JoinResult> PlaceAsync(JoinRequest r, RoomConfig room)
    {
        if (_draining || LeaseLost)
            return JoinResult.Rejected(ErrorCodes.ServerDraining);
        var network = Network(r.Player);
        var eligible = _tables.Values
            .Where(t => !t.IsPrivate && t.Room.Tier == room.Tier && !t.Closing && !t.Stalled && !Conflicts(t, r.Player, network))
            .ToList();

        var withSeat = eligible.Where(t => t.FreeSeats > 0)
            .OrderByDescending(t => t.Humans).ThenBy(t => t.FreeSeats).ThenBy(t => t.Sequence)
            .FirstOrDefault();
        if (withSeat is not null)
            return await SeatHumanAsync(withSeat, withSeat.FirstFreeSeat, r).ConfigureAwait(false);

        // 03 §4 passo 5: mesa cheia com bot → fila; o bot sai no próximo HandCleanup.
        var swap = eligible.Where(t => t.Swap is null && t.Seats.Any(o => o is Bot { Left: false }))
            .OrderByDescending(t => t.Humans).ThenBy(t => t.Sequence)
            .FirstOrDefault();
        if (swap is not null)
        {
            RequestSwap(swap, r, network);
            return JoinResult.Queued();
        }

        var created = await CreateTableAsync(room).ConfigureAwait(false);
        var result = await SeatHumanAsync(created, created.FirstFreeSeat, r).ConfigureAwait(false);
        if (!result.Ok)
            await ReviewAsync(created).ConfigureAwait(false); // ninguém sentou: a mesa é destruída
        return result;
    }

    /// <summary>Outro jogador (sentado, reservado ou na fila da mesa) do mesmo aparelho ou da mesma rede.</summary>
    private bool Conflicts(Slot table, MatchmakingPlayer player, string? network)
    {
        foreach (var o in table.Seats)
        {
            if (o is Human { Left: false } h && SameOrigin(h.Player, h.Network, player, network)) return true;
            if (o is Reserved r && SameOrigin(r.Player, r.Network, player, network)) return true;
        }
        return table.Swap?.User is { } q && SameOrigin(q.Request.Player, q.Network, player, network);
    }

    private bool SameOrigin(MatchmakingPlayer a, string? networkA, MatchmakingPlayer b, string? networkB) =>
        a.SharesDeviceWith(b)
        || (_excludeNetwork && networkA is not null && networkA == networkB);

    private static string? Network(MatchmakingPlayer player) => NetworkPrefix.Of(player.RemoteIp);

    /// <summary>
    /// Cria a mesa com um id novo também para o banco (SEC-M4L-02): o id vai nas chaves de cash-out e de bot, e um id de
    /// outro boot repetiria chaves já gravadas. Nada foi reservado ainda, então uma falha da carteira aqui só recusa o pedido.
    /// </summary>
    private async Task<Slot> CreateTableAsync(RoomConfig room)
    {
        string id;
        for (var attempt = 1; ; attempt++)
        {
            id = _s.TableIdFactory?.Invoke() ?? "t" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
            if (_tables.ContainsKey(id)) continue;
            var candidate = id;
            var used = await AttemptAsync("conferência do id de mesa", id, () => _s.Escrow.IsTableIdUsedAsync(candidate)).ConfigureAwait(false);
            if (!used.Value) break;
            _log.LogWarning("Matchmaker: id de mesa {TableId} já existe no banco (outro boot); sorteando outro", id);
            if (attempt >= TableIdAttempts)
                throw new InvalidOperationException($"Matchmaker: {TableIdAttempts} ids de mesa seguidos já existiam no banco.");
        }

        var sink = new MatchmakerSink(this, _s.TableServices.Sink, _log);
        var actor = new TableActor(id, new TableConfig(room.Ante, room.MinBuyIn, room.MaxBuyIn), _s.TableServices with { Sink = sink });
        var slot = new Slot(id, room, actor, ++_tableSequence);
        _tables.Add(id, slot);
        _ownTables.Add(id);
        _s.Registry.AddTable(id, room.Tier, actor);
        _log.LogInformation("Matchmaker: mesa {TableId} criada ({Tier})", id, room.Tier);
        return slot;
    }

    /// <summary>03 §4 passo 3: reserva, buy-in atômico (carteira → escrow), senta; falha libera a reserva.</summary>
    private async Task<JoinResult> SeatHumanAsync(Slot slot, int seat, JoinRequest r)
    {
        if (slot.Stalled)
            return JoinResult.Rejected(ErrorCodes.ServerDraining); // P-08: nem debita para uma mesa que não responde
        if (await ConfirmLeaseAsync().ConfigureAwait(false) is not { } lease)
            return JoinResult.Rejected(ErrorCodes.ServerDraining); // SEC-M4L2-06: sem a trava, sem débito
        var player = r.Player;
        var network = Network(player);
        var playerId = NewPlayerId(slot);
        slot.Seats[seat] = new Reserved(player, network);

        // P-136 (D-074, SEC-FX-03): a chave é só do servidor, com nonce novo a cada pedido; nada do cliente entra nela.
        var key = $"buyin:{slot.Id}:{seat}:{_s.BuyInNonceFactory?.Invoke() ?? Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        var request = new BuyInRequest(slot.Id, seat, slot.Room.Tier, EscrowOwner.User(player.UserId), r.BuyIn, key);
        var revert = CashOutRequest.RevertOf(request);
        WalletResult buyIn;
        bool uncertain;
        try
        {
            (buyIn, uncertain) = await BuyInWalletAsync("buy-in", request).ConfigureAwait(false);
            // P-402: escrow órfão de outro processo. Devolvido, o mesmo buy-in é tentado uma vez mais (a recusa não gravou a chave).
            if (buyIn is { Ok: false, Replayed: false, Code: ErrorCodes.AlreadySeated }
                && await RefundOrphanEscrowAsync(player.UserId).ConfigureAwait(false))
                (buyIn, uncertain) = await BuyInWalletAsync("buy-in", request).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            // Incerto: o débito pode ter sido gravado (commit sem resposta) ou ainda estar em voo. O estorno vai para fora do
            // laço e espera o commit em voo; sem débito, ele volta NOT_SEATED, a chave fica recusada (um buy-in atrasado não
            // debita, P-137) e o assento é liberado. O pedido falha como antes (erro genérico do hub).
            Quarantine(slot, seat, revert, "estorno do buy-in incerto", userId: player.UserId);
            throw;
        }
        if (uncertain)
        {
            // SEC-M4L2-01: com o nonce do servidor (P-136) o replay é quase certamente o commit da própria tentativa, mas a
            // regra continua (defesa em profundidade, D-074): nunca senta; o estorno credita só se o escrow existir (commit
            // desta vez) e libera o assento (ou quarentena).
            await RefundAsync(slot, seat, revert, "estorno do buy-in incerto", userId: player.UserId).ConfigureAwait(false);
            return JoinResult.Rejected(ErrorCodes.ServerDraining);
        }
        if (!buyIn.Ok || buyIn.Replayed)
        {
            // Replay (chave de buy-in já usada): o débito daquela vez já foi para um escrow (e talvez já voltou num
            // cash-out). Sentar de novo criaria fichas sem débito, como na recompra (SEC-T8-01).
            slot.Seats[seat] = null;
            return JoinResult.Rejected(buyIn.Ok ? ErrorCodes.AlreadySeated : buyIn.Code ?? ErrorCodes.InsufficientBalance);
        }

        if (!await SameLeaseAsync(lease).ConfigureAwait(false))
        {
            // SEC-M4L2-06: a trava caiu durante o débito. Outra api pode já ter devolvido este escrow (o estorno volta
            // NOT_SEATED) ou não o ter visto (o estorno paga): nos dois casos ele volta uma vez só, e ninguém senta.
            await RefundAsync(slot, seat, revert, "estorno do buy-in sem a trava de instância", userId: player.UserId).ConfigureAwait(false);
            return JoinResult.Rejected(ErrorCodes.ServerDraining);
        }

        var sit = await SeatHumanAsync(slot, seat, playerId, player, r.BuyIn, privateTable: false).ConfigureAwait(false);
        if (sit is not { Ok: true })
        {
            // A mesa recusou (não deveria: o Matchmaker é quem reserva), foi encerrada ou não respondeu (P-08: o SitDown está
            // cancelado, ela nunca o aplica). Devolve o buy-in.
            await RefundAsync(slot, seat, revert, "estorno do buy-in", userId: player.UserId).ConfigureAwait(false);
            return JoinResult.Rejected(sit?.Code ?? ErrorCodes.ServerDraining);
        }

        slot.Seats[seat] = new Human(playerId, player, network, Left: false);
        slot.PendingBuyIns[seat] = r.BuyIn;
        slot.Escrowed[seat] = [(0, r.BuyIn)]; // o buy-in cria o escrow com hand_number 0
        _s.Registry.SetSeat(slot.Id, new RegisteredSeat(seat, playerId, IsBot: false, player.UserId, player.DisplayName));
        if (slot.FirstHumanAtMs is null)
        {
            var now = _s.TableServices.Clock.NowMs;
            slot.FirstHumanAtMs = now;
            var id = slot.Id;
            slot.FillTimer = _s.TableServices.Clock.Schedule(now + BotFillDelayMs, () => Post(new FillDueMessage(id)));
        }

        var assignment = new SeatAssignment(player.UserId, player.DisplayName, slot.Id, slot.Room.Tier, seat, playerId);
        _listener.OnSeated(assignment);
        return JoinResult.Seated(assignment, slot.Actor.Current.StateVersion);
    }

    /// <summary>
    /// Único chamador de <see cref="TableActor.SitAsync"/> no servidor (P-68): só entra depois de o buy-in (público ou
    /// coletivo privado) ter sido debitado e conferido. Define o nome antes de sentar e devolve o resultado da mesa.
    /// </summary>
    private async Task<TableResult?> SeatHumanAsync(
        Slot slot, int seat, string playerId, MatchmakingPlayer player, long buyIn, bool privateTable)
    {
        if (privateTable) _s.Names.AssignPrivate(slot.Id, playerId, player.DisplayName);
        else _s.Names.Assign(slot.Id, playerId, player.DisplayName); // antes de sentar: a mesa projeta o PlayerSeated na hora
        var (sit, _) = await AskTableAsync(slot, privateTable ? "entrada privada" : "entrada",
            claim => slot.Actor.SitAsync(seat, playerId, buyIn, claim)).ConfigureAwait(false);
        if (sit is not { Ok: true })
            _s.Names.Release(slot.Id, playerId);
        return sit;
    }

    /// <summary>
    /// Escrow órfão (P-402, SEC-R180-01; 03 §5 regra 4): a api caiu com o COMMIT de um buy-in (ou de um fim de mão) em voo, e o
    /// crash recovery do boot seguinte rodou sem ele. O escrow do jogador ficou numa mesa que não existe mais. Devolve-o como o
    /// crash recovery: o stack persistido, lido sob a trava (SEC-R187-01), com a chave dele (<c>crash:{mesa}:{assento}:{mão}:{usuário}</c>). Só paga apagando o
    /// escrow, então repetir não paga duas vezes. Devolve se o escrow foi devolvido.
    /// <para>
    /// <b>Nunca</b> toca o escrow de uma mesa deste processo (<see cref="_ownTables"/>): viva, suspensa, em quarentena, com
    /// operação em andamento, ou já encerrada (escrow que a devolução da 04 A7 não conseguiu pagar já saiu no 4404 e fica para o
    /// boot). Mesa de outro processo está morta pela mesma garantia do crash recovery: a trava de instância única.
    /// </para>
    /// <para>
    /// No fim confere a mesa: o que sobra no ledger tem de ser o que ainda está em escrow (outros assentos). Diferente disso, ou
    /// sem resposta, 4404 da mesa, como no boot. Carteira sem resposta: nada muda, e o próximo pedido do jogador tenta de novo.
    /// </para>
    /// </summary>
    private async Task<bool> RefundOrphanEscrowAsync(string userId)
    {
        EscrowEntry orphan;
        try
        {
            var (found, _) = await AttemptAsync("busca de escrow órfão", userId, () => _s.Escrow.FindByUserAsync(userId)).ConfigureAwait(false);
            if (found is null || _ownTables.Contains(found.TableId))
                return false;
            orphan = found;
            var request = CashOutRequest.RefundOf(orphan);
            var key = request.IdempotencyKey;
            // SEC-M4L2-06: sem a trava, a mesa do "órfão" pode estar viva em outra api. Conferida a cada tentativa.
            var paid = await WalletAsync("devolução de escrow órfão", key, async () =>
                await ConfirmLeaseAsync().ConfigureAwait(false) is null
                    ? WalletResult.Fail(ErrorCodes.ServerDraining, 0)
                    : await _s.Wallet.CashOutAsync(request).ConfigureAwait(false)).ConfigureAwait(false);
            if (!paid.Ok || paid.Replayed)
            {
                _log.LogError("Matchmaker: escrow órfão {Key} de {Amount} não devolvido ({Code}, replay {Replayed}); fica para o " +
                    "próximo pedido ou para o crash recovery (P-402)", key, orphan.Stack, paid.Code, paid.Replayed);
                return false;
            }
            _log.LogWarning("Matchmaker: escrow órfão {Key} de {Amount} devolvido: a mesa {TableId} é de outro processo e o crash " +
                "recovery não o viu (P-402)", key, orphan.Stack, orphan.TableId);
        }
        catch (WalletUnavailableException)
        {
            return false; // já logado; pago ou não, o próximo pedido resolve com a mesma chave
        }

        try
        {
            var audit = (await AttemptAsync("ledger da mesa do escrow órfão", orphan.TableId,
                () => _s.Wallet.AuditTableAsync(orphan.TableId)).ConfigureAwait(false)).Value;
            if (audit.LedgerNet != audit.EscrowTotal)
                IntegrityLog.TableManualAdjust(_log, orphan.TableId, audit.LedgerNet - audit.EscrowTotal,
                    "escrow órfão devolvido (P-402) e o ledger da mesa não bate com o escrow que resta nela; o 4404 do crash " +
                    "recovery da mesma mesa, se houve, já pode incluir esta diferença");
        }
        catch (WalletUnavailableException)
        {
            IntegrityLog.TableNotAudited(_log, orphan.TableId, "escrow órfão devolvido (P-402) e a carteira não respondeu à conferência");
        }
        return true;
    }

    // ---------------------------------------------------------------- fila e troca bot → humano (passo 5)

    private void RequestSwap(Slot slot, JoinRequest r, string? network)
    {
        var botSeat = Array.FindIndex(slot.Seats, o => o is Bot { Left: false });
        var queued = new Queued(r, slot.Id, network);
        EnqueueUser(r.Player.UserId, queued);
        slot.Swap = new PendingSwap(botSeat) { User = queued };

        var id = slot.Id;
        slot.Actor.ReleaseBotAtCleanupAsync(botSeat).ContinueWith(
            t => Post(new SwapDoneMessage(id, botSeat, t.IsCompletedSuccessfully && t.Result)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _log.LogInformation("Matchmaker: humano na fila da mesa {TableId}; bot do assento {Seat} sai no cleanup", id, botSeat);
    }

    private MatchmakingResult Cancel(string userId)
    {
        if (DequeueUser(userId, out var q))
        {
            if (_tables.TryGetValue(q.TableId, out var slot) && slot.Swap is { } swap && swap.User == q)
                swap.User = null; // o bot sai mesmo assim; a vaga fica livre
            return MatchmakingResult.Success();
        }
        return MatchmakingResult.Fail(_s.Registry.TryGetSeat(userId, out _) ? ErrorCodes.AlreadySeated : ErrorCodes.NotSeated);
    }

    private async Task OnSwapDoneAsync(SwapDoneMessage m)
    {
        if (!_tables.TryGetValue(m.TableId, out var slot) || slot.Swap is not { } swap || swap.Seat != m.Seat)
            return;
        slot.Swap = null;
        var queued = swap.User;
        if (queued is not null)
            DequeueUser(queued.Request.Player.UserId, out _);

        if (m.Removed)
        {
            if (slot.Seats[m.Seat] is Reserved) slot.Seats[m.Seat] = null; // SeatFreed já chegou (ordem da fila)
            if (queued is not null)
            {
                var seatHere = slot.Seats[m.Seat] is null && !slot.Closing;
                await PlaceQueuedAsync(queued, () => seatHere
                    ? SeatHumanAsync(slot, m.Seat, queued.Request)
                    : RetryPlaceAsync(queued)).ConfigureAwait(false);
            }
            slot.Actor.ResumeStart();
            await ReviewAsync(slot).ConfigureAwait(false);
        }
        else if (queued is not null)
        {
            await PlaceQueuedAsync(queued, () => RetryPlaceAsync(queued)).ConfigureAwait(false);
        }
    }

    /// <summary>Senta quem estava na fila; falha (inclusive da carteira) avisa o usuário e não derruba a troca.</summary>
    private async Task PlaceQueuedAsync(Queued queued, Func<Task<JoinResult>> place)
    {
        JoinResult result;
        try { result = await place().ConfigureAwait(false); }
        catch (Exception ex)
        {
            _log.LogError(ex, "Matchmaker: falha ao sentar {UserId} vindo da fila", queued.Request.Player.UserId);
            result = JoinResult.Rejected(ErrorCodes.ServerDraining);
        }
        if (!result.Ok) _listener.OnQueueFailed(queued.Request.Player.UserId, result.ErrorCode!);
    }

    private Task<JoinResult> RetryPlaceAsync(Queued queued) =>
        _rooms.TryGetValue(queued.Request.Tier, out var room)
            ? PlaceAsync(queued.Request, room)
            : Task.FromResult(JoinResult.Rejected(ErrorCodes.InvalidBuyIn));

    // ---------------------------------------------------------------- saída e recompra

    /// <summary>
    /// <c>LeaveTable</c> condicional (M2-T8): só sai se o assento ainda é do <c>playerId</c> que o registro conhece. O
    /// cash-out vem depois, uma vez só, pelo <c>PlayerRemoved</c> (<see cref="OnPlayerRemovedAsync"/>).
    /// </summary>
    private async Task<MatchmakingResult> LeaveCoreAsync(string userId)
    {
        if (!_s.Registry.TryGetSeat(userId, out var a) || !_tables.TryGetValue(a.TableId, out var slot))
            return MatchmakingResult.Fail(ErrorCodes.NotSeated);
        var (r, timedOut) = await AskTableAsync(slot, "saída", claim => slot.Actor.LeaveAsync(a.Seat, a.PlayerId, claim)).ConfigureAwait(false);
        if (timedOut)
            return MatchmakingResult.Fail(ErrorCodes.WrongPhase); // P-08: cancelada, ele continua sentado; pode pedir de novo
        if (r is { Ok: true })
        {
            slot.Private?.LeftBeforeEnd.Add(a.PlayerId);
            return MatchmakingResult.Success(slot.Actor.Current.StateVersion);
        }
        return MatchmakingResult.Fail(r?.Code ?? ErrorCodes.NotSeated);
    }

    /// <summary>
    /// D-305: mesmo caminho e mesmo <see cref="TableClaim"/> da saída normal; mão, fase e ocupante são conferidos na fila da mesa.
    /// </summary>
    private async Task<MatchmakingResult> LeaveSettledHandCoreAsync(LeaveSettledHandMessage m)
    {
        if (!_s.Registry.TryGetSeat(m.UserId, out var a) || a.TableId != m.TableId || a.PlayerId != m.PlayerId
            || !_tables.TryGetValue(a.TableId, out var slot))
            return MatchmakingResult.Fail(ErrorCodes.NotSeated);
        try
        {
            var (r, timedOut) = await AskTableAsync(slot, "saída no intervalo",
                claim => slot.Actor.LeaveSettledHandAsync(a.Seat, a.PlayerId, m.HandId, claim)).ConfigureAwait(false);
            if (timedOut)
                return MatchmakingResult.Fail(ErrorCodes.WrongPhase); // P-08: cancelada, ele continua sentado
            if (r is { Ok: true })
            {
                slot.Private?.LeftBeforeEnd.Add(a.PlayerId);
                return MatchmakingResult.Success(slot.Actor.Current.StateVersion);
            }
            return MatchmakingResult.Fail(r?.Code ?? ErrorCodes.NotSeated);
        }
        catch (TableBusyException)
        {
            return MatchmakingResult.Fail(ErrorCodes.RateLimited); // teto da fila (P-03 b): a mesa não viu o pedido
        }
    }

    /// <summary>
    /// <c>Rebuy</c> (M2-T8): a mesa confere antes (sem efeito) e só então a carteira é debitada; assim a recompra comum
    /// recusada (<c>INVALID_AMOUNT</c>, <c>WRONG_PHASE</c>, CASH-02) não gera lançamento nem estorno no ledger.
    /// <para>
    /// SEC-T8-01: o desfecho gravado é consultado antes da pré-checagem, para a repetição devolver o mesmo desfecho mesmo
    /// que a mesa já esteja noutra fase. A chave da carteira é <see cref="RebuyKey"/> e o conteúdo (mesa, assento, valor)
    /// fica gravado com ela. Antes da carteira vem o desfecho "estorno pendente" desta chave, que só existe aqui (recompra
    /// incerta, P-94/C3): a carteira ainda pode dizer "débito feito" dela, e a resposta certa é a recusa. Recusa na
    /// pré-checagem não grava nada: a mesma chave pode ser tentada de novo (débito único, porque nada foi debitado).
    /// </para>
    /// </summary>
    private async Task<MatchmakingResult> RebuyCoreAsync(string userId, long amount, string key)
    {
        if (!_s.Registry.TryGetSeat(userId, out var a) || !_tables.TryGetValue(a.TableId, out var slot))
            return MatchmakingResult.Fail(ErrorCodes.NotSeated);
        if (amount <= 0)
            return MatchmakingResult.Fail(ErrorCodes.InvalidAmount);
        if (slot.Private is { } priv && priv.ServerRemovals.Contains(a.PlayerId))
            return MatchmakingResult.Fail(PrivateEntryCodes.EntryNotAllowed);

        var request = new TopUpRequest(a.TableId, a.Seat, amount, key) { PrivateTable = slot.IsPrivate };
        if (_pendingRebuys.TryGetValue(key, out var pending))
            return PendingOutcome(slot, request, pending);
        if (await _s.Wallet.FindTopUpAsync(request).ConfigureAwait(false) is { } recorded)
            return Replayed(slot, request, recorded);
        if (slot.SuspendedBy is not null)
            return MatchmakingResult.Fail(ErrorCodes.ServerDraining, ErrorReasons.TableSuspended); // 04 A7.2: sem dinheiro novo
        if (slot.Retained.ContainsKey(a.Seat))
            return MatchmakingResult.Fail(ErrorCodes.ServerDraining, ErrorReasons.RebuyPending); // outra, incerta, esperando o estorno

        var check = await CheckRebuyAsync(slot, a, amount).ConfigureAwait(false);
        if (check is not null)
            return MatchmakingResult.Fail(check);

        var r = await TopUpAndSubmitAsync(slot, a.PlayerId, request).ConfigureAwait(false);
        if (r.Ok)
            return MatchmakingResult.Success(slot.Actor.Current.StateVersion);
        // P-142: ficou incerta agora. O código é o que vai para a carteira; o motivo diz ao jogador o que houve.
        return MatchmakingResult.Fail(r.Code!, _pendingRebuys.ContainsKey(key) ? ErrorReasons.RebuyPending : null);
    }

    /// <summary>
    /// Repetição de uma recompra já processada: devolve o desfecho gravado e não manda nada à mesa. Aplicada → versão
    /// atual da mesa (o estado em qualquer versão a partir da que aplicou já inclui a recompra).
    /// </summary>
    private MatchmakingResult Replayed(Slot slot, TopUpRequest request, WalletResult recorded)
    {
        _log.LogInformation("Matchmaker: recompra {Key} repetida na mesa {TableId}: desfecho gravado ({Outcome})",
            request.IdempotencyKey, slot.Id, recorded.Ok ? "aplicada" : recorded.Code);
        return recorded.Ok
            ? MatchmakingResult.Success(slot.Actor.Current.StateVersion)
            : MatchmakingResult.Fail(recorded.Code ?? ErrorCodes.InvalidAmount);
    }

    /// <summary>
    /// Repetição de uma recompra incerta (P-94, C3): devolve a recusa guardada, nunca "aplicada", sem ir à carteira nem à
    /// mesa. Outro conteúdo com a mesma chave: <c>INVALID_AMOUNT</c>, como na carteira (SEC-T8-01).
    /// </summary>
    private MatchmakingResult PendingOutcome(Slot slot, TopUpRequest request, PendingRebuy pending)
    {
        var same = pending.Request with { IdempotencyKey = request.IdempotencyKey } == request;
        _log.LogWarning("Matchmaker: recompra {Key} repetida na mesa {TableId} com o estorno pendente: recusa {Code}",
            request.IdempotencyKey, slot.Id, same ? pending.Refusal : ErrorCodes.InvalidAmount);
        return same
            ? MatchmakingResult.Fail(pending.Refusal, ErrorReasons.RebuyPending)
            : MatchmakingResult.Fail(ErrorCodes.InvalidAmount);
    }

    /// <summary>
    /// Recompra: débito (carteira/banca → escrow) antes de a mesa aceitar; recusa desfaz. A mesa só aplica se o assento
    /// ainda é de <paramref name="playerId"/>. Até o <c>PlayerRebought</c> chegar pela fila, o valor fica em
    /// <c>PendingTopUps</c>: um <c>PotsAwarded</c> que chegue antes dele não inclui a recompra e a soma ao gravar o escrow.
    /// Débito sem resposta, ou estorno sem resposta ou com erro: recompra incerta (<see cref="Uncertain"/>, P-94/C3).
    /// </summary>
    private async Task<(bool Ok, string? Code)> TopUpAndSubmitAsync(Slot slot, string playerId, TopUpRequest request)
    {
        if (slot.Stalled)
            return (false, ErrorCodes.WrongPhase); // P-08: nem debita para uma mesa que não responde
        if (await ConfirmLeaseAsync().ConfigureAwait(false) is not { } lease)
            return (false, ErrorCodes.ServerDraining); // SEC-M4L2-06: nada gravado; a mesma chave vale depois
        WalletResult debit;
        try
        {
            debit = await WalletAsync("recompra", request.IdempotencyKey, () => _s.Wallet.TopUpAsync(request)).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            // P-94: o débito pode ter sido gravado (commit sem resposta). A mesa não recebe nada: o estorno decide, fora do laço.
            Uncertain(slot, request, ErrorCodes.ServerDraining, retain: true, "débito sem resposta");
            return (false, ErrorCodes.ServerDraining);
        }
        if (debit.Replayed)
        {
            // A chave já foi usada: nada foi debitado agora, então a mesa não pode aplicar nada (SEC-T8-01).
            _log.LogWarning("Matchmaker: recompra {Key} já processada; desfecho gravado devolvido sem ir à mesa {TableId}",
                request.IdempotencyKey, slot.Id);
            return (debit.Ok, debit.Code);
        }
        if (!debit.Ok)
            return (false, debit.Code);

        // SEC-M4L2-06: a trava caiu durante o débito → a mesa não recebe nada, e o débito segue como recusa: estorno.
        var leased = await SameLeaseAsync(lease).ConfigureAwait(false);
        // P-08: sem resposta no prazo, a recompra está cancelada na fila (a mesa nunca a aplica) e segue como recusa: estorno.
        var r = !leased ? null : (await AskTableAsync(slot, "recompra",
            claim => slot.Actor.RebuyAsync(request.Seat, playerId, request.Amount, claim)).ConfigureAwait(false)).Value;
        if (r is { Ok: true })
        {
            slot.PendingTopUps[request.Seat] = slot.PendingTopUps.GetValueOrDefault(request.Seat) + request.Amount;
            if (slot.Escrowed.TryGetValue(request.Seat, out var bases)) // o débito somou ao escrow em qualquer mão-base
                for (var i = 0; i < bases.Count; i++) bases[i] = (bases[i].Hand, bases[i].Stack + request.Amount);
            return (true, null);
        }

        var refusal = r?.Code ?? (leased ? ErrorCodes.WrongPhase : ErrorCodes.ServerDraining);
        try
        {
            var revert = await WalletAsync("estorno da recompra", request.IdempotencyKey,
                () => _s.Wallet.RevertTopUpAsync(request, refusal)).ConfigureAwait(false);
            if (!revert.Ok)
            {
                // A carteira respondeu e recusou o estorno (só por bug): repetir não muda nada. A chave continua "débito
                // feito" lá, então o desfecho pendente fica aqui (C3). Gatilho 4 (04 A7): a mesa é suspensa antes do
                // próximo fim de mão, então o escrow ainda tem o débito e a devolução pelo escrow o paga de volta.
                Uncertain(slot, request, refusal, retain: false, $"estorno recusado pela carteira ({revert.Code})");
                IntegrityLog.Violation(_log, IntegrityLog.RevertRefused, slot.Id,
                    $"estorno {request.IdempotencyKey} de {request.Amount} no assento {request.Seat} recusado pela carteira " +
                    $"({revert.Code}); desfecho pendente {refusal}; o débito volta pela devolução do escrow");
                await SuspendAsync(slot, IntegrityLog.RevertRefused).ConfigureAwait(false);
            }
        }
        catch (WalletUnavailableException)
        {
            // C3 (SEC-T8-07): o débito está no escrow e a chave diz "débito feito". O estorno decide, fora do laço.
            Uncertain(slot, request, refusal, retain: true, "estorno sem resposta");
        }
        return (false, refusal);
    }

    // ---------------------------------------------------------------- trava de instância (SEC-M4L2-06, D-167)

    /// <summary>A instância já sabe que perdeu a trava (em memória). Falso não basta para debitar: <see cref="ConfirmLeaseAsync"/>.</summary>
    private bool LeaseLost => _s.InstanceLease is { Held: false };

    /// <summary>
    /// Antes de um débito: a sessão da trava, conferida no banco, ou <c>null</c> (perdida, ou o banco não respondeu). Sem banco
    /// (memória, dev) não há trava a perder: sessão 0 sempre.
    /// </summary>
    private ValueTask<long?> ConfirmLeaseAsync() => _s.InstanceLease is { } lease ? lease.ConfirmAsync() : new ValueTask<long?>(0L);

    /// <summary>
    /// Depois do débito e antes de a mesa receber as fichas: a trava ainda é da <b>mesma</b> sessão, então ela foi desta
    /// instância durante o débito inteiro (inclusive o commit). Perdida e retomada no meio não vale: outra api pode ter subido
    /// e saído nesse intervalo.
    /// </summary>
    private async ValueTask<bool> SameLeaseAsync(long lease) => await ConfirmLeaseAsync().ConfigureAwait(false) == lease;

    // ---------------------------------------------------------------- recompra incerta (P-94, C3; D-075)

    /// <summary>
    /// Recompra incerta (03 §5 regra 7): grava o desfecho "estorno pendente" da chave (<paramref name="refusal"/>, devolvido
    /// à repetição) e, com <paramref name="retain"/>, retém o assento até o estorno <c>revert:{chave}</c>, repetido fora do
    /// laço, responder. Retido: o escrow do assento acompanha a mesa por delta nos fins de mão (P-146: o escrow guarda o
    /// débito incerto; gravar por cima apagaria as fichas, e somá-lo criaria fichas no crash recovery se o débito não foi
    /// gravado), nova recompra no assento é recusada e o cash-out de quem sair espera o estorno.
    /// </summary>
    private void Uncertain(Slot slot, TopUpRequest request, string refusal, bool retain, string what)
    {
        Interlocked.Increment(ref _uncertainRebuys);
        _pendingRebuys[request.IdempotencyKey] = new PendingRebuy(request, refusal);
        if (!retain)
        {
            // Quem chama suspende a mesa (gatilho 4 de 04 A7) e o alerta 4401 sai lá.
            _log.LogWarning(
                "Matchmaker: recompra {Key} de {Amount} no assento {Seat} da mesa {TableId}: {What}; desfecho pendente {Code} " +
                "guardado para a repetição (C3)", request.IdempotencyKey, request.Amount, request.Seat, slot.Id, what, refusal);
            return;
        }
        var retainedUser = slot.Seats[request.Seat] is Human hh ? hh.Player.UserId : null;
        var retention = new Retention(request, refusal, retainedUser);
        slot.Retained[request.Seat] = retention;
        WatchHeld(slot, request.Seat, retention, request.IdempotencyKey);
        Interlocked.Increment(ref _retained);
        _log.LogCritical(
            "Matchmaker: recompra {Key} de {Amount} no assento {Seat} da mesa {TableId}: {What}; assento retido e estorno " +
            "repetido fora do laço (P-94)", request.IdempotencyKey, request.Amount, request.Seat, slot.Id, what);
        ScheduleRetention(new RetentionJob(slot.Id, request.Seat, request, refusal, 1));
    }

    private void ScheduleRetention(RetentionJob job)
    {
        if (Volatile.Read(ref _disposed) != 0) return; // o crash recovery do próximo boot devolve o escrow
        var delay = QuarantineBackoffMs[Math.Min(job.Attempt - 1, QuarantineBackoffMs.Length - 1)];
        _s.TableServices.Clock.Schedule(_s.TableServices.Clock.NowMs + delay, () => _ = RunRetentionAsync(job));
    }

    /// <summary>
    /// Fora do laço: o estorno da recompra incerta. Estornou (ou replay de uma tentativa que estornou) → <c>Reverted</c>.
    /// Recusado e a chave não existe na carteira → <c>NoDebit</c> (o débito sem resposta não foi gravado; nada a desfazer).
    /// Recusado com a chave já recusada → <c>Reverted</c>. Recusado com o débito gravado → <c>RevertRefused</c>.
    /// Sem resposta → <c>null</c> (repete).
    /// </summary>
    private async Task RunRetentionAsync(RetentionJob job)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        RetentionOutcome? outcome = null;
        try
        {
            var r = await _s.Wallet.RevertTopUpAsync(job.Request, job.Refusal).ConfigureAwait(false);
            if (r.Ok)
                outcome = RetentionOutcome.Reverted;
            else
                outcome = await _s.Wallet.FindTopUpAsync(job.Request).ConfigureAwait(false) switch
                {
                    null => RetentionOutcome.NoDebit,
                    { Ok: false, Code: not ErrorCodes.InvalidAmount } => RetentionOutcome.Reverted,
                    _ => RetentionOutcome.RevertRefused,
                };
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Matchmaker: estorno da recompra incerta {Key}, repetição {Attempt} sem resposta da carteira",
                job.Request.IdempotencyKey, job.Attempt);
        }
        Post(new RetentionDoneMessage(job, outcome));
    }

    /// <summary>
    /// No laço: com a resposta do estorno, faz o cash-out que esperava (se o jogador saiu) e solta o assento. O escrow do
    /// assento não precisa de gravação aqui: ele acompanhou a mesa por delta nos fins de mão (P-146) e o estorno, se houve,
    /// tirou o débito dele.
    /// </summary>
    private async Task OnRetentionDoneAsync(RetentionDoneMessage m)
    {
        var job = m.Job;
        var key = job.Request.IdempotencyKey;
        if (m.Outcome is not { } outcome)
        {
            ScheduleRetention(job with { Attempt = job.Attempt + 1 });
            return;
        }
        _tables.TryGetValue(job.TableId, out var slot);

        if (outcome == RetentionOutcome.RevertRefused)
        {
            // Gatilho 4 fora do laço (04 A7): o desfecho pendente fica guardado (C3). O débito está confirmado no ledger e o
            // escrow o guarda (os fins de mão gravaram o retido por delta, P-161): a devolução pelo escrow o paga de volta.
            IntegrityLog.Violation(_log, IntegrityLog.RevertRefused, job.TableId,
                $"estorno da recompra incerta {key} de {job.Request.Amount} no assento {job.Seat} recusado pela carteira com o " +
                $"débito gravado; desfecho pendente {job.Refusal}; o débito volta pela devolução do escrow");
            if (slot is not null)
                await SuspendAsync(slot, IntegrityLog.RevertRefused).ConfigureAwait(false);
        }
        else
        {
            _pendingRebuys.Remove(key); // a carteira já guarda a recusa (estornou) ou nada (sem débito: a chave fica livre)
        }
        Interlocked.Decrement(ref _retained);
        if (slot is null || !slot.Retained.TryGetValue(job.Seat, out var retention) || retention.Request.IdempotencyKey != key)
            return;

        slot.Retained.Remove(job.Seat);
        _log.LogWarning("Matchmaker: recompra incerta {Key} resolvida na repetição {Attempt} ({Outcome}); assento {Seat} da mesa " +
            "{TableId} solto", key, job.Attempt, outcome, job.Seat, slot.Id);
        if (retention.Removal is not { } cashOut)
            return;

        try
        {
            await CashOutAsync(slot, job.Seat, cashOut).ConfigureAwait(false);
            if (!slot.Quarantine.ContainsKey(job.Seat) && slot.Seats[job.Seat] is Quarantined q && q.Key == cashOut.IdempotencyKey)
                Release(slot, job.Seat);
            await ReviewAsync(slot).ConfigureAwait(false);
        }
        finally
        {
            UntrackQuarantine(retention.UserId);
        }
    }

    // ---------------------------------------------------------------- eventos das mesas

    private async Task OnTableUpdateAsync(TableUpdate update)
    {
        if (!_tables.TryGetValue(update.TableId, out var slot))
            return;

        // Gatilho 1 (04 A7): a mesa conta a violação antes de publicar o lote dela, então ela já aparece aqui, antes de
        // gravar o escrow do fim daquela mão. A mesa já parou de iniciar mãos e já deu o alerta 4401.
        if (CountConservationViolations(slot) > 0 && slot.SuspendedBy is null)
            await SuspendAsync(slot, IntegrityLog.TableInv02).ConfigureAwait(false);

        for (var i = 0; i < update.Events.Length; i++)
        {
            var version = update.FirstVersion + i;
            slot.Book = slot.Book.With(update.Events[i]);
            // SEC-M4L-01: um evento que falha (carteira fora do ar) não pode descartar os seguintes do mesmo update.
            try
            {
                switch (update.Events[i])
                {
                    case HandStarted:
                        CancelStallTimer(slot);
                        break;
                    case PlayerSeated s:
                        slot.PendingBuyIns.Remove(s.Seat);
                        break;
                    case PlayerRemoved p:
                        await OnPlayerRemovedAsync(slot, p, version).ConfigureAwait(false);
                        break;
                    case SeatFreed f:
                        OnSeatFreed(slot, f.Seat);
                        break;
                    case PlayerRebought p:
                        var pending = slot.PendingTopUps.GetValueOrDefault(p.Seat) - p.Amount;
                        if (pending > 0) slot.PendingTopUps[p.Seat] = pending;
                        else slot.PendingTopUps.Remove(p.Seat);
                        break;
                    case PotsAwarded a:
                        await OnHandSettledAsync(slot, a, update.State.HandNumber, version).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.LogCritical(ex, "Matchmaker: {Event} (versão {Version}) da mesa {TableId} falhou; seguindo com os próximos eventos",
                    update.Events[i].GetType().Name, version, slot.Id);
            }
        }

        if (update.State.Phase == TablePhase.WaitingForPlayers)
            await ReviewAsync(slot).ConfigureAwait(false);
    }

    /// <summary>
    /// Soma ao acumulado do gatilho 1 (<see cref="ConservationViolations"/>, P-192) o que a mesa contou desde a última leitura
    /// e devolve o total da mesa. No laço: a cada lote e no encerramento (a mesa some do registro, e o total dela fica aqui).
    /// </summary>
    private long CountConservationViolations(Slot slot)
    {
        var total = slot.Actor.ConservationViolations;
        if (total > slot.ConservationViolationsSeen)
        {
            Interlocked.Add(ref _conservationViolations, total - slot.ConservationViolationsSeen);
            slot.ConservationViolationsSeen = total;
        }
        return total;
    }

    /// <summary>
    /// Cash-out (03 §5 regra 3) do valor decidido pela mesa. Chave: <c>cashout:{tableId}:{seat}:{stateVersion}</c>
    /// (o <c>stateVersion</c> do evento é único na mesa; o <c>handNumber</c> sozinho repetiria para duas pessoas
    /// que sentam e saem do mesmo assento antes da mão seguinte).
    /// </summary>
    private async Task OnPlayerRemovedAsync(Slot slot, PlayerRemoved p, long version)
    {
        var occupant = slot.Seats[p.Seat];
        if (occupant is null || occupant.PlayerId != p.PlayerId)
        {
            _log.LogError("Matchmaker: PlayerRemoved de {PlayerId} no assento {Seat} da mesa {TableId} sem ocupante conhecido",
                p.PlayerId, p.Seat, slot.Id);
            return;
        }

        var key = $"cashout:{slot.Id}:{p.Seat}:{version}";
        var cashOut = new CashOutRequest(slot.Id, p.Seat, p.CashOut, key);
        var paid = p.CashOut;
        if (slot.Retained.TryGetValue(p.Seat, out var retention))
        {
            // Recompra incerta no assento (P-94, SEC-S1-187): o escrow pode ter o débito dela. O cash-out espera o estorno;
            // o assento fica bloqueado até lá (o escrow ainda o ocupa), e o jogador sai do registro agora, como numa quarentena.
            if (retention.Removal is null)
                TrackQuarantine(retention.UserId);
            retention.Removal = cashOut;
            _log.LogWarning("Matchmaker: cash-out {Key} de {Amount} espera o estorno da recompra incerta {Rebuy}",
                key, p.CashOut, retention.Request.IdempotencyKey);
        }
        else
        {
            paid = await CashOutAsync(slot, p.Seat, cashOut).ConfigureAwait(false);
        }
        slot.PendingTopUps.Remove(p.Seat);
        slot.PendingBuyIns.Remove(p.Seat);
        // P-165: até o SeatFreed, o fim desta mão grava no escrow do assento o que a mesa deve a ele (o stack da mão é 0
        // depois do forfeit), para o cash-out que ainda espera (quarentena, retenção) não passar do escrow.
        slot.Owed[p.Seat] = p.CashOut;

        switch (occupant)
        {
            case Human h:
                slot.Seats[p.Seat] = h with { Left = true };
                var user = h.Player.UserId;
                if (slot.Private is { Started: true } priv
                    && slot.Closing
                    && p.Reason == Limiar.Engine.Table.RemovalReason.Left
                    && !priv.LeftBeforeEnd.Contains(p.PlayerId)
                    && !priv.ServerRemovals.Contains(p.PlayerId)
                    && Guid.TryParseExact(user, "D", out var account))
                {
                    priv.Returned[account] = paid;
                }
                var assignment = _s.Registry.TryGetSeat(user, out var a) && a.TableId == slot.Id && a.Seat == p.Seat
                    ? a
                    : new SeatAssignment(user, h.Player.DisplayName, slot.Id, slot.Room.Tier, p.Seat, p.PlayerId);
                _s.Registry.Unassign(user, slot.Id, p.Seat);
                _listener.OnUnseated(assignment, p.Reason, paid);
                break;
            case Bot b:
                slot.Seats[p.Seat] = b with { Left = true };
                break;
        }
    }

    private void OnSeatFreed(Slot slot, int seat)
    {
        if (_s.Registry.TryGetTable(slot.Id, out var table) && table.Seats[seat] is { } left)
            _s.Names.Release(slot.Id, left.PlayerId);
        _s.Registry.ClearSeat(slot.Id, seat);
        slot.Owed.Remove(seat);
        // Cash-out em quarentena: o escrow ainda existe, então o assento só é liberado quando ele der certo (SEC-M4L-01).
        // O espelho do escrow fica até lá (P-162): se o escrow da mesa estiver atrasado, a regravação inclui esta linha.
        if (slot.Quarantine.TryGetValue(seat, out var pending))
        {
            slot.Seats[seat] = new Quarantined(pending.Request.IdempotencyKey, pending.UserId);
            return;
        }
        // Cash-out esperando o estorno de uma recompra incerta (P-94): o mesmo bloqueio.
        if (slot.Retained.TryGetValue(seat, out var retention) && retention.Removal is { } cashOut)
        {
            slot.Seats[seat] = new Quarantined(cashOut.IdempotencyKey, retention.UserId);
            return;
        }
        slot.Escrowed.Remove(seat);
        // A vaga do bot que saiu para o humano da fila continua reservada para ele.
        slot.Seats[seat] = slot.Swap is { Seat: var s, User: { } q } && s == seat ? new Reserved(q.Request.Player, q.Network) : null;
    }

    /// <summary>
    /// Solta o assento bloqueado (quarentena ou retenção resolvida): o escrow dele não existe mais, e o espelho sai junto,
    /// antes de outro ocupante poder sentar ali (P-162: uma regravação nunca alcança o buy-in de outro ocupante).
    /// </summary>
    private static void Release(Slot slot, int seat)
    {
        slot.Seats[seat] = null;
        slot.Escrowed.Remove(seat);
    }

    /// <summary>
    /// Cash-out de quem saiu (03 §5 regra 3), com as tentativas do laço; esgotadas, o assento vai para a quarentena.
    /// Replay já na 1ª tentativa (SEC-M4L-02): a chave existia de outra operação e o escrow deste jogador ficou. É crítico
    /// (nunca deveria acontecer com o id de mesa conferido no banco); o assento é liberado por um cash-out com chave nova,
    /// que não credita duas vezes: o cash-out só credita apagando o escrow (sem escrow, volta <c>NOT_SEATED</c>).
    /// Mesa suspensa: paga o escrow, não o valor da mesa (04 A7.2 item 4). Recusa da carteira: gatilho 3 (SEC-T8-03).
    /// <b>Escrow atrasado</b> (P-162, SEC-R117-02): antes do cash-out, a mão que a mesa liquidou e não gravou é regravada
    /// (<see cref="CatchUpAsync"/>); sem resposta do banco, o cash-out vai para a quarentena esperando a rodada da regravação
    /// da mesa (<see cref="AwaitCatchUp"/>, P-201), e nunca paga o valor da mesa contra um escrow que não tem aquela mão.
    /// Devolve o valor pago (ou anunciado, se ficou para a quarentena).
    /// </summary>
    private async Task<long> CashOutAsync(Slot slot, int seat, CashOutRequest request)
    {
        // P-201: com uma rodada da regravação já marcada nesta mesa, o cash-out só entra nela (uma regravação por mesa).
        if (slot.SuspendedBy is null && EscrowBehind(slot)
            && (slot.CatchUp is not null || !await CatchUpAsync(slot, request.Amount).ConfigureAwait(false))
            && slot.SuspendedBy is null)
        {
            Quarantine(slot, seat, request, "cash-out com o escrow atrasado", removal: true, awaitCatchUp: true);
            return request.Amount;
        }
        if (slot.SuspendedBy is not null)
            return await RefundEscrowAsync(slot, seat, request, removal: true).ConfigureAwait(false);

        WalletResult result;
        try
        {
            result = await WalletAsync("cash-out", request.IdempotencyKey, () => _s.Wallet.CashOutAsync(request)).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            Quarantine(slot, seat, request, "cash-out", removal: true);
            return request.Amount;
        }

        if (result.Replayed)
        {
            Interlocked.Increment(ref _cashOutReplays);
            _log.LogCritical(
                "Matchmaker: cash-out {Key} de {Amount} voltou como replay (SEC-M4L-02: chave já usada por outra operação); " +
                "o escrow do assento {Seat} da mesa {TableId} é devolvido com uma chave nova",
                request.IdempotencyKey, request.Amount, seat, slot.Id);
            await RefundAsync(slot, seat, request with { IdempotencyKey = request.IdempotencyKey + ":r" }, "cash-out depois do replay",
                removal: true).ConfigureAwait(false);
            return request.Amount;
        }
        if (!result.Ok)
            return await CashOutRefusedAsync(slot, seat, request, result.Code, removal: true, wasRefund: false).ConfigureAwait(false);
        return request.Amount;
    }

    /// <summary>
    /// Devolve um escrow (estorno de buy-in, ou cash-out com chave nova) dentro do laço; sem resposta da carteira, vai para
    /// a quarentena. <paramref name="removal"/>: o assento é de quem a mesa acabou de tirar (o <c>SeatFreed</c> libera);
    /// senão o assento ainda é só do Matchmaker (a mesa não sentou ninguém) e é liberado aqui.
    /// </summary>
    private async Task RefundAsync(Slot slot, int seat, CashOutRequest request, string what, bool removal = false, string? userId = null)
    {
        try
        {
            var r = await WalletAsync(what, request.IdempotencyKey, () => _s.Wallet.CashOutAsync(request)).ConfigureAwait(false);
            if (!r.Ok && r.Code != ErrorCodes.NotSeated)
            {
                // Escrow órfão (SEC-T8-03): gatilho 3 de 04 A7, devolução pelo escrow com {chave}:e.
                await CashOutRefusedAsync(slot, seat, request, r.Code, removal, wasRefund: false).ConfigureAwait(false);
                return;
            }
            if (!removal) slot.Seats[seat] = null;
        }
        catch (WalletUnavailableException)
        {
            Quarantine(slot, seat, request, what, removal, userId: userId);
        }
    }

    // ---------------------------------------------------------------- falha da carteira (SEC-M4L-01)

    /// <summary>
    /// Chamada de carteira com <see cref="WalletAttempts"/> tentativas curtas. Esgotadas: <see cref="WalletUnavailableException"/>.
    /// Um replay <c>Ok</c> depois de uma tentativa que lançou é tratado como o efeito dessa tentativa (commit cuja resposta
    /// se perdeu) e volta sem a marca de replay. Isso só vale se a chave <b>não existia</b> no banco antes da 1ª tentativa
    /// (SEC-M4L2-01), então esta chamada é só para chaves geradas pelo servidor e já conferidas (03 §5 regra 7):
    /// <list type="bullet">
    /// <item>cash-out <c>cashout:{mesa}:{assento}:{versão}</c>: id de mesa conferido no banco (SEC-M4L-02), versão única na mesa;</item>
    /// <item>recompra <c>rebuy:{userId}:{commandId:D}</c>: o <c>FindTopUpAsync</c> confere que a chave é nova antes, e o laço é
    /// único (sem resposta depois das tentativas: recompra incerta, <see cref="UncertainRebuys"/>);</item>
    /// <item>estornos e devoluções (<c>revert:…</c>, <c>…:r</c>): derivadas de uma chave da carteira; o resultado só decide log
    /// e liberação do assento, e o crédito só sai apagando um escrow que existe.</item>
    /// </list>
    /// O buy-in nunca passa por aqui: usa <see cref="BuyInWalletAsync"/>.
    /// </summary>
    private async Task<WalletResult> WalletAsync(string what, string key, Func<ValueTask<WalletResult>> op)
    {
        var (result, threw) = await AttemptAsync(what, key, op).ConfigureAwait(false);
        return threw && result is { Ok: true, Replayed: true } ? result with { Replayed = false } : result;
    }

    /// <summary>
    /// Buy-in (humano e bot) com as tentativas do laço, <b>sem</b> tirar a marca de replay (SEC-M4L2-01, D-068). Um replay
    /// depois de uma tentativa que lançou é <c>Uncertain</c>: pode ser o commit da própria tentativa (o escrow existe) ou uma
    /// operação antiga com a mesma chave (a do humano leva o <c>commandId</c> do cliente; não há escrow nem débito agora).
    /// Quem chama nunca senta: estorna com <c>revert:{chave}</c> (credita só se o escrow existir; senão <c>NOT_SEATED</c>) e
    /// recusa. Replay sem tentativa que lançou continua recusado pela guarda do SEC-T8-01.
    /// </summary>
    private async Task<(WalletResult Result, bool Uncertain)> BuyInWalletAsync(string what, BuyInRequest request)
    {
        var (result, threw) = await AttemptAsync(what, request.IdempotencyKey, () => _s.Wallet.BuyInAsync(request)).ConfigureAwait(false);
        if (!threw || !result.Replayed)
            return (result, false);
        Interlocked.Increment(ref _uncertainBuyIns);
        _log.LogWarning(
            "Matchmaker: {What} {Key} voltou como replay depois de uma tentativa que lançou (SEC-M4L2-01): incerto, " +
            "estorno pela chave revert: e recusa; ninguém senta no assento {Seat} da mesa {TableId}",
            what, request.IdempotencyKey, request.Seat, request.TableId);
        return (result, true);
    }

    /// <summary>
    /// Até <paramref name="attempts"/> tentativas (padrão <see cref="WalletAttempts"/>); devolve o valor e se alguma tentativa
    /// anterior lançou. A recusa do escrow (<see cref="EscrowRejectedException"/>, P-183) não é transitória: sai na hora, sem
    /// repetir. <paramref name="timeoutMs"/>: teto de cada tentativa, <b>só para leituras</b> (a chamada abandonada continua no
    /// banco e não pode ter efeito; P-201).
    /// </summary>
    private async Task<(T Value, bool Threw)> AttemptAsync<T>(string what, string key, Func<ValueTask<T>> op,
        int attempts = WalletAttempts, int? timeoutMs = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (timeoutMs is not { } limit)
                    return (await op().ConfigureAwait(false), attempt > 1);
                var call = op().AsTask();
                _ = call.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return (await call.WaitAsync(TimeSpan.FromMilliseconds(limit)).ConfigureAwait(false), attempt > 1);
            }
            catch (Exception ex) when (ex is not ObjectDisposedException and not EscrowRejectedException)
            {
                if (attempt >= attempts)
                {
                    _log.LogError(ex, "Matchmaker: {What} {Key} falhou {Attempts} vezes", what, key, attempt);
                    throw new WalletUnavailableException(what, key, ex);
                }
                _log.LogWarning(ex, "Matchmaker: {What} {Key} falhou (tentativa {Attempt}/{Max}); repetindo", what, key, attempt, WalletAttempts);
                await Task.Delay(InLoopRetryDelaysMs[Math.Min(attempt - 1, InLoopRetryDelaysMs.Length - 1)]).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Quarentena do assento (SEC-M4L-01): o escrow fica e o assento fica bloqueado (o <c>table_escrow</c> é por assento)
    /// até o cash-out <paramref name="request"/> dar certo, repetido fora do laço com a mesma chave. <paramref name="removal"/>:
    /// a mesa já tirou o ocupante e o <c>SeatFreed</c> põe o bloqueio (<see cref="OnSeatFreed"/>); senão o bloqueio é já (e
    /// também quando o assento já estava bloqueado por outra chave, que esta substitui).
    /// <paramref name="refund"/>: é uma devolução pelo escrow (04 A7.2 item 4); com <paramref name="atEscrow"/>, o valor ainda
    /// não foi lido e a repetição lê o escrow antes de pagar (o escrow da mesa suspensa não muda mais: só esta chave mexe nele).
    /// <paramref name="awaitCatchUp"/> (P-162): o escrow da mesa está atrasado; o cash-out não vai à carteira antes de a
    /// regravação dar certo, e espera a rodada da mesa (<see cref="AwaitCatchUp"/>, P-201) em vez de agendar a própria.
    /// </summary>
    private void Quarantine(Slot slot, int seat, CashOutRequest request, string what, bool removal = false,
        bool refund = false, bool atEscrow = false, long tableAmount = 0, bool awaitCatchUp = false, string? userId = null)
    {
        userId ??= request.Reverts?.Owner.UserId ?? (slot.Seats[seat] switch
        {
            Human h => h.Player.UserId,
            Reserved r => r.Player.UserId,
            Quarantined q => q.UserId,
            _ => null,
        });
        if (slot.Quarantine.TryGetValue(seat, out var prev))
            UntrackQuarantine(prev.UserId);
        var entry = new QuarantineEntry(request, userId);
        slot.Quarantine[seat] = entry;
        TrackQuarantine(userId);
        WatchHeld(slot, seat, entry, request.IdempotencyKey);
        if (!removal || slot.Seats[seat] is Quarantined) slot.Seats[seat] = new Quarantined(request.IdempotencyKey, userId);
        Interlocked.Increment(ref _quarantined);
        _log.LogCritical(
            "Matchmaker: {What} {Key} de {Amount} sem resposta da carteira; assento {Seat} da mesa {TableId} em quarentena, " +
            "repetição fora do laço (SEC-M4L-01)", what, request.IdempotencyKey, atEscrow ? "(escrow)" : request.Amount, seat, slot.Id);
        var job = new QuarantineJob(slot.Id, seat, request, what, 1, refund, atEscrow, tableAmount);
        if (awaitCatchUp) AwaitCatchUp(slot, job);
        else ScheduleQuarantine(job);
    }

    /// <summary>Marca a conferência de <see cref="HeldSeatAlertMs"/> do assento que acabou de ficar em quarentena ou retido.</summary>
    private void WatchHeld(Slot slot, int seat, object hold, string key) =>
        _s.TableServices.Clock.Schedule(_s.TableServices.Clock.NowMs + HeldSeatAlertMs,
            () => Post(new SeatHeldMessage(slot, seat, hold, key)));

    /// <summary>
    /// Passou <see cref="HeldSeatAlertMs"/> (SEC-M4L2-07): se o assento ainda espera pela <b>mesma</b> operação, conta em
    /// <see cref="LongHeldSeats"/>, que o monitor transforma em alerta. A repetição continua.
    /// </summary>
    private void OnSeatHeld(SeatHeldMessage m)
    {
        if (!ReferenceEquals(m.Slot.Quarantine.GetValueOrDefault(m.Seat), m.Hold)
            && !ReferenceEquals(m.Slot.Retained.GetValueOrDefault(m.Seat), m.Hold))
            return;
        Interlocked.Increment(ref _longHeldSeats);
        _log.LogCritical("Matchmaker: assento {Seat} da mesa {TableId} em quarentena ou retido há mais de {Minutes} min por {Key}; " +
            "a carteira não responde ou a operação falha sempre (SEC-M4L2-07)", m.Seat, m.Slot.Id, HeldSeatAlertMs / 60_000, m.Key);
    }

    private void ScheduleQuarantine(QuarantineJob job)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var delay = QuarantineBackoffMs[Math.Min(job.Attempt - 1, QuarantineBackoffMs.Length - 1)];
        _s.TableServices.Clock.Schedule(_s.TableServices.Clock.NowMs + delay, () => _ = RunQuarantineAsync(job));
    }

    /// <summary>
    /// Fora do laço (thread pool): repete o cash-out e devolve o desfecho ao laço. Devolução pelo escrow ainda sem valor
    /// (<c>AtEscrow</c>): lê o escrow primeiro e fixa o valor no job (as repetições seguintes pagam o mesmo, com a mesma
    /// chave; um commit sem resposta volta como replay). Sem escrow: <c>NOT_SEATED</c>.
    /// </summary>
    private async Task RunQuarantineAsync(QuarantineJob job)
    {
        if (Volatile.Read(ref _disposed) != 0) return; // o crash recovery do próximo boot devolve o escrow
        WalletResult? result = null;
        try
        {
            if (job.AtEscrow)
            {
                if (await _s.Escrow.GetAsync(job.TableId, job.Seat).ConfigureAwait(false) is { } entry)
                    job = job with { Request = job.Request with { Amount = entry.Stack, Reverts = null }, AtEscrow = false };
                else
                    result = WalletResult.Fail(ErrorCodes.NotSeated, 0);
            }
            result ??= await _s.Wallet.CashOutAsync(job.Request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Matchmaker: quarentena {Key}, repetição {Attempt} sem resposta da carteira", job.Request.IdempotencyKey, job.Attempt);
        }
        Post(new QuarantineDoneMessage(job, result));
    }

    private async Task OnQuarantineDoneAsync(QuarantineDoneMessage m)
    {
        var job = m.Job;
        if (m.Result is not { } r)
        {
            ScheduleQuarantine(job with { Attempt = job.Attempt + 1 });
            return;
        }
        var key = job.Request.IdempotencyKey;
        _tables.TryGetValue(job.TableId, out var slot);
        if (r is { Ok: false, Code: ErrorCodes.InvalidAmount } && !job.Refund && slot is not null && EscrowBehind(slot))
        {
            // P-162: o cash-out passou do escrow porque o escrow da mesa está atrasado (um fim de mão não foi gravado), não
            // por bug: não é o gatilho 3. Espera a regravação e repete com a mesma chave (a recusa não gravou nada).
            _log.LogWarning("Matchmaker: quarentena {Key} de {Amount} passou do escrow atrasado da mesa {TableId}; espera a " +
                "regravação (P-162)", key, job.Request.Amount, slot.Id);
            AwaitCatchUp(slot, job);
            return;
        }
        Interlocked.Decrement(ref _quarantined);
        if (slot is not null && slot.Quarantine.TryGetValue(job.Seat, out var k) && k.Request.IdempotencyKey == key)
        {
            slot.Quarantine.Remove(job.Seat);
            UntrackQuarantine(k.UserId);
        }

        if (!r.Ok && r.Code != ErrorCodes.NotSeated)
        {
            // Gatilho 3 fora do laço (SEC-T8-03, 04 A7): antes o escrow ficava para o crash recovery e o assento, bloqueado.
            // Agora a mesa é suspensa e o escrow volta com {chave}:e (uma devolução recusada de novo fica para o ajuste manual).
            if (slot is null)
            {
                Interlocked.Increment(ref _cashOutRefusals);
                IntegrityLog.Violation(_log, IntegrityLog.CashOutRefused, job.TableId,
                    $"quarentena {key} de {job.Request.Amount} no assento {job.Seat} recusada pela carteira ({r.Code}); mesa já encerrada");
                IntegrityLog.ManualAdjust(_log, job.TableId, job.Seat, key, job.Request.Amount,
                    "o escrow fica para o crash recovery do próximo boot");
                return;
            }
            await CashOutRefusedAsync(slot, job.Seat, job.Request, r.Code, removal: true, job.Refund).ConfigureAwait(false);
        }
        else
        {
            // NOT_SEATED: não há escrow (o buy-in incerto não foi gravado, ou uma tentativa anterior já pagou). Ok: pago agora
            // (um replay aqui é o efeito de uma tentativa anterior, que lançou).
            _log.LogWarning("Matchmaker: quarentena {Key} resolvida na repetição {Attempt} ({Outcome})",
                key, job.Attempt, r.Ok ? "pago" : "sem escrow");
            if (job.Refund && r.Ok)
                IntegrityLog.EscrowRefund(_log, job.TableId, job.Seat, key, job.Request.Amount, job.TableAmount);
            else if (job.Refund && job.AtEscrow && slot is not null)
                ManualAdjust(slot, job.Seat, key, job.TableAmount,
                    "assento da mesa suspensa sem escrow: as fichas da mesa não tinham lastro", measuredInLedger: false);
            else if (job.Refund && job.AtEscrow)
                IntegrityLog.ManualAdjust(_log, job.TableId, job.Seat, key, job.TableAmount,
                    "assento da mesa suspensa sem escrow: as fichas da mesa não tinham lastro");
        }
        if (slot is null) return;
        if (slot.Seats[job.Seat] is Quarantined q && q.Key == key)
            Release(slot, job.Seat);
        await ReviewAsync(slot).ConfigureAwait(false);
    }

    /// <summary>
    /// No laço (P-162, P-201): o cash-out em quarentena espera a regravação do escrow atrasado na <b>rodada da mesa</b>
    /// (<see cref="Slot.CatchUp"/>), não numa própria: uma regravação por mesa por rodada, por mais assentos que esperem
    /// (SEC-R128-01). A 1ª espera marca a rodada no ritmo da quarentena (<see cref="QuarantineBackoffMs"/>).
    /// </summary>
    private void AwaitCatchUp(Slot slot, QuarantineJob job)
    {
        if (slot.CatchUp is { } round)
        {
            round.Waiting.Add(job);
            return;
        }
        round = new CatchUpRound();
        round.Waiting.Add(job);
        slot.CatchUp = round;
        ScheduleCatchUp(slot.Id, round);
    }

    private void ScheduleCatchUp(string tableId, CatchUpRound round)
    {
        if (Volatile.Read(ref _disposed) != 0) return; // o crash recovery do próximo boot devolve o escrow
        var delay = QuarantineBackoffMs[Math.Min(round.Attempt - 1, QuarantineBackoffMs.Length - 1)];
        _s.TableServices.Clock.Schedule(_s.TableServices.Clock.NowMs + delay, () => Post(new CatchUpDueMessage(tableId, round)));
    }

    /// <summary>
    /// Rodada da regravação da mesa (P-201), no laço: <b>uma</b> tentativa, com as leituras curtas
    /// (<see cref="CatchUpRoundReadTimeoutMs"/>), em vez das tentativas do laço por assento esperando (SEC-R128-01). Escrow em
    /// dia (a regravação daqui, ou um fim de mão gravado depois) ou mesa suspensa (inclusive pela conferência da regravação)
    /// → os cash-outs que esperavam voltam para a repetição fora do laço (<see cref="ResumeWaiting"/>). Banco ainda sem
    /// resposta → a mesa marca a rodada seguinte.
    /// </summary>
    private async Task OnCatchUpDueAsync(CatchUpDueMessage m)
    {
        if (!_tables.TryGetValue(m.TableId, out var slot) || !ReferenceEquals(slot.CatchUp, m.Round))
            return;
        if (slot.SuspendedBy is null && EscrowBehind(slot) && !await CatchUpAsync(slot, 0, round: true).ConfigureAwait(false)
            && slot.SuspendedBy is null)
        {
            m.Round.Attempt++;
            _log.LogWarning("Matchmaker: regravação do escrow atrasado da mesa {TableId} sem resposta na rodada {Attempt}; " +
                "{Waiting} cash-out(s) esperando (P-201)", slot.Id, m.Round.Attempt - 1, m.Round.Waiting.Count);
            ScheduleCatchUp(slot.Id, m.Round);
            return;
        }
        ResumeWaiting(slot);
    }

    /// <summary>
    /// Fim da rodada (P-201): cada cash-out que esperava volta para a repetição fora do laço, com a mesma chave e o valor da
    /// mesa. Mesa suspensa → escrow congelado: a repetição vira devolução pelo escrow (04 A7.2 item 4), coerente com as outras
    /// cadeiras, que também recebem o escrow sem a mão não gravada.
    /// </summary>
    private void ResumeWaiting(Slot slot)
    {
        if (slot.CatchUp is not { } round)
            return;
        slot.CatchUp = null;
        foreach (var job in round.Waiting)
        {
            var next = job with { Attempt = job.Attempt + 1 };
            if (slot.SuspendedBy is not null && !job.Refund)
                next = next with { Refund = true, AtEscrow = true, TableAmount = job.Request.Amount };
            ScheduleQuarantine(next);
        }
    }

    /// <summary>
    /// Fim de mão: conferência do ledger (<c>INV-02-LEDGER</c>, lado do ledger, antes de gravar: P-160), stacks no escrow
    /// (03 §5 regra 2), conferência do escrow gravado e recompra dos bots abaixo de 30% (02 §6).
    /// <para>
    /// <b>Assento retido</b> (recompra incerta, P-94) vai na mesma instrução, <b>por delta</b> (P-146, SEC-R112-01): o escrow
    /// dele pode ter o débito incerto, então soma <c>stack da mesa − stack gravado</c> em vez de gravar por cima. O
    /// <see cref="Slot.Escrowed"/> diz o stack gravado sem o débito em cada mão-base possível; depois de uma gravação que
    /// falhou sem saber se aplicou, há duas, e o banco casa só a do <c>hand_number</c> dele. Assim o escrow do retido
    /// acompanha a mesa mão a mão, junto das outras cadeiras (nunca numa mão diferente delas, SEC-R117-04), e o crash
    /// recovery no meio da retenção paga o stack da mesa (+ o débito, se ele foi gravado e não estornado).
    /// </para>
    /// <para>
    /// <b>Escrow atrasado</b> (P-162, SEC-R117-02): se esta gravação, ou a leitura do ledger antes dela, fica sem resposta, o
    /// espelho guarda esta mão como mão-base possível de cada cadeira e o escrow da mesa fica atrasado
    /// (<see cref="EscrowBehind"/>) até uma gravação dar certo: a da mão seguinte, que leva junto as cadeiras atrasadas fora
    /// dela (quem saiu e espera o cash-out com a linha ainda no escrow), ou a regravação antes de um cash-out
    /// (<see cref="CatchUpAsync"/>).
    /// </para>
    /// <para>
    /// <b>Com assento em quarentena ou retido</b> os dois lados são conferidos, contra o livro mais o que está em voo
    /// (<see cref="LedgerMatches"/>, P-181, SEC-R122-02; <see cref="EscrowSideFailsAsync"/>, SEC-M4L2-07).
    /// </para>
    /// </summary>
    private async Task OnHandSettledAsync(Slot slot, PotsAwarded awarded, long handNumber, long version)
    {
        if (slot.SuspendedBy is not null)
        {
            // Mesa suspensa (04 A7.2): escrow congelado (inclusive o do assento retido), sem INV-02-LEDGER e sem recompra de
            // bot. Os cash-outs pagam o escrow.
            _log.LogWarning("Mesa {TableId} suspensa: fim da mão {Hand} não gravado no escrow", slot.Id, handNumber);
            return;
        }

        var stacks = new Dictionary<int, long>(); // assento → stack da mesa no escrow (sem débito incerto)
        foreach (var s in awarded.Stacks)
        {
            // Quem saiu nesta mão tem stack 0 na mão (forfeit); o escrow dele guarda o que a mesa deve até o cash-out (P-165).
            stacks[s.Seat] = slot.Owed.TryGetValue(s.Seat, out var owed) ? owed : s.Amount + slot.PendingTopUps.GetValueOrDefault(s.Seat);
        }
        // P-162: cadeira com o escrow atrasado fora desta mão (saiu e espera o cash-out, com a linha ainda no escrow) vai junto,
        // com o que a mesa deve a ela; assim a mesa inteira fica em dia na mesma instrução.
        foreach (var (seat, bases) in slot.Escrowed)
            if (bases.Count > 1 && !stacks.ContainsKey(seat))
                stacks[seat] = Target(bases).Stack;
        var rows = Rows(slot, handNumber, stacks);

        var expected = LedgerExpected(slot);
        var key = $"{slot.Id}:{handNumber}";
        try
        {
            // P-160: o lado do ledger não depende do escrow; divergiu → a mesa é suspensa sem gravar esta mão, e a devolução
            // paga o escrow do último fim de mão bom (+ débitos depois dele), todo com lastro. P-181: contra o livro
            // mais o que está em voo.
            var before = (await AttemptAsync("INV-02-LEDGER antes de gravar", key, () => _s.Wallet.AuditTableAsync(slot.Id)).ConfigureAwait(false)).Value;
            if (!LedgerMatches(slot, before.LedgerNet, expected))
            {
                await LedgerViolationAsync(slot, handNumber, version, before, expected, persisted: false).ConfigureAwait(false);
                return;
            }
        }
        catch (WalletUnavailableException)
        {
            // Sem conferir o ledger, a mão não é gravada: o escrow fica inteiro no fim da mão anterior, atrasado (P-162).
            MarkBehind(slot, stacks, handNumber);
            _log.LogCritical("Matchmaker: INV-02-LEDGER da mão {Hand} da mesa {TableId} sem resposta; stacks não gravados no escrow " +
                "(escrow atrasado, P-162)", handNumber, slot.Id);
            await BotRebuysAsync(slot, awarded, handNumber).ConfigureAwait(false);
            return;
        }

        if (!await PersistAsync(slot, handNumber, rows, stacks, key, "escrow do fim de mão").ConfigureAwait(false))
        {
            await BotRebuysAsync(slot, awarded, handNumber).ConfigureAwait(false);
            return;
        }

        if (await EscrowSideFailsAsync(slot, handNumber, version, expected, key).ConfigureAwait(false))
            return;
        await BotRebuysAsync(slot, awarded, handNumber).ConfigureAwait(false);
    }

    /// <summary>
    /// Linhas da gravação da mão <paramref name="handNumber"/> (03 §5 regra 2): absoluta (o stack da mesa por cima, onde
    /// <c>hand_number &lt; mão</c>) ou, no assento retido, uma delta por mão-base possível (P-146). Assento retido sem espelho
    /// fica de fora (e sai de <paramref name="stacks"/>).
    /// </summary>
    private List<EscrowStack> Rows(Slot slot, long handNumber, Dictionary<int, long> stacks)
    {
        var rows = new List<EscrowStack>();
        foreach (var (seat, stack) in stacks.ToList())
        {
            if (!slot.Retained.ContainsKey(seat))
            {
                rows.Add(new EscrowStack(seat, stack));
                continue;
            }
            if (!slot.Escrowed.TryGetValue(seat, out var bases))
            {
                _log.LogCritical("Matchmaker: assento retido {Seat} da mesa {TableId} sem stack gravado conhecido; mão {Hand} " +
                    "não gravada nele", seat, slot.Id, handNumber);
                stacks.Remove(seat);
                continue;
            }
            foreach (var (hand, written) in bases)
                if (hand < handNumber) rows.Add(new EscrowStack(seat, stack - written, BaseHand: hand));
        }
        return rows;
    }

    /// <summary>
    /// Grava as linhas de uma mão (uma instrução só). Gravou: o espelho de cada assento passa a ter só esta mão. Sem resposta:
    /// o escrow fica inteiro na mão anterior ou inteiro nesta, e o espelho guarda esta como mão-base possível (escrow atrasado,
    /// P-162). Recusa do escrow (P-183, SEC-R122-05: delta negativo, só com bug no espelho): erro não transitório, nada foi
    /// gravado e repetir recusaria a mão de todas as cadeiras a cada mão; é o gatilho 2 (lado do escrow, 04 A7) e a mesa é
    /// suspensa, com o escrow sem esta mão.
    /// </summary>
    private async Task<bool> PersistAsync(Slot slot, long handNumber, List<EscrowStack> rows, Dictionary<int, long> stacks, string key, string what,
        int attempts = WalletAttempts)
    {
        try
        {
            await AttemptAsync(what, key, () => _s.Escrow.PersistHandAsync(slot.Id, handNumber, rows), attempts).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            MarkBehind(slot, stacks, handNumber);
            _log.LogCritical("Matchmaker: {What} da mão {Hand} da mesa {TableId} sem resposta; escrow atrasado até a próxima " +
                "gravação (P-162); INV-02-LEDGER não conferida", what, handNumber, slot.Id);
            return false;
        }
        catch (EscrowRejectedException ex)
        {
            Interlocked.Increment(ref _ledgerViolations);
            IntegrityLog.Violation(_log, IntegrityLog.LedgerInv02, slot.Id,
                $"mão {handNumber}: o escrow recusou a gravação ({ex.Message}); o espelho do escrow diverge do banco; " +
                "o fim da mão não foi gravado no escrow");
            await SuspendAsync(slot, IntegrityLog.LedgerInv02).ConfigureAwait(false);
            return false;
        }
        foreach (var (seat, stack) in stacks)
            slot.Escrowed[seat] = [(handNumber, stack)];
        return true;
    }

    /// <summary>Gravação sem resposta (ou sem conferir o ledger): esta mão vira mão-base possível de cada assento (P-162).</summary>
    private static void MarkBehind(Slot slot, Dictionary<int, long> stacks, long handNumber)
    {
        foreach (var (seat, stack) in stacks)
            if (slot.Escrowed.TryGetValue(seat, out var bases) && !bases.Exists(b => b.Hand == handNumber))
                bases.Add((handNumber, stack));
    }

    /// <summary>
    /// O escrow da mesa está atrasado (P-162)? Algum assento tem mais de uma mão-base possível: a gravação de um fim de mão
    /// não deu certo com certeza e nenhuma gravação depois dela deu.
    /// </summary>
    private static bool EscrowBehind(Slot slot) => slot.Escrowed.Values.Any(b => b.Count > 1);

    /// <summary>O que o escrow do assento deve ter: a mão-base mais nova do espelho (a última que a mesa liquidou).</summary>
    private static (long Hand, long Stack) Target(List<(long Hand, long Stack)> bases) => bases.MaxBy(b => b.Hand);

    /// <summary>
    /// Regravação do escrow atrasado (P-162, SEC-R117-02), no laço, antes de um cash-out da mesa: grava numa instrução só,
    /// para cada assento atrasado, o que a mesa diz que ele tem (<see cref="Target"/>: a última mão liquidada + recompras
    /// depois dela; quem saiu: o que a mesa deve), na mão mais nova entre eles. Monta tudo do espelho, que é por ocupante
    /// (o buy-in o recomeça e o assento solto o apaga): nunca alcança o escrow de outro ocupante, e a mesa inteira fica na
    /// mesma mão (nunca o vencedor numa e o perdedor noutra). Antes de gravar confere o lado do ledger com o livro deste
    /// momento (P-160; <paramref name="unpaid"/> é o cash-out que o livro já descontou e a carteira ainda não pagou), e
    /// depois o lado do escrow, como no fim de mão. Devolve se o escrow ficou em dia; falso: o banco não respondeu (continua
    /// atrasado) ou a mesa foi suspensa. <paramref name="round"/> (P-201): rodada da mesa, com uma tentativa por chamada e as
    /// leituras curtas (<see cref="CatchUpRoundReadTimeoutMs"/>); sem ela (o 1º cash-out da mesa atrasada), as tentativas do
    /// laço, como no fim de mão.
    /// </summary>
    private async Task<bool> CatchUpAsync(Slot slot, long unpaid, bool round = false)
    {
        var targets = slot.Escrowed.Where(kv => kv.Value.Count > 1).ToDictionary(kv => kv.Key, kv => Target(kv.Value));
        if (targets.Count == 0)
            return true;
        var handNumber = targets.Values.Max(t => t.Hand);
        var stacks = targets.ToDictionary(kv => kv.Key, kv => kv.Value.Stack);
        var rows = Rows(slot, handNumber, stacks);
        var version = slot.Actor.Current.StateVersion;
        var expected = LedgerExpected(slot) + unpaid;
        var key = $"{slot.Id}:{handNumber}:regravação";
        var attempts = round ? 1 : WalletAttempts;
        int? readTimeout = round ? CatchUpRoundReadTimeoutMs : null;
        try
        {
            var before = (await AttemptAsync("INV-02-LEDGER antes da regravação", key, () => _s.Wallet.AuditTableAsync(slot.Id),
                attempts, readTimeout).ConfigureAwait(false)).Value;
            if (!LedgerMatches(slot, before.LedgerNet, expected))
            {
                await LedgerViolationAsync(slot, handNumber, version, before, expected, persisted: false).ConfigureAwait(false);
                return false;
            }
        }
        catch (WalletUnavailableException)
        {
            _log.LogCritical("Matchmaker: INV-02-LEDGER da regravação do escrow atrasado da mesa {TableId} sem resposta; escrow " +
                "continua atrasado (P-162)", slot.Id);
            return false;
        }
        if (!await PersistAsync(slot, handNumber, rows, stacks, key, "regravação do escrow atrasado", attempts).ConfigureAwait(false))
            return false;
        _log.LogWarning("Matchmaker: escrow atrasado da mesa {TableId} regravado na mão {Hand} ({Seats} assento(s)) antes do " +
            "cash-out (P-162)", slot.Id, handNumber, stacks.Count);
        return !await EscrowSideFailsAsync(slot, handNumber, version, expected, key, attempts, readTimeout).ConfigureAwait(false);
    }

    /// <summary>
    /// Lado do escrow da <c>INV-02-LEDGER</c>, depois de gravar (2ª leitura do fim de mão, 03 §5 regra 6). Devolve se acusou
    /// (a mesa foi suspensa). Vale também com assento em quarentena ou retido (SEC-M4L2-07, D-167): cada operação em voo mexe no
    /// ledger e no escrow na mesma transação, e a leitura é uma consulta só, então com a mão gravada os dois têm de ser iguais
    /// tenha ela sido aplicada ou não; e o ledger, o esperado mais o que está em voo (<see cref="LedgerMatches"/>).
    /// </summary>
    private async Task<bool> EscrowSideFailsAsync(Slot slot, long handNumber, long version, long expected, string key,
        int attempts = WalletAttempts, int? readTimeoutMs = null)
    {
        try
        {
            var after = (await AttemptAsync("INV-02-LEDGER depois de gravar", key, () => _s.Wallet.AuditTableAsync(slot.Id),
                attempts, readTimeoutMs).ConfigureAwait(false)).Value;
            if (after.EscrowTotal == after.LedgerNet && LedgerMatches(slot, after.LedgerNet, expected))
                return false;
            await LedgerViolationAsync(slot, handNumber, version, after, expected, persisted: true).ConfigureAwait(false);
            return true;
        }
        catch (WalletUnavailableException)
        {
            _log.LogCritical("Matchmaker: INV-02-LEDGER (escrow) da mão {Hand} da mesa {TableId} sem resposta; não conferida",
                handNumber, slot.Id);
            return false;
        }
    }

    /// <summary>Recompra dos bots abaixo de 30% do buy-in (02 §6), depois de gravar o fim de mão.</summary>
    private async Task BotRebuysAsync(Slot slot, PotsAwarded awarded, long handNumber)
    {
        if (slot.IsPrivate)
            return; // 03 §3.12.6: bot vivo nunca recompra na mesa privada
        var fraction = _s.Economy.House.BotRebuyBelowFraction;
        foreach (var s in awarded.Stacks)
        {
            if (slot.SuspendedBy is not null)
                break; // a auditoria ou uma recompra anterior suspendeu a mesa
            if (slot.Seats[s.Seat] is not Bot { Left: false } bot || slot.Swap?.Seat == s.Seat || slot.Retained.ContainsKey(s.Seat))
                continue;
            if (s.Amount >= fraction * bot.InitialBuyIn || bot.InitialBuyIn - s.Amount <= 0)
                continue;
            var request = new TopUpRequest(slot.Id, s.Seat, bot.InitialBuyIn - s.Amount, $"botrebuy:{slot.Id}:{s.Seat}:{handNumber}");
            try
            {
                var r = await TopUpAndSubmitAsync(slot, bot.PlayerId, request).ConfigureAwait(false);
                if (!r.Ok)
                    _log.LogDebug("Matchmaker: recompra do bot {Seat} na mesa {TableId} recusada ({Code})", s.Seat, slot.Id, r.Code);
            }
            catch (WalletUnavailableException ex)
            {
                // Débito e estorno sem resposta viram recompra incerta (assento retido) dentro do TopUpAndSubmitAsync; isto
                // só não pode derrubar o fim de mão.
                _log.LogError(ex.InnerException, "Matchmaker: recompra do bot {Seat} na mesa {TableId} sem resposta da carteira", s.Seat, slot.Id);
            }
        }
    }

    /// <summary>
    /// Lado do ledger da <c>INV-02-LEDGER</c> (P-160) com o que está em voo (P-181, SEC-R122-02). Sem quarentena nem assento
    /// retido, <c>ledger == esperado</c>. Com eles, a carteira pode ou não ter aplicado cada operação que ficou sem resposta,
    /// e o ledger vale o esperado mais uma soma de:
    /// <list type="bullet">
    /// <item>cash-out em quarentena (o livro já o descontou): + valor se ainda não pagou. Estorno de buy-in incerto em
    /// quarentena (o livro não tem o buy-in): + valor se o débito foi gravado e o estorno ainda não. Os dois: 0 ou o valor.</item>
    /// <item>recompra incerta de assento retido (a mesa não recebeu): + débito se gravado e não estornado: 0 ou o valor.</item>
    /// <item>cash-out que espera o estorno da retenção (o livro já o descontou, a carteira nunca recebeu): + valor, sempre.</item>
    /// </list>
    /// Fichas sem débito deixam o ledger <b>abaixo</b> do esperado, fora de qualquer soma: a mão não é gravada, também com
    /// assento em quarentena ou retido, e a devolução não paga o excesso. Débito sem mesa só escapa se for igual a uma das somas
    /// (SEC-R128-03, P-203; 04 A7.2 gatilho 2): num assento <b>fora</b> da mão o escrow ainda o guarda e a conferência acusa
    /// quando a operação em voo se resolver, e a devolução o paga; num assento <b>na</b> mão a gravação absoluta do fim da mão o apaga do
    /// escrow, o lado do escrow acusa nessa mesma mão (SEC-M4L2-07) e ele volta pelo 4404 da mesa (ajuste manual), não pela
    /// devolução. Nos dois casos nenhuma ficha some sem alerta.
    /// </summary>
    private static bool LedgerMatches(Slot slot, long ledgerNet, long expected)
    {
        var diff = ledgerNet - expected;
        var sums = new HashSet<long> { 0 };
        foreach (var q in slot.Quarantine.Values)
            Add(q.Request.Amount);
        foreach (var r in slot.Retained.Values)
        {
            if (r.Removal is { } cashOut) diff -= cashOut.Amount;
            Add(r.Request.Amount);
        }
        return sums.Contains(diff);

        void Add(long amount)
        {
            foreach (var s in sums.ToList()) sums.Add(s + amount);
        }
    }

    /// <summary>
    /// <c>INV-02-LEDGER</c> (SEC-T8-02, regra de ouro 6): a INV-02 da própria mesa (<see cref="TableCashBook"/>) só confere a
    /// mesa contra os eventos dela; aqui ela é conferida contra o dinheiro de fora. O Matchmaker refaz o livro da mesa com
    /// os eventos na ordem em que os processa, então na versão do <c>PotsAwarded</c> vale:
    /// <code>
    /// ledger (débitos − estornos − cash-outs, refId = mesa) == livro.Expected + recompras e buy-ins pendentes   (antes de gravar)
    /// Σ escrow da mesa com esta mão                        == livro.Expected + recompras e buy-ins pendentes   (depois de gravar)
    /// </code>
    /// "Pendente" = debitado e aceito pela mesa, mas com o <c>PlayerRebought</c>/<c>PlayerSeated</c> ainda na fila.
    /// </summary>
    private long LedgerExpected(Slot slot) => slot.Book.Expected + slot.PendingTopUps.Values.Sum() + slot.PendingBuyIns.Values.Sum();

    /// <summary>
    /// Divergência da <c>INV-02-LEDGER</c> (gatilho 2 de 04 A7): alerta 4401, <see cref="LedgerViolations"/> e a mesa
    /// suspensa. <paramref name="persisted"/> falso (P-160): o ledger divergiu e esta mão não foi gravada; a devolução paga o
    /// escrow sem ela. Verdadeiro: o ledger bateu e o escrow gravado não. Se, além disso, <c>ledger ≠ escrow</c>, a devolução
    /// pelo escrow não acerta a diferença: 4404 da mesa com <c>ledger − escrow</c> para o ajuste manual.
    /// </summary>
    private async Task LedgerViolationAsync(Slot slot, long handNumber, long version, TableLedgerAudit audit, long expected, bool persisted)
    {
        Interlocked.Increment(ref _ledgerViolations);
        var pending = expected - slot.Book.Expected;
        var gap = audit.LedgerNet - audit.EscrowTotal;
        var inFlight = slot.Quarantine.Count + slot.Retained.Count;
        IntegrityLog.Violation(_log, IntegrityLog.LedgerInv02, slot.Id,
            $"mão {handNumber} (versão {version}): ledger {audit.LedgerNet} / escrow {audit.EscrowTotal} " +
            $"({(persisted ? "com" : "sem")} esta mão) ≠ buy-ins {slot.Book.BuyIns} + recompras {slot.Book.Rebuys} − cash-outs " +
            $"{slot.Book.CashOuts} + pendentes {pending} = {expected} (ledger − escrow = {gap})" +
            (inFlight > 0 ? $"; {inFlight} operação(ões) em voo (quarentena/retenção) consideradas" : "") +
            (persisted ? "" : "; o fim da mão não foi gravado no escrow"));
        if (gap != 0)
            TableManualAdjust(slot, gap, persisted
                ? "o escrow gravado não bate com o ledger; a devolução paga o escrow"
                : "a devolução paga o escrow sem esta mão; positivo inclui o que quem saiu no meio dela deixou no pote");
        await SuspendAsync(slot, IntegrityLog.LedgerInv02).ConfigureAwait(false);
    }

    /// <summary>
    /// 4404 de um assento (04 A7.3). <paramref name="measuredInLedger"/> (P-202): o valor está no ledger da mesa e entra na
    /// soma que o encerramento desconta (<see cref="Slot.AdjustedInLedger"/>): a devolução pelo escrow recusada (o escrow fica
    /// para o crash recovery). O assento sem escrow (fichas da mesa sem lastro, nunca debitadas) não mexeu no ledger e não entra.
    /// </summary>
    private void ManualAdjust(Slot slot, int seat, string key, long amount, string reason, bool measuredInLedger)
    {
        if (measuredInLedger) slot.AdjustedInLedger += amount;
        IntegrityLog.ManualAdjust(_log, slot.Id, seat, key, amount, reason);
    }

    /// <summary>4404 da mesa inteira no gatilho 2 (<c>ledger − escrow</c>, 04 A7.3): medido no ledger, entra na soma (P-202).</summary>
    private void TableManualAdjust(Slot slot, long amount, string reason)
    {
        slot.AdjustedInLedger += amount;
        IntegrityLog.TableManualAdjust(_log, slot.Id, amount, reason);
    }

    /// <summary>
    /// P-182 (nenhuma ficha some sem alerta): mesa suspensa encerrada, com todo assento pago ou devolvido. O ledger dela tem de
    /// ter voltado a 0 (tudo o que entrou saiu). Conferido <b>sempre</b>, tenha ou não havido 4404 antes nela (P-202,
    /// SEC-R128-02, 04 A7.3): o 4404 de encerramento leva <c>ledger final − Σ 4404 já dados na mesa</c> (só os medidos no
    /// ledger, <see cref="Slot.AdjustedInLedger"/>), quando não for 0. Positivo: fichas debitadas que ninguém recebeu de volta
    /// e que nenhum alerta anterior contou (ex.: escrow atrás da mesa sem o Matchmaker saber, a contribuição ao pote de quem
    /// saiu no meio da mão anulada); negativo: pagas a mais, ou um alerta anterior maior que a perda. Uma leitura por mesa;
    /// sem resposta, sai o 4404 "ledger não conferido", sem valor (P-217).
    /// </summary>
    private async Task AuditClosedAsync(Slot slot)
    {
        try
        {
            var net = (await AttemptAsync("ledger da mesa suspensa encerrada", slot.Id, () => _s.Wallet.GetTableNetAsync(slot.Id)).ConfigureAwait(false)).Value;
            var unreported = net - slot.AdjustedInLedger;
            if (unreported != 0)
                IntegrityLog.TableManualAdjust(_log, slot.Id, unreported, $"mesa suspensa encerrada: ledger final {net} − Σ 4404 já " +
                    $"dados na mesa {slot.AdjustedInLedger} ≠ 0 depois de todas as devoluções (P-202); positivo: fichas debitadas " +
                    "que ninguém recebeu de volta e que nenhum alerta anterior contou");
        }
        catch (WalletUnavailableException)
        {
            IntegrityLog.TableNotAudited(_log, slot.Id, "mesa suspensa encerrada e a carteira não respondeu; seguir a regra de " +
                "04 A7.3, \"Conferir a mesa à mão\" (nem todo alerta anterior dela se desconta: o de assento sem escrow não está no ledger)");
        }
    }

    // ---------------------------------------------------------------- reação à violação da INV-02 (04 A7, M4-T20)

    /// <summary>
    /// Suspende a mesa (04 A7.2), uma vez: sem assento novo nem bot (a mesa fecha e é destruída quando esvaziar), recompra
    /// recusada, escrow congelado (<see cref="OnHandSettledAsync"/>) e cash-out pelo escrow (<see cref="RefundEscrowAsync"/>).
    /// A mesa entra em drain: a mão em curso vai até o fim e o <c>HandCleanup</c> tira todos (entre mãos, já); a troca bot →
    /// humano pendente é desfeita e o humano da fila vai para outra mesa. Alerta 4402.
    /// </summary>
    private async Task SuspendAsync(Slot slot, string trigger)
    {
        if (slot.SuspendedBy is not null)
            return;
        slot.SuspendedBy = trigger;
        slot.Closing = true;
        slot.FillTimer?.Dispose();
        slot.FillTimer = null;
        CancelStallTimer(slot);
        if (slot.Private is { } priv) priv.EndReason ??= PrivateEndReason.Stopped;
        Interlocked.Increment(ref _suspendedTables);
        IntegrityLog.TableSuspended(_log, trigger, slot.Id);
        _listener.OnTableSuspended(slot.Id); // antes do drain: o aviso chega antes do PlayerRemoved (P-151)
        await PostToTableAsync(slot, "drain da mesa suspensa", slot.Actor.DrainAsync()).ConfigureAwait(false);
    }

    /// <summary>
    /// Devolução pelo escrow (04 A7.2 item 4): paga o stack do escrow do assento, com a chave de <paramref name="request"/>,
    /// no lugar do valor da mesa (<c>request.Amount</c>). É o crash recovery de um assento: nunca paga mais do que o escrow
    /// tem. Sem escrow: nada a pagar (alerta 4404). Carteira sem resposta: quarentena que lê o escrow e paga fora do laço.
    /// <paramref name="removal"/> como em <see cref="RefundAsync"/>. Devolve o valor pago (ou anunciado, na quarentena).
    /// </summary>
    private async Task<long> RefundEscrowAsync(Slot slot, int seat, CashOutRequest request, bool removal)
    {
        const string what = "devolução pelo escrow";
        var key = request.IdempotencyKey;
        EscrowEntry? entry;
        try
        {
            entry = (await AttemptAsync(what, key, () => _s.Escrow.GetAsync(slot.Id, seat)).ConfigureAwait(false)).Value;
        }
        catch (WalletUnavailableException)
        {
            Quarantine(slot, seat, request, what, removal, refund: true, atEscrow: true, tableAmount: request.Amount);
            return request.Amount;
        }
        if (entry is null)
        {
            ManualAdjust(slot, seat, key, request.Amount,
                "assento da mesa suspensa sem escrow: as fichas da mesa não tinham lastro", measuredInLedger: false);
            if (!removal) slot.Seats[seat] = null;
            return 0;
        }

        var refund = request with { Amount = entry.Stack, Reverts = null }; // paga o que houver no escrow: cash-out comum
        WalletResult r;
        try
        {
            r = await WalletAsync(what, key, () => _s.Wallet.CashOutAsync(refund)).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            Quarantine(slot, seat, refund, what, removal, refund: true, tableAmount: request.Amount);
            return refund.Amount;
        }
        if (!r.Ok || r.Replayed)
        {
            // O escrow da mesa suspensa só muda por esta chave: recusa (ou chave já usada) aqui é bug.
            Interlocked.Increment(ref _cashOutRefusals);
            ManualAdjust(slot, seat, key, refund.Amount,
                $"devolução pelo escrow {(r.Replayed ? "com chave já usada" : $"recusada ({r.Code})")}; o escrow fica para o crash recovery",
                measuredInLedger: true);
            if (!removal) slot.Seats[seat] = null;
            return 0;
        }
        IntegrityLog.EscrowRefund(_log, slot.Id, seat, key, refund.Amount, request.Amount);
        if (!removal) slot.Seats[seat] = null;
        return refund.Amount;
    }

    /// <summary>
    /// Gatilho 3 (SEC-T8-03, 04 A7): a carteira recusou um cash-out (ou estorno de buy-in) com código diferente de
    /// <c>NOT_SEATED</c> fora da quarentena, ou qualquer recusa no laço. Alerta 4401, mesa suspensa e o escrow do assento volta
    /// pela chave <c>{chave}:e</c>, em vez de ficar órfão (o usuário preso em <c>ALREADY_SEATED</c>). <c>NOT_SEATED</c>: nada a
    /// devolver (4404). <paramref name="wasRefund"/>: a recusa já era de uma devolução pelo escrow; não há outra (4404, o
    /// escrow fica para o crash recovery).
    /// </summary>
    private async Task<long> CashOutRefusedAsync(Slot slot, int seat, CashOutRequest request, string? code, bool removal, bool wasRefund)
    {
        Interlocked.Increment(ref _cashOutRefusals);
        IntegrityLog.Violation(_log, IntegrityLog.CashOutRefused, slot.Id,
            $"{request.IdempotencyKey} de {request.Amount} no assento {seat} recusado pela carteira ({code})");
        await SuspendAsync(slot, IntegrityLog.CashOutRefused).ConfigureAwait(false);
        if (code == ErrorCodes.NotSeated || wasRefund)
        {
            // P-202: só a devolução recusada (o escrow fica no ledger da mesa) entra na soma do encerramento.
            ManualAdjust(slot, seat, request.IdempotencyKey, request.Amount, code == ErrorCodes.NotSeated
                ? "assento sem escrow: as fichas da mesa não tinham lastro"
                : "a devolução pelo escrow também foi recusada; o escrow fica para o crash recovery",
                measuredInLedger: code != ErrorCodes.NotSeated);
            if (!removal) slot.Seats[seat] = null;
            return 0;
        }
        return await RefundEscrowAsync(slot, seat, request with { IdempotencyKey = request.IdempotencyKey + ":e", Reverts = null }, removal)
            .ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- bots e ciclo de vida da mesa

    /// <summary>
    /// Mesa em <c>WaitingForPlayers</c>: sem humanos → bots saem (stack volta à banca) e a mesa é destruída;
    /// com humanos e 10 s passados desde o 1º → bots até 4 ocupados (03 §4 passos 4 e 6).
    /// </summary>
    private async Task ReviewAsync(Slot slot)
    {
        if (slot.IsPrivate)
        {
            await ReviewPrivateAsync(slot).ConfigureAwait(false);
            return;
        }
        if (slot.Closing)
        {
            if (slot.Seats.All(o => o is null))
                await DestroyAsync(slot).ConfigureAwait(false);
            return;
        }
        if (slot.Actor.Current.State.Phase != TablePhase.WaitingForPlayers)
            return;

        if (slot.Humans == 0 && slot.Swap is null)
        {
            await CloseAsync(slot).ConfigureAwait(false);
            return;
        }

        if (slot.FirstHumanAtMs is not { } first || _s.TableServices.Clock.NowMs < first + BotFillDelayMs)
            return;
        while (slot.Occupied < HandRules.MinPlayers && slot.FirstFreeSeat >= 0)
        {
            if (!await SeatBotAsync(slot, slot.FirstFreeSeat).ConfigureAwait(false))
                break;
        }
    }

    private async Task<bool> SeatBotAsync(Slot slot, int seat)
    {
        if (slot.Stalled)
            return false; // P-08: o preenchimento volta quando a mesa responder (OnTableBackAsync)
        var priv = slot.Private;
        string? privateBotName = null;
        if (priv is not null)
        {
            if (priv.BotsUsed >= priv.MaxTotalBots
                || slot.Seats.Count(o => o is Bot { Left: false }) >= MaxSimultaneousPrivateBots
                || !priv.BotNames.TryPeek(out privateBotName))
                return false;
        }
        if (await ConfirmLeaseAsync().ConfigureAwait(false) is not { } lease)
        {
            RetryFill(slot);
            return false;
        }
        var room = slot.Room;
        var buyIn = priv is not null ? room.MinBuyIn : BotBuyIn(room);
        var profile = BotProfilePicker.Pick(_s.Rng, _s.BotProfileWeights);
        var playerId = NewPlayerId(slot);
        slot.Seats[seat] = new Bot(playerId, buyIn, Left: false);

        var key = $"botbuyin:{slot.Id}:{seat}:{playerId}";
        var request = new BuyInRequest(slot.Id, seat, room.Tier, EscrowOwner.Bot, buyIn, key);
        var revert = CashOutRequest.RevertOf(request);
        WalletResult debit;
        bool uncertain;
        try
        {
            (debit, uncertain) = await BuyInWalletAsync("buy-in do bot", request).ConfigureAwait(false);
        }
        catch (WalletUnavailableException)
        {
            Quarantine(slot, seat, revert, "estorno do buy-in incerto do bot");
            return false;
        }
        if (uncertain)
        {
            // A chave é nova (playerId novo, id de mesa conferido no banco), então o replay é quase certamente o commit da
            // própria tentativa. Mesmo assim o buy-in segue a regra única (SEC-M4L2-01): estorna e não senta; o próximo
            // preenchimento tenta de novo com outro playerId.
            await RefundAsync(slot, seat, revert, "estorno do buy-in incerto do bot").ConfigureAwait(false);
            return false;
        }
        if (!debit.Ok || debit.Replayed) // a chave tem um playerId novo: replay aqui seria bug, e sentar criaria fichas
        {
            slot.Seats[seat] = null;
            _log.LogError("Matchmaker: buy-in do bot na mesa {TableId} falhou ({Code})", slot.Id, debit.Code);
            return false;
        }

        if (!await SameLeaseAsync(lease).ConfigureAwait(false))
        {
            await RefundAsync(slot, seat, revert, "estorno do buy-in do bot sem a trava de instância").ConfigureAwait(false);
            RetryFill(slot);
            return false;
        }

        if (priv is not null) _s.Names.AssignPrivate(slot.Id, playerId, privateBotName!);
        else _s.Names.Assign(slot.Id, playerId, accountName: null);
        var (sit, _) = await AskTableAsync(slot, "entrada do bot",
            claim => slot.Actor.SeatBotAsync(seat, playerId, buyIn, profile, claim)).ConfigureAwait(false);
        if (sit is not { Ok: true })
        {
            _s.Names.Release(slot.Id, playerId);
            _log.LogError("Matchmaker: mesa {TableId} recusou bot no assento {Seat} ({Code})", slot.Id, seat, sit?.Code);
            await RefundAsync(slot, seat, revert, "estorno do buy-in do bot").ConfigureAwait(false);
            return false;
        }

        if (priv is not null)
        {
            priv.BotNames.Dequeue();
            priv.BotsUsed++;
        }
        slot.PendingBuyIns[seat] = buyIn;
        slot.Escrowed[seat] = [(0, buyIn)];
        _s.Registry.SetSeat(slot.Id, new RegisteredSeat(seat, playerId, IsBot: true, UserId: null, DisplayName: null));
        return true;
    }

    /// <summary>
    /// Bot recusado por falta da trava de instância (SEC-M4L2-06): o preenchimento tenta de novo daqui a
    /// <see cref="LeaseRetryMs"/>. Uma mesa à espera de jogadores não gera eventos, então sem isto o humano ficaria sozinho
    /// nela depois de a trava voltar.
    /// </summary>
    private void RetryFill(Slot slot)
    {
        if (slot.Closing) return;
        var id = slot.Id;
        slot.FillTimer ??= _s.TableServices.Clock.Schedule(_s.TableServices.Clock.NowMs + LeaseRetryMs, () => Post(new FillDueMessage(id)));
    }

    /// <summary>02 §6: uniforme entre o mínimo e o máximo da sala, em múltiplos do ante.</summary>
    private long BotBuyIn(RoomConfig room)
    {
        var low = (room.MinBuyIn + room.Ante - 1) / room.Ante;
        var high = room.MaxBuyIn / room.Ante;
        return high < low ? room.MinBuyIn : (low + _s.Rng.NextInt(high - low + 1)) * (long)room.Ante;
    }

    private async Task CloseAsync(Slot slot)
    {
        slot.Closing = true;
        slot.FillTimer?.Dispose();
        slot.FillTimer = null;
        for (var seat = 0; seat < slot.Seats.Length; seat++)
            if (slot.Seats[seat] is Bot { Left: false })
                await PostToTableAsync(slot, "saída do bot", slot.Actor.SubmitAsync(new LeaveTable(seat))).ConfigureAwait(false); // cash-out vem pelo PlayerRemoved
        if (slot.Seats.All(o => o is null))
            await DestroyAsync(slot).ConfigureAwait(false);
    }

    private async Task DestroyAsync(Slot slot)
    {
        if (!_tables.Remove(slot.Id))
            return;
        slot.FillTimer?.Dispose();
        CancelStallTimer(slot);
        _s.Registry.RemoveTable(slot.Id);
        _s.Names.RemoveTable(slot.Id);
        // A mesa está vazia, então encerrar não mexe em fichas; se ela não esvaziar a fila no prazo (P-08), termina fora do laço.
        var disposed = slot.Actor.DisposeAsync().AsTask();
        if (!slot.Stalled && await CompletesInTimeAsync(disposed).ConfigureAwait(false))
            await disposed.ConfigureAwait(false);
        else
            _ = disposed.ContinueWith(t =>
            {
                if (t.Exception is { } ex) _log.LogError(ex, "Matchmaker: falha ao encerrar a mesa {TableId}", slot.Id);
                Post(new TableDisposedMessage(slot)); // reconta: a mesa ainda podia ter lotes na fila
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        CountConservationViolations(slot); // P-192: o total da mesa encerrada fica no acumulado
        _log.LogInformation("Matchmaker: mesa {TableId} encerrada", slot.Id);
        if (slot.SuspendedBy is not null)
            await AuditClosedAsync(slot).ConfigureAwait(false);
        NotifyPrivateEnded(slot);
    }

    // ---------------------------------------------------------------- espera limitada na mesa (P-08, SEC-T8-04)

    /// <summary>
    /// Manda um comando à mesa e espera no máximo <see cref="MatchmakingOptions.TableWaitMs"/>. <c>TimedOut</c>: o comando está
    /// <b>cancelado</b> e a mesa nunca o aplica (<see cref="TableClaim"/>), então quem chama pode estornar. Se a mesa já o
    /// tinha pegado quando o prazo venceu, a resposta é esperada até o fim (<see cref="AwaitApplyingAsync"/>): ela o está
    /// aplicando agora, em memória e sem I/O.
    /// Mesa encerrada: valor <c>null</c>, sem <c>TimedOut</c>.
    /// </summary>
    private async Task<(T? Value, bool TimedOut)> AskTableAsync<T>(Slot slot, string what, Func<TableClaim, Task<T>> send) where T : class
    {
        if (slot.Stalled)
            return (null, true);
        var claim = new TableClaim();
        var sentAt = _s.TableServices.Clock.NowMs;
        var reply = send(claim);
        if (!await CompletesInTimeAsync(reply).ConfigureAwait(false))
        {
            if (claim.TryCancel())
            {
                MarkStalled(slot, what);
                return (null, true);
            }
            await AwaitApplyingAsync(slot, what, reply, sentAt).ConfigureAwait(false);
        }
        try { return (await reply.ConfigureAwait(false), false); }
        catch (ObjectDisposedException) { return (null, false); }
    }

    /// <summary>
    /// A mesa pegou o comando antes do prazo e ainda o aplica (P-362): espera <b>sem prazo</b>, porque desistir aqui estornaria
    /// um débito que ela ainda pode aplicar (fichas criadas). O laço inteiro para junto, então passado mais um
    /// <see cref="MatchmakingOptions.TableWaitMs"/> sai o alerta 4405, uma vez por travamento, e o 4406 quando ela responde.
    /// O segundo prazo separa a mesa travada da que só pegou o comando no último instante.
    /// </summary>
    private async Task AwaitApplyingAsync(Slot slot, string what, Task reply, long sentAt)
    {
        if (await CompletesInTimeAsync(reply).ConfigureAwait(false))
            return;
        var clock = _s.TableServices.Clock;
        IntegrityLog.TableStuck(_log, slot.Id, what, clock.NowMs - sentAt);
        await Task.WhenAny(reply).ConfigureAwait(false); // sem prazo e sem lançar: quem chama lê a resposta
        IntegrityLog.TableUnstuck(_log, slot.Id, what, clock.NowMs - sentAt);
    }

    /// <summary>
    /// Espera limitada por algo que a mesa <b>tem</b> de fazer (drain, saída dos bots): passou do prazo, a mensagem fica na fila
    /// dela e o laço segue. O efeito em fichas vem depois, pelos eventos (<c>PlayerRemoved</c>).
    /// </summary>
    private async Task PostToTableAsync(Slot slot, string what, Task posted)
    {
        if (!slot.Stalled && await CompletesInTimeAsync(posted).ConfigureAwait(false))
        {
            try { await posted.ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
            return;
        }
        MarkStalled(slot, what);
        _ = posted.ContinueWith(t => _log.LogError(t.Exception, "Matchmaker: {What} falhou na mesa {TableId}", what, slot.Id),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task<bool> CompletesInTimeAsync(Task task)
    {
        if (task.IsCompleted)
            return true;
        var due = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = _s.TableServices.Clock;
        using (clock.Schedule(clock.NowMs + _tableWaitMs, () => due.TrySetResult()))
            await Task.WhenAny(task, due.Task).ConfigureAwait(false);
        return task.IsCompleted;
    }

    /// <summary>
    /// A mesa não respondeu no prazo: até ela responder à sonda posta aqui no fim da fila dela, ninguém senta, recompra nem
    /// espera por ela. Assim um travamento custa ao laço uma espera, e não uma por comando.
    /// </summary>
    private void MarkStalled(Slot slot, string what)
    {
        if (slot.Stalled)
            return;
        Interlocked.Increment(ref _tableTimeouts);
        _log.LogError("Matchmaker: mesa {TableId} sem resposta em {WaitMs} ms ({What}); fora do matchmaking até responder (P-08)",
            slot.Id, _tableWaitMs, what);
        var id = slot.Id;
        slot.Probe = slot.Actor.InvokeAsync(_ => true);
        _ = slot.Probe.ContinueWith(t =>
        {
            _ = t.Exception; // mesa encerrada: a mensagem não acha a mesa
            Post(new TableBackMessage(id));
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>A mesa voltou: refaz o que o travamento pode ter pulado (preencher com bots, fechar a mesa vazia).</summary>
    private async Task OnTableBackAsync(TableBackMessage m)
    {
        if (!_tables.TryGetValue(m.TableId, out var slot) || slot.Stalled)
            return;
        _log.LogWarning("Matchmaker: mesa {TableId} voltou a responder", slot.Id);
        await ReviewAsync(slot).ConfigureAwait(false);
    }

    /// <summary>Pré-checagem da recompra; mesa encerrada = <c>NOT_SEATED</c>; sem resposta no prazo = <c>WRONG_PHASE</c> (nada foi debitado).</summary>
    private async Task<string?> CheckRebuyAsync(Slot slot, SeatAssignment a, long amount)
    {
        // A resposta nula ("seria aceita") vem embrulhada, para não se confundir com a mesa encerrada.
        var (answer, timedOut) = await AskTableAsync(slot, "pré-checagem da recompra", async claim =>
            new RebuyCheck(await slot.Actor.CheckRebuyAsync(a.Seat, a.PlayerId, amount, claim).ConfigureAwait(false))).ConfigureAwait(false);
        return timedOut ? ErrorCodes.WrongPhase : answer is null ? ErrorCodes.NotSeated : answer.Code;
    }

    private sealed record RebuyCheck(string? Code);

    /// <summary>Id público e opaco do assento (não deriva do userId; único na mesa).</summary>
    private static string NewPlayerId(Slot slot)
    {
        string id;
        do id = "p" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        while (slot.Seats.Any(o => o is not null && o.PlayerId == id));
        return id;
    }

    internal void OnPublished(TableUpdate update) => Post(new UpdateMessage(update));

    // ---------------------------------------------------------------- tipos internos

    private abstract record Occupant(string PlayerId);

    private sealed record Human(string PlayerId, MatchmakingPlayer Player, string? Network, bool Left) : Occupant(PlayerId);

    private sealed record Bot(string PlayerId, long InitialBuyIn, bool Left) : Occupant(PlayerId);

    /// <summary>Assento separado para um humano (buy-in em curso ou vaga do bot que sai para a fila).</summary>
    private sealed record Reserved(MatchmakingPlayer Player, string? Network) : Occupant("");

    /// <summary>Assento bloqueado até o cash-out <paramref name="Key"/> (em quarentena) dar certo (SEC-M4L-01; UserId para PRV-04/SEC-S1-185).</summary>
    private sealed record Quarantined(string Key, string? UserId = null) : Occupant("");

    /// <summary>Entrada da quarentena: pedido e conta associada (para <see cref="IsAtAnyTable"/> e <see cref="IsBusy"/>).</summary>
    private sealed record QuarantineEntry(CashOutRequest Request, string? UserId);

    /// <summary>
    /// Cash-out em quarentena. <c>Refund</c>: devolução pelo escrow (04 A7.2); <c>AtEscrow</c>: o valor ainda não foi lido do
    /// escrow; <c>TableAmount</c>: o que a mesa decidiu (só para o alerta 4403). O que espera a regravação do escrow atrasado
    /// (P-162) fica na rodada da mesa (<see cref="CatchUpRound"/>), não é agendado.
    /// </summary>
    private sealed record QuarantineJob(
        string TableId, int Seat, CashOutRequest Request, string What, int Attempt,
        bool Refund = false, bool AtEscrow = false, long TableAmount = 0);

    /// <summary>
    /// Rodada da regravação do escrow atrasado de uma mesa (P-201, SEC-R128-01): os cash-outs em quarentena que esperam por
    /// ela e a tentativa (o ritmo é o da quarentena).
    /// </summary>
    private sealed class CatchUpRound
    {
        public int Attempt { get; set; } = 1;
        public List<QuarantineJob> Waiting { get; } = [];
    }

    /// <summary>Recompra incerta: o pedido e a recusa que a repetição da chave recebe (P-94, C3).</summary>
    private sealed record PendingRebuy(TopUpRequest Request, string Refusal);

    /// <summary>
    /// Assento retido por uma recompra incerta esperando o estorno (P-94) e o cash-out que espera, se o jogador saiu
    /// (<c>Removal</c>). O escrow dele acompanha a mesa por delta nos fins de mão (P-146, <see cref="Slot.Escrowed"/>).
    /// </summary>
    private sealed class Retention(TopUpRequest request, string refusal, string? userId = null)
    {
        public TopUpRequest Request { get; } = request;
        public string Refusal { get; } = refusal;
        public string? UserId { get; } = userId;
        public CashOutRequest? Removal { get; set; }
    }

    private sealed record RetentionJob(string TableId, int Seat, TopUpRequest Request, string Refusal, int Attempt);

    private enum RetentionOutcome { Reverted, NoDebit, RevertRefused }

    private sealed record Queued(JoinRequest Request, string TableId, string? Network);

    private sealed class PendingSwap(int seat)
    {
        public int Seat { get; } = seat;
        public Queued? User { get; set; }
    }

    private sealed class Slot(string id, RoomConfig room, TableActor actor, long sequence)
    {
        public string Id { get; } = id;
        public RoomConfig Room { get; } = room;
        public TableActor Actor { get; } = actor;
        public long Sequence { get; } = sequence;
        public Occupant?[] Seats { get; } = new Occupant?[HandRules.SeatCount];
        public Dictionary<int, long> PendingTopUps { get; } = [];

        /// <summary>Buy-ins debitados e aceitos pela mesa cujo <c>PlayerSeated</c> o Matchmaker ainda não processou.</summary>
        public Dictionary<int, long> PendingBuyIns { get; } = [];

        /// <summary>Livro de fichas da mesa refeito com os eventos na ordem em que o Matchmaker os processa (INV-02-LEDGER).</summary>
        public TableCashBook Book { get; set; } = TableCashBook.Empty;
        public long? FirstHumanAtMs { get; set; }
        public IDisposable? FillTimer { get; set; }
        public PendingSwap? Swap { get; set; }
        public bool Closing { get; set; }

        /// <summary>Sonda na fila da mesa que passou do prazo (P-08).</summary>
        public Task? Probe { get; set; }

        /// <summary>A mesa não respondeu no prazo e ainda não respondeu à sonda (P-08): nada espera por ela.</summary>
        public bool Stalled => Probe is { IsCompleted: false };

        /// <summary>Gatilho que suspendeu a mesa (04 A7.2), ou <c>null</c>. Suspensa = fechada, escrow congelado, cash-out pelo escrow.</summary>
        public string? SuspendedBy { get; set; }

        /// <summary>Assento → cash-out (ou estorno) em quarentena (SEC-M4L-01); o valor entra na conferência do ledger (P-181).</summary>
        public Dictionary<int, QuarantineEntry> Quarantine { get; } = [];

        /// <summary>Estado da partida privada (03 §3.12), ou <c>null</c> para mesa pública.</summary>
        public PrivateState? Private { get; init; }

        public bool IsPrivate => Private is not null;

        /// <summary>Assento → recompra incerta esperando o estorno (P-94).</summary>
        public Dictionary<int, Retention> Retained { get; } = [];

        /// <summary>
        /// Espelho do escrow (P-146): assento → mãos-base possíveis do escrow dele, cada uma com o stack que o Matchmaker
        /// gravou nela mais os débitos aceitos depois, <b>sem</b> débito de recompra incerta. Uma só, normalmente; duas ou
        /// mais quando a gravação de um fim de mão falhou sem saber se aplicou (o <c>hand_number</c> do banco decide). Base
        /// do delta do assento retido.
        /// </summary>
        public Dictionary<int, List<(long Hand, long Stack)>> Escrowed { get; } = [];

        /// <summary>
        /// Σ dos 4404 já dados nesta mesa que foram medidos no ledger dela (gatilho 2 e devolução pelo escrow recusada): o
        /// encerramento da mesa suspensa alerta só o que sobra (P-202, SEC-R128-02, 04 A7.3).
        /// </summary>
        public long AdjustedInLedger { get; set; }

        /// <summary>Assento → cash-out decidido pela mesa para quem saiu, até o <c>SeatFreed</c> (P-165).</summary>
        public Dictionary<int, long> Owed { get; } = [];

        /// <summary>Quanto de <see cref="TableActor.ConservationViolations"/> já entrou no acumulado do Matchmaker (P-192).</summary>
        public long ConservationViolationsSeen { get; set; }

        /// <summary>
        /// Rodada da regravação do escrow atrasado (P-201, SEC-R128-01): uma por mesa, com os cash-outs em quarentena que
        /// esperam por ela; <c>null</c> quando nenhum espera.
        /// </summary>
        public CatchUpRound? CatchUp { get; set; }

        public int FreeSeats => Seats.Count(o => o is null);
        public int Occupied => Seats.Count(o => o is not null and not Quarantined);
        public int FirstFreeSeat => Array.IndexOf(Seats, null);
        public int Humans => Seats.Count(o => o is Human { Left: false } or Reserved) + (Swap?.User is null ? 0 : 1);
    }

    private abstract record Message
    {
        public virtual void Fail(Exception ex) { }
    }

    private abstract record AskMessage<T>(TaskCompletionSource<T> Reply) : Message
    {
        public override void Fail(Exception ex) => Reply.TrySetException(ex);
    }

    private sealed record JoinMessage(JoinRequest Request, TaskCompletionSource<JoinResult> Reply) : AskMessage<JoinResult>(Reply);
    private sealed record CancelMessage(string UserId, TaskCompletionSource<MatchmakingResult> Reply) : AskMessage<MatchmakingResult>(Reply);
    private sealed record LeaveSettledHandMessage(
        string UserId, string TableId, string PlayerId, Guid HandId, TaskCompletionSource<MatchmakingResult> Reply) : AskMessage<MatchmakingResult>(Reply);
    private sealed record LeaveMessage(string UserId, TaskCompletionSource<MatchmakingResult> Reply) : AskMessage<MatchmakingResult>(Reply);
    private sealed record RebuyMessage(string UserId, long Amount, string Key, TaskCompletionSource<MatchmakingResult> Reply) : AskMessage<MatchmakingResult>(Reply);
    private sealed record ReturnOrphanMessage(string UserId, TaskCompletionSource<bool> Reply) : AskMessage<bool>(Reply);
    private sealed record DrainMessage(TaskCompletionSource<int> Reply) : AskMessage<int>(Reply);
    private sealed record SyncMessage(TaskCompletionSource<bool> Reply) : AskMessage<bool>(Reply);
    private sealed record UpdateMessage(TableUpdate Update) : Message;
    private sealed record FillDueMessage(string TableId) : Message;
    private sealed record SwapDoneMessage(string TableId, int Seat, bool Removed) : Message;
    private sealed record QuarantineDoneMessage(QuarantineJob Job, WalletResult? Result) : Message;
    private sealed record RetentionDoneMessage(RetentionJob Job, RetentionOutcome? Outcome) : Message;
    private sealed record CatchUpDueMessage(string TableId, CatchUpRound Round) : Message;
    private sealed record SeatHeldMessage(Slot Slot, int Seat, object Hold, string Key) : Message;
    private sealed record TableBackMessage(string TableId) : Message;
    private sealed record TableDisposedMessage(Slot Slot) : Message;

    /// <summary>A carteira não respondeu depois de <see cref="WalletAttempts"/> tentativas (SEC-M4L-01).</summary>
    private sealed class WalletUnavailableException(string what, string key, Exception inner)
        : Exception($"Carteira sem resposta: {what} {key}", inner);

    /// <summary>
    /// Sink de cada mesa: entrega primeiro ao destino externo (Projector) e depois enfileira para o Matchmaker.
    /// Falha do externo não pode impedir o cash-out.
    /// </summary>
    private sealed class MatchmakerSink(Matchmaker owner, ITableEventSink downstream, ILogger log) : ITableEventSink
    {
        public void Publish(TableUpdate update)
        {
            try { downstream.Publish(update); }
            catch (Exception ex) { log.LogError(ex, "Sink externo lançou na mesa {TableId}", update.TableId); }
            owner.OnPublished(update);
        }
    }
}
