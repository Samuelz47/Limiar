using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Limiar.Bots;
using Limiar.HeadlessClient;
using Limiar.LoadTest;

// Limiar.LoadTest (M4-T14, docs/04 B4). Códigos de saída: 0 critérios atendidos, 1 critério falhou, 2 uso.

const string Usage = """
    Limiar.LoadTest — carga contra um servidor Limiar (docs/04 B4; roteiro em docs/qa/load-report.md)

      --url URL              servidor (padrão http://localhost:8080)
      --clients N            conexões/clientes headless (padrão 1000)
      --duration-min M       duração da carga em minutos, decimal aceito (padrão 30)
      --jwt-key CHAVE        chave HS256 do servidor (padrão: variável Jwt__Key)
      --users-file ARQ       um uuid por linha (usuários com carteira no PostgreSQL; seed-users.sql). Sem ele: ids
                             hc-… (servidor sem banco)
      --tier T               sala (padrão rookie)
      --buy-in N             buy-in (padrão 600)
      --seed S               seed dos perfis (padrão 42)
      --think-ms A-B         atraso antes de agir, como uma pessoa (padrão 800-2500)
      --stagger-ms N         intervalo entre conexões na subida (padrão 20)
      --rss-docker NOME      container da api para ler o RSS (docker exec NOME cat /proc/1/status)
      --rss-pid PID          ou: processo local da api
      --rss-every-sec N      intervalo das leituras de RSS (padrão 5)
      --rss-window-min M     janela de estabilidade do RSS (padrão 15)
      --probe-rps R          GETs/s da sonda de 5xx (padrão 5; 0 = desliga)
      --chaos-window         a api vai cair durante a execução (docker kill): quedas de conexão e reconexões não
                             contam como problema; o resto dos critérios continua valendo
      --drop-all-at-min M    no minuto M corta todas as conexões de uma vez (queda de rede/proxy com a api no ar)
      --expect-429           429 na conexão não reprova (cenário com o limite por IP de produção, todos no mesmo IP)
      --abusers N            N contas a mais insistindo no limite de comandos (uuids depois dos --clients do --users-file)
      --flooders N           N contas a mais passando do limite: reabrem a conexão assim que ela é fechada
      --abuse-from-min M     minuto em que o abuso começa (padrão 4)
      --abuse-to-min M       minuto em que o abuso para (padrão: o fim)
      --out ARQ              relatório JSON
      --quiet                sem log de progresso
    """;

