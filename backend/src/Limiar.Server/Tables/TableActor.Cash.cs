using System.Collections.Immutable;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Rng;
using Limiar.Engine.Table;

namespace Limiar.Server.Tables;

/// <summary>
/// Livro de fichas de uma mesa (INV-02 no nível da mesa, regra de ouro 6), montado só a partir dos eventos que a
/// própria mesa aplicou: <see cref="PlayerSeated"/> (buy-in), <see cref="PlayerRebought"/> (recompra/top-up) e
/// <see cref="PlayerRemoved"/> (cash-out). Em todo lote aplicado vale
/// <c>Σ stacks + Σ potes (TableState.ChipsOnTable) == BuyIns + Rebuys − CashOuts</c>.
/// <para>
/// A carteira (ledger) é movida pelo Matchmaker a partir dos mesmos eventos: buy-in e recompra antes de a mesa
/// aceitar (estorno na recusa), cash-out ao processar o <see cref="PlayerRemoved"/>. Por isso, com o sistema parado,
/// <c>BuyIns + Rebuys</c> é igual aos débitos do ledger da mesa menos os estornos e <c>CashOuts</c> é igual aos
/// créditos de cash-out do ledger (cada <see cref="PlayerRemoved"/> vira exatamente um cash-out).
/// </para>
/// <para>
/// Esta conferência é <b>autorreferente</b> (SEC-T8-02): pega bug do engine que mexa em stack sem evento, mas não pega
/// divergência entre a mesa e o dinheiro de fora (recompra aplicada sem débito, cash-out que falhou). Essa é a
/// <c>INV-02-LEDGER</c>, feita pelo Matchmaker a cada fim de mão com este mesmo livro contra o ledger e o escrow.
/// </para>
/// </summary>
public sealed record TableCashBook(long BuyIns, long Rebuys, long CashOuts)
{
    public static readonly TableCashBook Empty = new(0, 0, 0);

    /// <summary>Fichas que devem estar na mesa (stacks + potes) segundo o livro.</summary>
    public long Expected => BuyIns + Rebuys - CashOuts;

    /// <summary>Soma ao livro o efeito de fichas de um lote de eventos (os demais eventos só mudam fichas de lugar).</summary>
    public TableCashBook With(ImmutableArray<DomainEvent> events)
    {
        var book = this;
        foreach (var e in events)
            book = book.With(e);
        return book;
    }

    /// <summary>Soma ao livro o efeito de fichas de um evento (o Matchmaker refaz o livro evento a evento, INV-02-LEDGER).</summary>
    public TableCashBook With(DomainEvent e) => e switch
    {
        PlayerSeated s => this with { BuyIns = BuyIns + s.Stack },
        PlayerRebought r => this with { Rebuys = Rebuys + r.Amount },
        PlayerRemoved r => this with { CashOuts = CashOuts + r.CashOut },
        _ => this,
    };
}

/// <summary>
/// Leitura consistente (na thread da mesa) do livro de fichas junto com o estado publicado até <c>StateVersion</c>.
/// </summary>
public sealed record TableCashView(long StateVersion, TableCashBook Book, long ChipsOnTable, long Violations)
{
    /// <summary>INV-02 da mesa: as fichas na mesa batem com buy-ins + recompras − cash-outs.</summary>
    public bool Conserved => ChipsOnTable == Book.Expected;
}

/// <summary>
/// Fluxos de dinheiro da mesa (M2-T8; 01 §7–§8, 03 §5): sair, recompra e remoção (AFK, <c>broke</c>).
/// <list type="bullet">
/// <item><b>Comandos condicionais</b> (<see cref="LeaveAsync"/>, <see cref="RebuyAsync"/>, <see cref="CheckRebuyAsync"/>):
/// o assento só é tocado se ainda é do mesmo ocupante (<c>playerId</c> interno) e ele não está saindo. O Matchmaker
/// resolve o assento pelo <see cref="TableRegistry"/>, que anda atrás da mesa; sem a condição, um comando atrasado
/// poderia atingir o ocupante seguinte do mesmo assento.</item>
/// <item><b>Pré-checagem da recompra</b> (<see cref="CheckRebuyAsync"/>): roda o engine sobre o estado atual sem gravar
/// nada, para recusar <c>INVALID_AMOUNT</c>/<c>WRONG_PHASE</c>/<c>NOT_SEATED</c> sem mexer na carteira (CASH-02). O
/// débito continua acontecendo antes do <see cref="RebuyAsync"/> e a recusa dele continua estornando: a pré-checagem
/// não substitui o estorno, porque a mesa pode mudar entre as duas mensagens.</item>
/// <item><b>Livro de fichas</b> (<see cref="TableCashBook"/>): conferido a cada lote aplicado; divergência é bug crítico
/// (regra de ouro 6): alerta 4401 (<see cref="IntegrityLog"/>) e a mesa para de iniciar mãos no próprio lote (04 A7.2,
/// gatilho 1). O resto da reação (saída de todos, cash-out pelo escrow) é do Matchmaker, que lê
/// <see cref="ConservationViolations"/>. A conferência contra ledger e escrow (<c>INV-02-LEDGER</c>) também é dele.</item>
/// </list>
/// Fold de quem sai no meio da mão, dinheiro morto, assento livre só no cleanup, oferta de recompra de 10 s e remoção
/// por AFK/<c>broke</c> são do engine (<see cref="TableEngine"/>); o cash-out de cada <see cref="PlayerRemoved"/> é
/// lançado pelo Matchmaker com chave idempotente.
/// </summary>
public sealed partial class TableActor
{
    // Só a thread do leitor da fila escreve; leitura de fora por ReadCashAsync (na fila) ou Volatile.
    private TableCashBook _cash = TableCashBook.Empty;
    private long _cashViolations;

