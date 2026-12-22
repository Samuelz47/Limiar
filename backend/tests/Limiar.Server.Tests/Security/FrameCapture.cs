using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Limiar.Contracts;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Server.Tests.Integration;
using Microsoft.AspNetCore.SignalR.Client;

namespace Limiar.Server.Tests.Security;

/// <summary>
/// Gravador de frames para a revisão manual de 04 A6 item 3 (M2-T12). Cada <see cref="Recorder"/> é uma conexão
/// SignalR real (WebSocket do <c>TestServer</c>, <c>?access_token=…&amp;pv=1</c>) e guarda o JSON exato de cada
/// <c>Event</c> recebido e de cada ack de <c>Resync</c> pedido pelo teste. Com a variável de ambiente
/// <see cref="OutputDirVariable"/> definida, <see cref="Write"/> grava um <c>.jsonl</c> por conexão
/// (<c>{"seq","to","kind","frame"}</c>, <c>seq</c> = ordem global de chegada) e a "verdade" do servidor por mão.
/// </summary>
internal sealed class Capture(AppHost host, string scenario)
{
    public const string OutputDirVariable = "LIMIAR_FRAME_CAPTURE_DIR";

    private readonly Lock _gate = new();
    private readonly List<(int Seq, Recorder To, string Kind, JsonElement Frame)> _entries = [];
    private readonly Dictionary<string, Recorder> _current = new(StringComparer.Ordinal);
    private readonly List<Recorder> _recorders = [];
    private readonly JsonArray _truth = [];

    public AppHost Host { get; } = host;
    public string Scenario { get; } = scenario;

    public IReadOnlyList<Recorder> Recorders { get { lock (_gate) return [.. _recorders]; } }

    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>Conexão nova do usuário (a anterior, se houver, recebe <c>SessionReplaced</c>).</summary>
    public async Task<Recorder> ConnectAsync(string userId)
    {
        Recorder rec;
        lock (_gate)
        {
            var n = _recorders.Count(r => r.UserId == userId) + 1;
            rec = new Recorder(this, userId, $"{userId}-c{n}", Host.BuildConnection(userId));
            _recorders.Add(rec);
            _current[userId] = rec;
        }
        Host.Connections.TryGet(userId, out var previous);
        await rec.Connection.StartAsync();
        // O StartAsync termina no handshake, antes do OnConnectedAsync (P-82, P-332).
        await Host.WaitForAsync(() => Host.Connections.TryGet(userId, out var current) && current != previous, $"registro de {userId}");
        return rec;
    }

    public Recorder Of(string userId)
    {
        lock (_gate) return _current[userId];
    }

    internal void Add(Recorder to, string kind, JsonElement frame)
    {
        lock (_gate)
        {
            _entries.Add((_entries.Count + 1, to, kind, frame));
            to.Items.Add((kind, frame));
        }
    }

    internal List<(string Kind, JsonElement Frame)> ItemsOf(Recorder r)
    {
        lock (_gate) return [.. r.Items];
    }

