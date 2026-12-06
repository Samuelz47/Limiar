using System.Globalization;
using Limiar.Bots;
using Limiar.HeadlessClient;

// Limiar.HeadlessClient (M2-T10): N clientes que jogam pelo SignalR real com a BotPolicy da produção.
// Códigos de saída: 0 ok, 1 meta não atingida ou erro durante o jogo, 2 uso.

const string Usage = """
    Limiar.HeadlessClient — clientes headless contra um servidor Limiar (docs/06 M2-T10)

      --url URL              servidor (padrão http://localhost:5000)
      --clients N            clientes simultâneos (padrão 50)
      --hands N              mãos distintas terminadas, somando as mesas, para encerrar (padrão 500)
      --jwt-key CHAVE        chave HS256 do servidor (Jwt__Key); assina os tokens localmente. Padrão: variável Jwt__Key
      --dev-token            em vez disso, pede o token a POST /dev/token (só em Development)
      --tier T               sala (padrão rookie)
      --buy-in N             buy-in (padrão 600)
      --seed S               seed dos perfis dos clientes (padrão 42)
      --timeout-sec N        tempo máximo (padrão 1800)
      --verify-every N       a cada N decisões compara o modelo por eventos com um Resync (0 = nunca; padrão 0)
      --chaos-every-sec N    derruba a conexão de um cliente sorteado a cada N s (padrão 0 = nunca)
      --think-ms A-B         atraso aleatório antes de agir (padrão 0)
      --bots arquivo         bots.json (padrão: config/bots.json ao lado do executável)
      --out arquivo          relatório JSON
      --quiet                sem log de progresso

    Modo rápido (CI): --clients 6 --hands 30. Modo completo: --clients 50 --hands 500.
    """;

try
{
    if (args.Contains("--help") || args.Contains("-h"))
    {
        Console.WriteLine(Usage);
        return 0;
    }

    var o = new RunOptions();
    var player = new HeadlessOptions();
    string? jwtKey = Environment.GetEnvironmentVariable("Jwt__Key");
    var devToken = false;
    string? botsPath = null;
    for (var i = 0; i < args.Length; i++)
    {
        var key = args[i];
        string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{key} exige um valor.");
        int Int() => int.Parse(Value(), CultureInfo.InvariantCulture);
        switch (key)
        {
            case "--url": o = o with { Url = new Uri(Value()) }; break;
            case "--clients": o = o with { Clients = Positive(Int(), key) }; break;
            case "--hands": o = o with { Hands = Positive(Int(), key) }; break;
            case "--jwt-key": jwtKey = Value(); break;
            case "--dev-token": devToken = true; break;
            case "--tier": player = player with { Tier = Value() }; break;
            case "--buy-in": player = player with { BuyIn = Positive(Int(), key) }; break;
            case "--seed": o = o with { Seed = ulong.Parse(Value(), CultureInfo.InvariantCulture) }; break;
            case "--timeout-sec": o = o with { Timeout = TimeSpan.FromSeconds(Positive(Int(), key)) }; break;
            case "--verify-every": player = player with { VerifyEvery = Int() }; break;
            case "--chaos-every-sec": o = o with { ChaosEverySeconds = Int() }; break;
            case "--think-ms":
                var parts = Value().Split('-');
                var min = int.Parse(parts[0], CultureInfo.InvariantCulture);
                var max = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : min;
                if (min < 0 || max < min) throw new ArgumentException("--think-ms deve ser A-B com 0 ≤ A ≤ B.");
                player = player with { ThinkMinMs = min, ThinkMaxMs = max };
                break;
            case "--bots": botsPath = Value(); break;
            case "--out": o = o with { Out = Value() }; break;
            case "--quiet": o = o with { Quiet = true }; break;
            default: throw new ArgumentException($"Opção desconhecida: {key}");
        }
    }
    o = o with { Player = player };

    if (!devToken && string.IsNullOrWhiteSpace(jwtKey))
        throw new ArgumentException("Informe --jwt-key (ou a variável Jwt__Key) ou use --dev-token.");

    var parameters = BotParameters.Load(botsPath ?? Path.Combine(AppContext.BaseDirectory, "config", "bots.json"));
    var tokens = devToken ? TokenSource.DevEndpoint(o.Url) : TokenSource.Signed(jwtKey!);
    Console.WriteLine($"[headless] {o.Clients} clientes → {o.Url} (meta {o.Hands} mãos, seed {o.Seed}, verify-every {player.VerifyEvery}, caos {o.ChaosEverySeconds}s)");

    var result = await HeadlessRunner.RunAsync(o, HeadlessRunner.UrlConnector(o.Url, tokens), parameters);
    Console.WriteLine(result.Json);
    foreach (var p in result.Problems.Take(20)) Console.Error.WriteLine($"[headless] PROBLEMA: {p}");
    return result.Ok ? 0 : 1;
}
catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or UriFormatException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

static int Positive(int v, string key) => v > 0 ? v : throw new ArgumentException($"{key} deve ser > 0.");