    /// <summary>
    /// Lotes em que a INV-02 da mesa falhou desde a criação (0 sempre; diferente disso é bug crítico). É escrito antes de
    /// publicar o lote da violação, então o Matchmaker já o vê ao processar esse lote (04 A7.2: suspende antes de gravar o
    /// escrow do fim daquela mão).
    /// </summary>
    public long ConservationViolations => Volatile.Read(ref _cashViolations);

    /// <summary>Livro de fichas e fichas na mesa, lidos juntos na thread da mesa (depois de tudo o que já está na fila).</summary>
    public Task<TableCashView> ReadCashAsync() =>
        InvokeAsync(s => new TableCashView(s.StateVersion, _cash, s.State.ChipsOnTable, _cashViolations));

    /// <summary>
    /// <c>LeaveTable</c> condicional (01 §8, CASH-01): aplica <see cref="LeaveTable"/> só se o assento ainda é de
    /// <paramref name="playerId"/> e ele não está saindo; senão <c>NOT_SEATED</c> sem efeito. Sair duas vezes, ou sair
    /// na mesma hora em que o 2º timeout o remove (AFK-03), dá um único <see cref="PlayerRemoved"/>: a fila da mesa
    /// serializa os dois e o segundo encontra o assento <see cref="SeatStatus.Leaving"/> ou vazio.
    /// </summary>
    internal Task<TableResult> LeaveAsync(int seat, string playerId, TableClaim? claim = null) =>
        OnTable(() => Owned(seat, playerId) ?? Apply(new LeaveTable(seat), _services.Clock.NowMs), claim);

    /// <summary>Por que <see cref="SubmitAsync"/> recusa <see cref="SitDown"/> de humano (P-68).</summary>
    internal const string SitOnlyAfterDebit =
        "SitDown de humano só entra na mesa por SitAsync, chamado pelo Matchmaker depois do débito do buy-in (regras de ouro 5 e 6, INV-02).";

    /// <summary>
    /// Senta um humano (01 §7). Quem chama já debitou <paramref name="buyIn"/> da carteira para o escrow e estorna se o
    /// resultado for recusa ou se desistir pelo <paramref name="claim"/> (P-08): a mesa nunca cria fichas sem débito.
    /// <para>
    /// É o <b>único</b> caminho que senta um humano (P-68): <see cref="SubmitAsync"/> recusa <see cref="SitDown"/> e o único
    /// chamador no servidor é o <c>Matchmaker.SeatHumanAsync</c> (<c>SitOnlyThroughMatchmakerTests</c> lê o IL). Bot senta por
    /// <see cref="SeatBotAsync"/>.
    /// </para>
    /// </summary>
    internal Task<TableResult> SitAsync(int seat, string playerId, long buyIn, TableClaim? claim = null) =>
        OnTable(() => Apply(new SitDown(seat, playerId, buyIn), _services.Clock.NowMs), claim);

    /// <summary>Por que <see cref="SubmitAsync"/> recusa <see cref="Rebuy"/> (M4-T19).</summary>
    internal const string RebuyOnlyAfterDebit =
        "Rebuy só entra na mesa por RebuyAsync, chamado pelo Matchmaker depois do débito na carteira (regras de ouro 5 e 6, INV-02).";

