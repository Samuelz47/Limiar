using System.Globalization;
using Limiar.Persistence;
using Limiar.Server.Api;
using Limiar.Server.Auth;
using Limiar.Server.Config;
using Limiar.Server.Security.Jobs;
using Npgsql;

namespace Limiar.Server.Purchases;

/// <summary>
/// Comandos do PO sobre compras (03 §3.9.9), na VPS: <c>docker compose exec api dotnet Limiar.Server.dll compra …</c>. O mesmo programa da
/// api, sem abrir porta, tomar a trava de instância nem rodar recovery, com a conta <c>limiar_app</c>. Não são rota HTTP: desfazer credita
/// ficha. Sem <c>--confirmar</c> é ensaio: faz tudo, mostra e desfaz.
/// </summary>
public static class PurchaseCommands
{
    public const string Name = "compra";

    private const string Usage = """
        compra achar --loja google|apple --recibo <numero>
        compra reembolso iniciar   --id <n> --pedido-em <AAAA-MM-DD[THH:MM]>   (horario de Brasilia)
        compra reembolso concluir  --id <n> --por loja|fora
        compra reembolso desfazer  --id <n>
        compra creditar --id <n> --conta <uuid>                                (compra em duvida, so Apple)
        compra creditar --id <n> --conta <certa> --trocar-de <errada>           (credito manual feito na conta errada)
        compra liberar  --id <n>                                               (compra em duvida, sem credito)
        compra conferir --dias <1..90>
        compra revisar --conta <uuid>
        compra venda ligar|desligar
        compra sandbox ligar --dias <1..14>  |  compra sandbox desligar
        Todos os que mudam algo exigem --operador <quem> --motivo '<10 a 500 caracteres, sem dado pessoal>' e so gravam com --confirmar.
        """;