try
{
    if (args.Contains("--help") || args.Contains("-h"))
    {
        Console.WriteLine(Usage);
        return 0;
    }

    var url = new Uri("http://localhost:8080");
    var clients = 1000;
    var duration = TimeSpan.FromMinutes(30);
    var jwtKey = Environment.GetEnvironmentVariable("Jwt__Key");
    string? usersFile = null, rssDocker = null, outPath = null;
    int? rssPid = null;
    var rssEvery = TimeSpan.FromSeconds(5);
    var rssWindow = TimeSpan.FromMinutes(15);
    var probeRps = 5.0;
    var chaosWindow = false;
    var expect429 = false;
    TimeSpan? dropAllAt = null;
    int abuserCount = 0, flooderCount = 0;
    var abuseFrom = TimeSpan.FromMinutes(4);
    TimeSpan? abuseTo = null;
    var quiet = false;
    var stagger = TimeSpan.FromMilliseconds(20);
    ulong seed = 42;
    var player = new HeadlessOptions { ThinkMinMs = 800, ThinkMaxMs = 2_500 };
    for (var i = 0; i < args.Length; i++)
    {
        var key = args[i];
        string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{key} exige um valor.");
        int Int() => int.Parse(Value(), CultureInfo.InvariantCulture);
        double Dbl() => double.Parse(Value(), CultureInfo.InvariantCulture);
        switch (key)
        {
            case "--url": url = new Uri(Value()); break;
            case "--clients": clients = Positive(Int(), key); break;
            case "--duration-min": duration = TimeSpan.FromMinutes(Dbl()); break;
            case "--jwt-key": jwtKey = Value(); break;
            case "--users-file": usersFile = Value(); break;
            case "--tier": player = player with { Tier = Value() }; break;
            case "--buy-in": player = player with { BuyIn = Positive(Int(), key) }; break;
            case "--seed": seed = ulong.Parse(Value(), CultureInfo.InvariantCulture); break;
            case "--think-ms":
                var parts = Value().Split('-');
                var min = int.Parse(parts[0], CultureInfo.InvariantCulture);
                var max = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : min;
                if (min < 0 || max < min) throw new ArgumentException("--think-ms deve ser A-B com 0 ≤ A ≤ B.");
                player = player with { ThinkMinMs = min, ThinkMaxMs = max };
                break;
            case "--stagger-ms": stagger = TimeSpan.FromMilliseconds(Int()); break;
            case "--rss-docker": rssDocker = Value(); break;
            case "--rss-pid": rssPid = Positive(Int(), key); break;
            case "--rss-every-sec": rssEvery = TimeSpan.FromSeconds(Positive(Int(), key)); break;
            case "--rss-window-min": rssWindow = TimeSpan.FromMinutes(Dbl()); break;
            case "--probe-rps": probeRps = Dbl(); break;
            case "--chaos-window": chaosWindow = true; break;
            case "--drop-all-at-min": dropAllAt = TimeSpan.FromMinutes(Dbl()); break;
            case "--expect-429": expect429 = true; break;
            case "--abusers": abuserCount = Int(); break;
            case "--flooders": flooderCount = Int(); break;
            case "--abuse-from-min": abuseFrom = TimeSpan.FromMinutes(Dbl()); break;
            case "--abuse-to-min": abuseTo = TimeSpan.FromMinutes(Dbl()); break;
            case "--out": outPath = Value(); break;
            case "--quiet": quiet = true; break;
            default: throw new ArgumentException($"Opção desconhecida: {key}");
        }
    }
    if (duration <= TimeSpan.Zero) throw new ArgumentException("--duration-min deve ser > 0.");
    if (string.IsNullOrWhiteSpace(jwtKey)) throw new ArgumentException("Informe --jwt-key (ou a variável Jwt__Key).");

    IReadOnlyList<string> users = usersFile is null
        ? []
        : [.. File.ReadAllLines(usersFile).Select(l => l.Trim()).Where(l => Guid.TryParse(l, out _))];
    var needed = clients + abuserCount + flooderCount;
    if (usersFile is not null && users.Count < needed)
        throw new ArgumentException($"{usersFile} tem {users.Count} uuids; são precisos {needed}.");
    if (abuserCount + flooderCount > 0 && usersFile is null)
        throw new ArgumentException("--abusers/--flooders exigem --users-file.");
    var abuseOn = abuserCount + flooderCount > 0;

    var clock = Stopwatch.StartNew();
    var latency = new LatencyRecorder(() => clock.Elapsed.TotalSeconds);
    player = player with { OnLatency = latency.Record };
    var tokens = TokenSource.Signed(jwtKey!);
    var refusals = new RefusalStats(() => clock.Elapsed.TotalSeconds);
    var connector = new CountingConnector(url, tokens, refusals);
    var atLimitGroup = new AbuseGroup(url, tokens, () => clock.Elapsed.TotalSeconds);
    var floodGroup = new AbuseGroup(url, tokens, () => clock.Elapsed.TotalSeconds);
    var abuse = new AbuseDriver(
        atLimitGroup, [.. users.Skip(clients).Take(abuserCount)],
        floodGroup, [.. users.Skip(clients + abuserCount).Take(flooderCount)], player);
    using var stopAbuse = new CancellationTokenSource();
    Task? abuseTask = null;
    double abuseStartSec = 0, abuseStopSec = 0;
    var connectionsDropped = 0;
    var startedUtc = DateTime.UtcNow;
    var parameters = BotParameters.Load(Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));

    var rssProbe = new RssProbe(rssDocker, rssPid);
    var rss = new List<RssSample>();
    var rssGaps = 0;
    var nextRss = TimeSpan.Zero;
    var http = new HttpProbe(url, tokens, users, probeRps, authenticated: users.Count > 0);
    using var stopProbe = new CancellationTokenSource();
    var probeTask = Task.Run(() => http.RunAsync(stopProbe.Token));

    var minuteLog = new List<object>();
    var lastMinute = 0;
    async Task StopAbuseAsync()
    {
        if (abuseTask is null || stopAbuse.IsCancellationRequested) return;
        abuseStopSec = clock.Elapsed.TotalSeconds;
        atLimitGroup.Connector.Closing();
        floodGroup.Connector.Closing();
        await stopAbuse.CancelAsync();
    }
    async Task Tick(TimeSpan elapsed)
    {
        // Fim da carga: daqui em diante o HeadlessRunner fecha as conexões, e isso não é queda.
        if (elapsed >= duration - TimeSpan.FromSeconds(1)) connector.Closing();
        if (abuseOn && abuseTask is null && elapsed >= abuseFrom)
        {
            abuseStartSec = clock.Elapsed.TotalSeconds;
            abuseTask = Task.Run(() => abuse.RunAsync(stopAbuse.Token));
            Console.WriteLine($"[load] abuso: {abuserCount} contas no limite e {flooderCount} acima dele");
        }
        if (abuseTo is { } to && elapsed >= to) await StopAbuseAsync();
        if (dropAllAt is { } at && connectionsDropped == 0 && elapsed >= at)
        {
            connectionsDropped = connector.AbortAll();
            Console.WriteLine($"[load] {connectionsDropped} conexões cortadas de uma vez (api no ar)");
        }
        if (rssProbe.Enabled && elapsed >= nextRss)
        {
            nextRss = elapsed + rssEvery;
            if (await rssProbe.ReadAsync(CancellationToken.None) is { } bytes) rss.Add(new RssSample(clock.Elapsed.TotalSeconds, bytes));
            else rssGaps++;
        }
        var minute = (int)elapsed.TotalMinutes;
        if (minute > lastMinute)
        {
            var ev = LatencySummary.Of(latency.Values("event", lastMinute * 60.0, minute * 60.0));
            var lastRss = rss.Count > 0 ? rss[^1].Bytes / 1048576.0 : 0;
            minuteLog.Add(new { minute, eventP95 = Math.Round(ev.P95, 1), eventCount = ev.Count, rssMb = Math.Round(lastRss, 1), http5xx = http.ServerErrors });
            if (!quiet)
                Console.WriteLine($"[load] min {minute}: comando→evento p95={ev.P95:F1} ms (n={ev.Count}) RSS={lastRss:F0} MB 5xx={http.ServerErrors} falhas-http={http.ConnectionFailures}");
            lastMinute = minute;
        }
    }

    var o = new RunOptions
    {
        Url = url,
        Clients = clients,
        Seed = seed,
        Duration = duration,
        Timeout = duration + TimeSpan.FromMinutes(10), // a subida (stagger) conta dentro da duração; isto é só a rede de segurança
        StartStagger = stagger,
        Player = player,
        Quiet = quiet,
        UserIdFor = users.Count > 0 ? i => users[i] : null,
        OnTick = Tick,
    };
    Console.WriteLine($"[load] {clients} clientes → {url} por {duration.TotalMinutes:F1} min (think {player.ThinkMinMs}-{player.ThinkMaxMs} ms, " +
                      $"RSS {(rssProbe.Enabled ? rssDocker ?? $"pid {rssPid}" : "desligado")}, sonda {probeRps}/s{(chaosWindow ? ", janela de caos" : "")})");

    var run = await HeadlessRunner.RunAsync(o, connector.ConnectAsync, parameters);
    await StopAbuseAsync();
    if (abuseTask is not null) await abuseTask;
    stopProbe.Cancel();
    await probeTask;
    var serverLog = rssDocker is null ? null : await ServerLog.ReadAsync(rssDocker, startedUtc);
    var endSec = clock.Elapsed.TotalSeconds;

    using var headless = JsonDocument.Parse(run.Json);
    var root = headless.RootElement;
    var totals = root.GetProperty("totals");
    var events = LatencySummary.Of(latency.Values("event"));
    var acks = LatencySummary.Of(latency.Values("ack"));
    RssVerdict? rssVerdict = rss.Count > 0 ? RssVerdict.Of(rss, rssWindow) : null;

    // Problemas do headless: sem caos, qualquer um reprova (erros de comando, BOT_FALLBACK, dessincronia, queda).
    // Na janela de caos, a queda da api é o próprio teste: quedas/reconexões e erros de envio no instante do kill não contam.
    var tolerateDrops = chaosWindow || dropAllAt is not null;
    var headlessProblems = run.Problems
        .Where(p => !tolerateDrops || !(p.Contains("queda(s) de conexão", StringComparison.Ordinal) || p.Contains("erro: conexão caiu", StringComparison.Ordinal) || p.Contains("erro: envio:", StringComparison.Ordinal)
                                      || p.Contains("erro: reconexão", StringComparison.Ordinal)))
        .ToList();
    // Na janela de caos, o comando que estava em voo para a mesa que morreu com o processo volta NOT_SEATED do
    // processo novo (a mesa não existe mais): resposta certa, contada em observations.
    var deadTable = chaosWindow ? headlessProblems.Where(p => p.Contains(": NOT_SEATED", StringComparison.Ordinal)).ToList() : [];
    headlessProblems.RemoveAll(deadTable.Contains);
    // Na janela de caos e no cenário curto de abuso o crescimento do RSS não é critério (o processo está aquecendo).
    var failures = new LoadCriteria().Check(events, rssVerdict, http.ServerErrors, checkRssGrowth: !chaosWindow && !abuseOn && dropAllAt is null).ToList();
    // Jogando num ritmo normal, o esperado é nenhuma recusa (D-136). Um bot barrado é achado sobre o limite.
    if (refusals.RateLimitedAcks > 0) failures.Add($"{refusals.RateLimitedAcks} ack(s) RATE_LIMITED para quem joga");
    if (!expect429 && refusals.Connect429 > 0) failures.Add($"{refusals.Connect429} conexão(ões) recusada(s) com 429");
    if (flooderCount == 0 && serverLog is { RateLimitDisconnects: > 0 } log)
        failures.Add($"{log.RateLimitDisconnects} conexão(ões) fechada(s) por excesso (log 4102 da api)");

    object? Window(double fromSec, double toSec)
    {
        if (toSec <= fromSec) return null;
        var ev = LatencySummary.Of(latency.Values("event", fromSec, toSec));
        var ack = LatencySummary.Of(latency.Values("ack", fromSec, toSec));
        var mem = rss.Where(s => s.AtSec >= fromSec && s.AtSec < toSec).Select(s => s.Bytes / 1048576.0).ToList();
        return new
        {
            fromSec = Math.Round(fromSec, 1),
            toSec = Math.Round(toSec, 1),
            commandToEvent = ev,
            commandToAck = ack,
            rssMeanMb = mem.Count == 0 ? 0 : Math.Round(mem.Average(), 1),
            rssMaxMb = mem.Count == 0 ? 0 : Math.Round(mem.Max(), 1),
        };
    }
    if (headlessProblems.Count > 0) failures.Add($"{headlessProblems.Count} problema(s) do headless (ver headless.problems)");
    if (!rssProbe.Enabled) failures.Add("RSS não medido (--rss-docker ou --rss-pid)");

    var report = new
    {
        ok = failures.Count == 0,
        url = url.ToString(),
        clients,
        durationMinutes = Math.Round(duration.TotalMinutes, 2),
        chaosWindow,
        criteria = new { p95LimitMs = 150, rssLimitMb = 800, rssGrowthLimitPercent = 5, http5xx = 0 },
        failures,
        refusals = new
        {
            rateLimitedAcks = refusals.RateLimitedAcks,
            connect429 = refusals.Connect429,
            droppedAfterRateLimited = refusals.DroppedAfterRateLimited,
            connectionDrops = refusals.Drops.Count,
            server = serverLog,
        },
        massReturn = refusals.MassReturn(),
        connectionsDropped = dropAllAt is null ? (int?)null : connectionsDropped,
        abuse = !abuseOn ? null : new
        {
            accounts = abuse.Summary(abuseStopSec - abuseStartSec),
            // "before" ignora os 3 primeiros minutos (rampa de entrada).
            before = Window(180, abuseStartSec),
            during = Window(abuseStartSec, abuseStopSec),
            after = Window(abuseStopSec + 5, endSec),
        },
        observations = new { notSeatedAfterKill = deadTable.Count, samples = deadTable.Take(20) },
        latencyMs = new
        {
            commandToEvent = events,
            commandToAck = acks,
        },
        rss = rssVerdict is null ? null : new
        {
            maxMb = Math.Round(rssVerdict.MaxBytes / 1048576.0, 1),
            windowStartMb = Math.Round(rssVerdict.WindowStartBytes / 1048576.0, 1),
            windowMaxMb = Math.Round(rssVerdict.WindowMaxBytes / 1048576.0, 1),
            growthPercent = rssVerdict.GrowthPercent,
            windowSeconds = rssVerdict.WindowSeconds,
            windowReduced = rssVerdict.WindowReduced,
            samples = rss.Count,
            gaps = rssGaps,
        },
        http = new
        {
            requests = http.Requests,
            ok = http.Ok,
            status4xx = http.ClientErrors,
            status5xx = http.ServerErrors,
            connectionFailures = http.ConnectionFailures,
            byStatus = http.ByStatus.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value),
        },
        perMinute = minuteLog,
        headless = new
        {
            handsCompleted = root.GetProperty("handsCompleted").GetInt32(),
            tables = root.GetProperty("tables").GetInt32(),
            decisions = totals.GetProperty("decisions").GetInt32(),
            eventsReceived = totals.GetProperty("eventsReceived").GetInt32(),
            resyncs = totals.GetProperty("resyncs").GetInt32(),
            reconnects = totals.GetProperty("reconnects").GetInt32(),
            unexpectedDisconnects = totals.GetProperty("unexpectedDisconnects").GetInt32(),
            rebuys = totals.GetProperty("rebuys").GetInt32(),
            rejoins = totals.GetProperty("rejoins").GetInt32(),
            lateSkips = totals.GetProperty("lateSkips").GetInt32(),
            botFallbacks = totals.GetProperty("botFallbacks").GetInt32(),
            desyncs = totals.GetProperty("desyncs").GetInt32(),
            errors = totals.GetProperty("errors").GetInt32(),
            rejectedByCode = JsonSerializer.Deserialize<Dictionary<string, int>>(root.GetProperty("rejectedByCode").GetRawText()),
            problemCount = run.Problems.Count,
            countedProblems = headlessProblems.Count,
            countedProblemSamples = headlessProblems.Take(50),
            problems = run.Problems.Take(50),
        },
    };
    var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    }) + "\n";
    if (outPath is not null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, json, new UTF8Encoding(false));
    }
    Console.WriteLine(json);
    foreach (var f in failures) Console.Error.WriteLine($"[load] REPROVADO: {f}");
    return failures.Count == 0 ? 0 : 1;
}
catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or UriFormatException or IOException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

static int Positive(int v, string key) => v > 0 ? v : throw new ArgumentException($"{key} deve ser > 0.");