    /// <summary>
    /// Espera o servidor parar (filas vazias), cada gravador atual do grupo de uma mesa ter a versão atual dela
    /// (<see cref="RecorderBehind"/>) e nenhum frame novo chegar por algumas rodadas.
    /// </summary>
    public async Task SettleAsync()
    {
        var stable = 0;
        var last = -1;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await Host.SettleAsync();
            var n = Count;
            stable = n == last && !RecorderBehind() ? stable + 1 : 0;
            if (stable >= 3) return;
            last = n;
            await Task.Delay(15);
        }
        throw new TimeoutException($"Captura {Scenario}: frames não pararam de chegar (gravador atrasado={RecorderBehind()}); {Host.Describe()}");
    }

    /// <summary>
    /// Algum gravador atual (aberto) de um membro do grupo de uma mesa ainda não recebeu a versão atual dela (P-332): o
    /// mesmo atraso no fio que o <see cref="AppHost"/> espera para o <c>GameClient</c> (P-82).
    /// </summary>
    private bool RecorderBehind() => Host.AnyMemberBehind((user, version) =>
    {
        Recorder? rec = null;
        lock (_gate)
            if (user is not null) _current.TryGetValue(user, out rec);
        return rec is { IsClosed: false } && !ItemsOf(rec).Any(i => VersionOf(i.Kind, i.Frame) >= version);
    });

    /// <summary>Versão do envelope gravado; no ack do <c>Resync</c> o envelope vem em <c>payload</c>.</summary>
    private static long VersionOf(string kind, JsonElement frame) =>
        (kind == "event" ? frame : frame.GetProperty("payload")).GetProperty("stateVersion").GetInt64();

    /// <summary>Guarda a mão como o servidor a conhece (cartas reais), para conferir os frames contra ela.</summary>
    public void RecordTruth(string label, TableState state, RegisteredTableView table)
    {
        var hand = state.Hand ?? throw new InvalidOperationException("Sem mão para registrar.");
        var players = new JsonArray();
        foreach (var seat in hand.ActionOrder)
        {
            var p = hand.Players[seat];
            players.Add(new JsonObject
            {
                ["seat"] = seat,
                ["user"] = table.UserAt(seat) ?? "bot",
                ["initial"] = new JsonArray([.. p.Initial.Select(c => JsonValue.Create((int)c.Value))]),
                ["revealedSlot"] = p.RevealedSlot,
                ["revealAuto"] = p.RevealAuto,
                ["hits"] = new JsonArray([.. p.Hits.Select(c => JsonValue.Create((int)c.Value))]),
                ["folded"] = p.Folded,
            });
        }
        lock (_gate)
            _truth.Add(new JsonObject
            {
                ["label"] = label,
                ["handId"] = hand.HandId.ToString(),
                ["handNumber"] = hand.HandNumber,
                ["limit"] = hand.Limit,
                ["buttonSeat"] = hand.ButtonSeat,
                ["actionOrder"] = new JsonArray([.. hand.ActionOrder.Select(s => JsonValue.Create(s))]),
                ["players"] = players,
            });
    }

    /// <summary>Grava os arquivos se <see cref="OutputDirVariable"/> estiver definida; senão não faz nada.</summary>
    public void Write()
    {
        var dir = Environment.GetEnvironmentVariable(OutputDirVariable);
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        lock (_gate)
        {
            foreach (var r in _recorders)
            {
                var sb = new StringBuilder();
                foreach (var (seq, to, kind, frame) in _entries.Where(e => e.To == r))
                    sb.Append("{\"seq\":").Append(seq).Append(",\"to\":\"").Append(to.Label).Append("\",\"kind\":\"")
                      .Append(kind).Append("\",\"frame\":").Append(frame.GetRawText()).Append("}\n");
                File.WriteAllText(Path.Combine(dir, $"{Scenario}__{r.Label}.jsonl"), sb.ToString());
            }
            File.WriteAllText(Path.Combine(dir, $"{Scenario}__verdade.json"),
                _truth.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
    }
}

/// <summary>Leitura dos assentos da mesa registrada (quem é humano, em qual assento).</summary>
internal sealed class RegisteredTableView(AppHost host)
{
    public string TableId => host.Table.TableId;

    public string? UserAt(int seat) => host.Table.Seats[seat]?.UserId;

    public bool IsBotAt(int seat) => host.Table.Seats[seat] is { IsBot: true };

    public int SeatOf(string userId) =>
        Enumerable.Range(0, HandRules.SeatCount).Single(s => host.Table.Seats[s]?.UserId == userId);

    public IReadOnlyList<string> InternalPlayerIds =>
        [.. host.Table.Seats.Where(s => s is not null).Select(s => s!.PlayerId)];
}

/// <summary>Uma conexão SignalR real gravando tudo o que recebe.</summary>
internal sealed class Recorder
{
    private readonly Capture _capture;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Recorder(Capture capture, string userId, string label, HubConnection connection)
    {
        _capture = capture;
        UserId = userId;
        Label = label;
        Connection = connection;
        connection.On<JsonElement>(Limiar.Server.Hubs.TableHub.ClientEventMethod, e => capture.Add(this, "event", e.Clone()));
        connection.Closed += _ =>
        {
            _closed.TrySetResult();
            return Task.CompletedTask;
        };
    }

    public string UserId { get; }
    public string Label { get; }
    public HubConnection Connection { get; }
    public bool IsClosed => _closed.Task.IsCompleted;
    public Task Closed => _closed.Task;

    /// <summary>Escrita só pela <see cref="Capture"/>, sob o lock dela.</summary>
    internal List<(string Kind, JsonElement Frame)> Items { get; } = [];

    public IReadOnlyList<(string Kind, JsonElement Frame)> All => _capture.ItemsOf(this);

    public IReadOnlyList<JsonElement> Events => [.. All.Where(i => i.Kind == "event").Select(i => i.Frame)];

    public static string Type(JsonElement e) => e.GetProperty("type").GetString()!;

    /// <summary><c>legal</c> do turno <paramref name="turnId"/> como chegou a esta conexão (TurnStarted ou snapshot).</summary>
    public JsonElement? LegalFor(long turnId)
    {
        foreach (var (_, e) in All.AsEnumerable().Reverse())
        {
            var env = e.TryGetProperty("type", out _) ? e : e.GetProperty("payload"); // ack do Resync: o envelope está em payload
            var type = Type(env);
            var p = env.GetProperty("payload");
            var turn = type == EventTypes.TurnStarted ? p
                : type == EventTypes.TableSnapshot && p.GetProperty("turn").ValueKind == JsonValueKind.Object ? p.GetProperty("turn")
                : default;
            if (turn.ValueKind != JsonValueKind.Object || turn.GetProperty("turnId").GetInt64() != turnId) continue;
            if (turn.TryGetProperty("legal", out var legal) && legal.ValueKind == JsonValueKind.Object) return legal;
        }
        return null;
    }

    public async Task SendAsync<T>(string method, T command)
    {
        var ack = await Connection.InvokeAsync<CommandAck>(method, command);
        Assert.True(ack.Ok, $"{Label} {method}: {ack.Error?.Code}");
    }

    /// <summary>Pede <c>Resync</c> e grava o ack inteiro (o snapshot vai em <c>payload</c>).</summary>
    public async Task<JsonElement> ResyncAsync(string tableId)
    {
        var raw = (await Connection.InvokeAsync<JsonElement>("Resync", new Contracts.Commands.ResyncCommand(tableId))).Clone();
        _capture.Add(this, "ack:Resync", raw);
        Assert.True(raw.GetProperty("ok").GetBoolean(), $"{Label} Resync: {raw.GetRawText()}");
        return raw;
    }
}