    /// <summary>0 = feito (ou ensaio que daria certo); 1 = recusado; 2 = uso errado; 3 = a loja não respondeu.</summary>
    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextWriter output, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var (words, options, bad) = Parse(args);
        if (bad is not null) return await UsageAsync(output, bad);
        var run = new Run(options, services, output, ct);
        return (string.Join(' ', words)) switch
        {
            "achar" => await run.FindAsync(),
            "reembolso iniciar" => await run.StartAsync(),
            "reembolso concluir" => await run.ConcludeAsync(),
            "reembolso desfazer" => await run.UndoAsync(),
            "creditar" => await run.CreditAsync(),
            "liberar" => await run.ReleaseAsync(),
            "conferir" => await run.RecheckAsync(),
            "revisar" => await run.ReviewAsync(),
            "venda ligar" => await run.SalesAsync(true),
            "venda desligar" => await run.SalesAsync(false),
            "sandbox ligar" => await run.SandboxAsync(true),
            "sandbox desligar" => await run.SandboxAsync(false),
            _ => await UsageAsync(output, "comando desconhecido"),
        };
    }

    /// <summary>Entrada do <c>Program</c>: a mesma configuração da api, sem o servidor.</summary>
    public static async Task<int> RunAsync(string[] args)
    {
        var configuration = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true).AddEnvironmentVariables().Build();
        var cs = configuration.GetConnectionString("Limiar");
        if (string.IsNullOrWhiteSpace(cs)) { await Console.Error.WriteLineAsync("ConnectionStrings:Limiar não está definida neste container."); return 2; }
        var google = configuration.GetSection(GooglePurchaseOptions.Section).Get<GooglePurchaseOptions>() ?? new GooglePurchaseOptions();
        var apple = configuration.GetSection(ApplePurchaseOptions.Section).Get<ApplePurchaseOptions>() ?? new ApplePurchaseOptions();
        google.Validate();
        apple.Validate();
        var services = new ServiceCollection();
        services.AddLogging(l => l.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(LimiarConfig.Load(configuration["Limiar:ConfigDir"] ?? Path.Combine(AppContext.BaseDirectory, "config")).Economy);
        services.AddSingleton(_ => LimiarDbContext.CreateDataSource(cs));
        services.AddPurchaseCore(google, apple, writesAlerts: false);
        await using var provider = services.BuildServiceProvider();
        return await RunAsync(args, provider, Console.Out);
    }

    private static (List<string> Words, Dictionary<string, string> Options, string? Bad) Parse(string[] args)
    {
        var words = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) { words.Add(args[i]); continue; }
            var name = args[i][2..];
            if (name is not ("loja" or "recibo" or "id" or "pedido-em" or "por" or "dias" or "conta" or "trocar-de" or "operador" or "motivo" or "confirmar")) return (words, options, $"opção desconhecida: --{name}");
            var value = name == "confirmar" ? "SIM" : ++i < args.Length ? args[i] : null;
            if (value is null || !options.TryAdd(name, value)) return (words, options, $"--{name} sem valor ou repetida");
        }
        return (words, options, null);
    }

    private static async Task<int> UsageAsync(TextWriter output, string problem)
    {
        await output.WriteLineAsync($"RECUSADO: {problem}\n\n{Usage}");
        return 2;
    }

    private sealed class Run(Dictionary<string, string> options, IServiceProvider services, TextWriter output, CancellationToken ct)
    {
        private readonly PgPurchaseStore _store = services.GetRequiredService<PgPurchaseStore>();
        private readonly PurchaseService _purchases = services.GetRequiredService<PurchaseService>();
        private readonly TimeProvider _time = services.GetRequiredService<TimeProvider>();
        private bool Confirm => options.ContainsKey("confirmar");
        private DateTimeOffset Now => _time.GetUtcNow();
        private string? Get(string name) => options.GetValueOrDefault(name);
        private Task SayAsync(string text) => output.WriteLineAsync(text);

        private async Task<int> BadAsync(string problem) => await UsageAsync(output, problem);

        private PurchaseOperator? Operator() =>
            Get("operador")?.Trim() is { Length: >= 2 and <= 40 } who && Get("motivo")?.Trim() is { Length: >= 10 and <= 500 } why ? new PurchaseOperator(who, why) : null;

        private long? Id() => long.TryParse(Get("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        private int? Days(int max) => int.TryParse(Get("dias"), NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d >= 1 && d <= max ? d : null;

        public async Task<int> FindAsync()
        {
            if (Get("loja") is not (StorePurchase.Google or StorePurchase.Apple) || Get("recibo") is not { } receipt || !StoreCalls.IsSegment(receipt, 64))
                return await BadAsync("achar precisa de --loja google|apple e --recibo");
            var name = Get("loja")!;
            IReadOnlyList<string> numbers = [receipt];
            if (name == StorePurchase.Apple)
            {
                // O recibo da Apple traz o número do PEDIDO. Um número de transação direto também serve.
                var client = _purchases.Client(name);
                var found = client is null ? null : await client.FindReceiptAsync(receipt, ct);
                if (found is null && !(client?.IsProof(receipt) ?? receipt.All(char.IsAsciiDigit)))
                {
                    await SayAsync("A Apple não respondeu (ou não está configurada aqui); sem ela não dá para trocar o número do pedido pelo da transação.");
                    return 3;
                }
                numbers = [.. (found ?? []).Append(receipt).Distinct()];
            }
            var rows = new List<PurchaseInfo>();
            foreach (var n in numbers) rows.AddRange(await _store.FindAsync(name, n, ct));
            if (rows.Count == 0) { await SayAsync("NENHUMA compra com esse recibo."); return 1; }
            foreach (var p in rows) await ShowAsync(p);
            return 0;
        }

        public async Task<int> StartAsync()
        {
            if (Id() is not { } id || Operator() is not { } by || !TryBrasilia(Get("pedido-em"), out var requested)) return await BadAsync("iniciar precisa de --id, --pedido-em, --operador e --motivo");
            if (requested > Now.AddMinutes(5)) return await BadAsync("--pedido-em está no futuro");
            var before = await _store.GetRefAsync(id, ct);
            var suspects = before is null ? [] : await services.GetRequiredService<TransferSuspect>().FindAsync(Now, id, ct);
            var r = await _store.StartRefundAsync(id, requested, by, Confirm, Now, _purchases.Limits, ct);
            if (r.Purchase is { } p) await ShowAsync(p);
            if (r.Status == RefundStatus.Ok)
                await SayAsync($"Regra: {(r.WithinNoQuestions ? "dentro dos 7 dias (sempre aceito)" : "depois dos 7 dias, fichas não gastas")}. Menor valor contado: {r.Lowest}. Reembolsos em 180 dias (conta e aparelho): {r.RecentRefunds}.");
            foreach (var s in suspects) await SayAsync($"ATENÇÃO: repasse suspeito de {s.Details["net"]} fichas para a conta {s.Details["to"]}. O reembolso não espera a revisão.");
            return await EndAsync(r.Status, "Agora devolva o dinheiro na loja (com a opção de revogar) ou por fora, e rode: compra reembolso concluir", r.Lowest);
        }

        public async Task<int> ConcludeAsync()
        {
            if (Id() is not { } id || Operator() is not { } by || Get("por") is not ("loja" or "fora")) return await BadAsync("concluir precisa de --id, --por loja|fora, --operador e --motivo");
            if (Get("por") == "fora")
            {
                var r = await _store.ConcludeExternalAsync(id, by, Confirm, Now, ct);
                if (r.Purchase is { } p) await ShowAsync(p);
                return await EndAsync(r.Status, "Estado final: nenhum aviso da loja devolve estas fichas.");
            }
            // Pela loja quem manda é a loja: a palavra do PO sozinha faria a consulta seguinte, ainda "paga", devolver as fichas.
            if (await QueryAsync(id) is { } failed) return failed;
            var refs = await _store.GetRefAsync(id, ct);
            var state = refs is null ? null : await _store.GetStateAsync(refs.Store, refs.TransactionId, refs.Token, ct);
            if (state == "refunded") { await SayAsync("CONCLUÍDO: a loja confirma a devolução."); return 0; }
            await SayAsync(state is "refunding" ? "AINDA NÃO: a loja não confirma a devolução. A compra segue em curso e a varredura conclui sozinha." : $"RECUSADO: a compra está em '{state ?? "inexistente"}'.");
            return 1;
        }

        public async Task<int> UndoAsync()
        {
            if (Id() is not { } id || Operator() is not { } by) return await BadAsync("desfazer precisa de --id, --operador e --motivo");
            if (await QueryAsync(id) is { } failed) return failed; // sem resposta da loja não se devolve ficha (SEC-R244-11 b)
            var r = await _store.UndoRefundAsync(id, by, Confirm, Now, ct);
            if (r.Purchase is { } p) await ShowAsync(p);
            return await EndAsync(r.Status, "As fichas voltaram.");
        }

        public async Task<int> CreditAsync()
        {
            if (Id() is not { } id || !Guid.TryParse(Get("conta"), out var account) || Operator() is not { } by) return await BadAsync("creditar precisa de --id, --conta <uuid>, --operador e --motivo");
            var swap = Get("trocar-de") is not null;
            var wrong = Guid.Empty;
            if (swap && (!Guid.TryParse(Get("trocar-de"), out wrong) || wrong == account)) return await BadAsync("--trocar-de é a conta errada, e --conta, a certa: duas contas diferentes");
            // Só credita dinheiro que a Apple confirma agora; no Google não há dúvida a resolver, e o comando recusa sem perguntar.
            if ((await _store.GetRefAsync(id, ct))?.Store == StorePurchase.Apple && await QueryAsync(id) is { } failed) return failed;
            // O repasse é o da conta errada: calculado antes de a compra sair dela.
            var suspects = swap && await _store.IsManualCreditOfAsync(id, wrong, ct) ? await services.GetRequiredService<TransferSuspect>().FindAsync(Now, id, ct) : [];
            var r = swap ? await _store.SwapManualCreditAsync(id, wrong, account, by, Confirm, Now, _purchases.Limits, ct)
                : await _store.CreditDoubtfulAsync(id, account, by, Confirm, Now, _purchases.Limits, ct);
            if (r.Purchase is { } p) await ShowAsync(p);
            if (r is { Status: RefundStatus.Ok, Swap: { } s })
            {
                await SayAsync($"Troca: saem {s.Debited} fichas da conta {s.From}, que fica devendo {s.Debt}.");
                if (s.Debt > 0) await SayAsync($"ATENÇÃO: a conta errada já não tem {s.Debt} fichas deste crédito. O que ela ganhar abate essa dívida, e ela não compra enquanto dever.");
                if (s.Seated) await SayAsync("ATENÇÃO: a conta errada está em mesa. O que está na mesa não é tocado; a dívida é cobrada quando ela sair.");
                foreach (var f in suspects) await SayAsync($"ATENÇÃO: repasse suspeito de {f.Details["net"]} fichas da conta errada para a conta {f.Details["to"]}{(f.Details["to"] is Guid to && to == account ? ", a MESMA que vai receber" : "")}. Na dúvida, não confirme.");
            }
            if (r is { Status: RefundStatus.Ok, Purchase: { } credited })
            {
                await SayAsync($"Crédito: {credited.Chips} fichas na conta {account}. Abateu de dívida: {r.DebtPaid}. Saldo: {r.Balance}.");
                if (credited.PartialRefund is { } part) await SayAsync($"ATENÇÃO: a Apple já devolveu {Percent(part)} do valor desta compra, e o comando credita o pacote inteiro.");
                if (credited.PresentedAt is null) await SayAsync("ATENÇÃO: nenhum app apresentou esta transação desde que isso é gravado. Peça ao jogador para abrir o app nessa conta e rode o ensaio de novo. Se a compra já tinha sido devolvida, o app pode tê-la encerrado e não a reenvia: decida pelo recibo.");
                else if (credited.PresentedBy != account) await SayAsync($"ATENÇÃO: quem apresentou a transação foi {Presenter(credited)}, e não a conta indicada.");
                if (credited.PresentedByOthers) await SayAsync("ATENÇÃO: mais de uma conta apresentou esta transação.");
                if (r.DebtBefore > 0) await SayAsync($"ATENÇÃO: a conta tinha dívida de {r.DebtBefore} fichas de reembolso; depois do crédito, resta {r.DebtBefore - r.DebtPaid}.");
                if (r.PurchasesSuspended) await SayAsync("ATENÇÃO: a conta, ou um aparelho dela, está com compras suspensas por reembolsos repetidos. O crédito não libera compras novas (compra revisar).");
                if (r.AccountBanned) await SayAsync("ATENÇÃO: a conta está suspensa. Ela recebe as fichas, mas não entra no jogo.");
            }
            if (r.PaidBeforeAccount) await SayAsync("ATENÇÃO: o pagamento é anterior à criação desta conta. Pode ser um aparelho restaurado, ou o recibo de outra pessoa.");
            if (swap && r.Status == RefundStatus.WrongState) await SayAsync("A troca só vale para compra creditada. Se ela está EM DÚVIDA, use compra creditar sem --trocar-de.");
            return await EndAsync(r.Status, "Quando o jogador abrir o app, a transação é finalizada e o pacote volta à venda.");
        }

        public async Task<int> ReleaseAsync()
        {
            if (Id() is not { } id || Operator() is not { } by) return await BadAsync("liberar precisa de --id, --operador e --motivo");
            var r = await _store.ReleaseDoubtfulAsync(id, by, Confirm, Now, ct);
            if (r.Purchase is { } p) await ShowAsync(p);
            return await EndAsync(r.Status, "Nenhuma ficha creditada. Quando o jogador abrir o app e tocar em ENTENDI, o pacote volta à venda. O dinheiro só volta se ele pedir o reembolso à Apple.");
        }

        public async Task<int> RecheckAsync()
        {
            if (Days(90) is not { } days) return await BadAsync("conferir precisa de --dias de 1 a 90");
            int ok = 0, failed = 0;
            foreach (var p in await _store.ListCreditedAsync(Now.AddDays(-days), ct))
            {
                var proof = p.Store == StorePurchase.Google ? p.Token : p.TransactionId;
                var r = new ConfirmResult(StoreVerdict.Unavailable);
                try { if (proof is not null) r = await _purchases.ProcessAsync(p.Store, proof, false, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { await SayAsync($"Compra {p.Id}: falhou ({ex.GetType().Name})."); } // as outras seguem
                if (r.Verdict == StoreVerdict.Found) ok++; else failed++;
                if (r.Result?.Outcome == ChipPurchaseOutcome.Refunded) await SayAsync($"Compra {p.Id}: a loja diz reembolsada; fichas retiradas.");
            }
            await SayAsync($"Conferidas: {ok}. Sem resposta da loja ou com falha: {failed}{(failed > 0 ? " (rode de novo)" : "")}.");
            return failed > 0 ? 3 : 0;
        }

        public async Task<int> ReviewAsync()
        {
            if (!Guid.TryParse(Get("conta"), out var user) || Operator() is not { } by) return await BadAsync("revisar precisa de --conta <uuid>, --operador e --motivo");
            var n = await _store.ClearStrikesAsync(user, by, Confirm, Now, ct);
            await SayAsync($"Reembolsos que deixam de contar: {n}.");
            return await EndAsync(n > 0 ? RefundStatus.Ok : RefundStatus.NothingToClear, "A conta e os aparelhos dela podem comprar de novo.");
        }

        public async Task<int> SalesAsync(bool enabled)
        {
            if (Operator() is not { } by) return await BadAsync("venda precisa de --operador e --motivo");
            await _store.SetSalesAsync(enabled, by, Confirm, Now, ct);
            return await EndAsync(RefundStatus.Ok, enabled ? "Venda LIGADA." : "Venda DESLIGADA: ninguém abre compra nova; as já pagas creditam e os reembolsos seguem.");
        }

        public async Task<int> SandboxAsync(bool enabled)
        {
            var days = Days(14);
            if (Operator() is not { } by || (enabled && days is null)) return await BadAsync("sandbox precisa de --operador, --motivo e, para ligar, --dias de 1 a 14");
            DateTimeOffset? until = enabled ? Now.AddDays(days!.Value) : null;
            await _store.SetSandboxAsync(until, by, Confirm, Now, ct);
            return await EndAsync(RefundStatus.Ok, until is { } t ? $"Compras de teste liberadas até {t:yyyy-MM-dd HH:mm} UTC, com teto diário." : "Compras de teste DESLIGADAS.");
        }

        /// <summary>Consulta a loja e aplica a resposta; <c>null</c> = seguiu. É gravado mesmo no ensaio: é a verdade da loja, não do comando.</summary>
        private async Task<int?> QueryAsync(long id)
        {
            if (await _store.GetRefAsync(id, ct) is not { } p) { await SayAsync("RECUSADO: compra não existe."); return 1; }
            var proof = p.Store == StorePurchase.Google ? p.Token : p.TransactionId;
            if (proof is not null && (await _purchases.ProcessAsync(p.Store, proof, false, ct)).Verdict == StoreVerdict.Found) return null;
            await SayAsync("RECUSADO: a loja não respondeu ou não reconhece a transação; tente de novo.");
            return 3;
        }

        private Task ShowAsync(PurchaseInfo p) => SayAsync(
            $"Compra {p.Id} · {p.Store} {p.TransactionId} · {p.Sku} ({p.Chips} fichas){(p.IsTest ? " · TESTE" : "")}\n" +
            $"  estado: {p.State}{(p.RefundVia is null ? "" : "/" + p.RefundVia)}{(p.RejectReason is null ? "" : " (" + p.RejectReason + ")")} · conta: {p.UserId?.ToString() ?? "conta excluída ou desconhecida"}\n" +
            $"  criada {p.CreatedAt:yyyy-MM-dd HH:mm} · creditada {p.CreditedAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-"} (UTC) · fichas já retiradas: {p.RefundDebited} · dívida: {p.Debt}\n" +
            $"  paga {Date(p.PurchasedAt)} · valor {(p.PriceMicros is { } m ? (m / 1_000_000m).ToString("0.00", CultureInfo.InvariantCulture) + " " + p.Currency : "-")} · devolvida pela loja {Date(p.StoreRefundedAt)} · liberada {Date(p.ReleasedAt)}" +
            (p.InDoubt || p.PresentedAt is not null ? $"\n  apresentada por: {(p.PresentedAt is null ? "nenhum app ainda (ou antes de isto ser gravado)" : $"{Presenter(p)} em {Date(p.PresentedAt)}{(p.PresentedByOthers ? " · OUTRA conta também a apresentou" : "")}")}" : "") +
            (p.SwappedAt is null ? "" : $"\n  trocada de {(p.SwappedFrom is { } old ? $"conta: saiu de {old}" : "uma conta já excluída")} em {Date(p.SwappedAt)} · dívida que ficou nela: {p.SwapDebt}") +
            (p.PartialRefund is { } part ? $"\n  devolução PARCIAL pela loja: {Percent(part)} do valor" : "") +
            (p.InDoubt ? "\n  EM DÚVIDA: confira o caso e use compra creditar ou compra liberar (infra/README.md)" : ""));

        private static string Presenter(PurchaseInfo p) => p.PresentedBy is { } account ? $"a conta {account}" : "uma conta já excluída";

        /// <summary>De milésimos de %, como a loja manda.</summary>
        private static string Percent(int thousandths) => (thousandths / 1000m).ToString("0.###", CultureInfo.InvariantCulture) + "%";

        private static string Date(DateTimeOffset? at) => at?.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";

        private async Task<int> EndAsync(RefundStatus status, string next, long lowest = 0)
        {
            if (status != RefundStatus.Ok)
            {
                await SayAsync("RECUSADO: " + status switch
                {
                    RefundStatus.NotFound => "compra não existe.",
                    RefundStatus.WrongState => "o estado da compra não permite este comando.",
                    RefundStatus.NoAccount => "a compra não tem mais conta.",
                    RefundStatus.Seated => "o jogador está em mesa; espere ele sair.",
                    RefundStatus.Spent => $"fora dos 7 dias e com ficha do pacote gasta (menor valor contado: {lowest}).",
                    RefundStatus.StoreRefunded => "a loja já devolveu o dinheiro.",
                    RefundStatus.GoogleReturnsIt => "só vale para a Apple; no Google o dinheiro da compra recusada volta sozinho em até 3 dias.",
                    RefundStatus.TestPurchase => "compra de teste: ninguém pagou.",
                    RefundStatus.FinalRefusal => "esta recusa é definitiva, não uma dúvida; o app já pode finalizar.",
                    RefundStatus.OtherAccount => "a compra é de outra conta, ou de uma conta que saiu.",
                    RefundStatus.AccountClosed => "a conta indicada não existe, está saindo ou foi excluída.",
                    RefundStatus.NotManual => "o crédito não foi feito por compra creditar com conta escolhida: é de quem comprou no app, e ficha de quem comprou não muda de conta.",
                    RefundStatus.SwapPending => "a troca anterior desta compra ainda tem dívida; chame o Security.",
                    RefundStatus.AlreadyReleased => "o pacote já está liberado.",
                    _ => "nada a liberar.",
                });
                return 1;
            }
            await SayAsync(Confirm ? "GRAVADO. " + next : "ENSAIO: nada foi gravado. Se está certo, repita com --confirmar.");
            return 0;
        }

        /// <summary>Data (fim do dia não: 00:00) ou data e hora de Brasília, que não tem horário de verão desde 2019.</summary>
        private static bool TryBrasilia(string? text, out DateTimeOffset at)
        {
            at = default;
            if (!DateTime.TryParseExact(text, ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return false;
            at = new DateTimeOffset(local, TimeSpan.FromHours(-3)).ToUniversalTime();
            return true;
        }
    }
}