    /// <summary>
    /// <c>Rebuy</c> condicional (01 §8). Quem chama já debitou <paramref name="amount"/> da carteira para o escrow e
    /// estorna se o resultado for recusa: a mesa nunca cria fichas sem débito.
    /// <para>
    /// É o <b>único</b> caminho que aplica <see cref="Rebuy"/> na mesa (M4-T19): <see cref="SubmitAsync"/> recusa o comando,
    /// e o único chamador no servidor é o <c>Matchmaker</c> (recompra do jogador e dos bots), depois do débito. Um teste de
    /// arquitetura (<c>RebuyOnlyThroughMatchmakerTests</c>) lê o IL e quebra se outro tipo passar a chamar este método.
    /// </para>
    /// </summary>
    internal Task<TableResult> RebuyAsync(int seat, string playerId, long amount, TableClaim? claim = null) =>
        OnTable(() => Owned(seat, playerId)
            ?? (_serverRemovals.Contains(playerId)
                ? new TableResult(_current.State, [], TableError.WrongPhase)
                : Apply(new Rebuy(seat, amount), _services.Clock.NowMs)), claim);

    /// <summary>
    /// Código de erro que a recompra teria agora (03 §3.4), ou <c>null</c> se ela seria aceita. Não muda nada: o
    /// engine é puro e o resultado é descartado.
    /// </summary>
    internal Task<string?> CheckRebuyAsync(int seat, string playerId, long amount, TableClaim? claim = null) =>
        OnTable<string?>(() =>
        {
            if (Owned(seat, playerId) is { } refused) return refused.Code;
            if (_serverRemovals.Contains(playerId)) return new TableResult(_current.State, [], TableError.WrongPhase).Code;
            var dryRun = TableEngine.Apply(_current.State, new Rebuy(seat, amount),
                EngineContext.Create(NoRandomness.Instance, _services.Clock.NowMs));
            return dryRun.Code;
        }, claim);

    /// <summary>
    /// RNG da simulação de recompra: a recompra não sorteia nada, e a simulação não pode consumir o RNG do jogo
    /// (mudaria o baralho das próximas mãos).
    /// </summary>
    private sealed class NoRandomness : IRandomSource
    {
        public static readonly NoRandomness Instance = new();
        public int NextInt(int maxExclusive) => throw new InvalidOperationException("A recompra não sorteia nada.");
    }

    /// <summary>Recusa (<c>NOT_SEATED</c>) se o assento não é mais de <paramref name="playerId"/> ou ele já está saindo.</summary>
    private TableResult? Owned(int seat, string playerId)
    {
        var state = _current.State;
        return seat is >= 0 and < HandRules.SeatCount
               && state.Seats[seat] is { Status: not SeatStatus.Leaving } occupant
               && string.Equals(occupant.PlayerId, playerId, StringComparison.Ordinal)
            ? null
            : new TableResult(state, [], TableError.NotSeated);
    }

    /// <summary>Executa <paramref name="action"/> na thread da mesa, na ordem da fila (mesmo caminho de <see cref="InvokeAsync{T}"/>).</summary>
    private Task<T> OnTable<T>(Func<T> action, TableClaim? claim) => InvokeAsync(_ => action(), claim);

    /// <summary>
    /// Atualiza o livro com o lote recém-aplicado e confere a INV-02 da mesa. Chamado por <c>Apply</c> logo depois de
    /// gravar o estado e antes de publicar o lote, na thread da mesa.
    /// <para>
    /// Violação (04 A7, gatilho 1): alerta 4401 e a mesa liga o drain dela mesma, então o <c>Apply</c> que chamou já não
    /// inicia mão nova e o próximo <c>HandCleanup</c> tira todos. Os cash-outs dessa saída são pagos pelo escrow, não pelo
    /// número da mesa (Matchmaker, A7.2 item 4): as fichas criadas não saem da mesa.
    /// </para>
    /// </summary>
    private void Account(TableState state, ImmutableArray<DomainEvent> events, long firstVersion)
    {
        _cash = _cash.With(events);
        if (state.ChipsOnTable == _cash.Expected)
            return;
        var details = $"versão {firstVersion}: fichas na mesa {state.ChipsOnTable} ≠ buy-ins {_cash.BuyIns} + recompras " +
                      $"{_cash.Rebuys} − cash-outs {_cash.CashOuts}";
        Volatile.Write(ref _cashViolations, _cashViolations + 1);
        _draining = true;
        if (_cashViolations == 1)
            IntegrityLog.Violation(_services.Log, IntegrityLog.TableInv02, TableId, details + "; sem mão nova");
        else // a mesa já está suspensa e a diferença costuma seguir nos lotes até todos saírem: um alerta por mesa basta
            _services.Log.LogWarning("Mesa {TableId}: INV-02 segue violada (mesa suspensa): {Details}", TableId, details);
    }
}
