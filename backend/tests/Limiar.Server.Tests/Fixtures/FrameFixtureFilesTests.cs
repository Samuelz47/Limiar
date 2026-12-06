using System.Text.Json;
using System.Text.RegularExpressions;
using Limiar.Contracts;
using Limiar.Server.Projections;
using Limiar.Server.Tests.Projections;

namespace Limiar.Server.Tests.Fixtures;

/// <summary>
/// M2-T11: o que o Mobile (M3-T3, M3-T5) vai consumir. Cada <c>.jsonl</c> é a visão de UM assento: toda linha é
/// <c>{"seq","to","kind","frame"}</c>, todo envelope desserializa no tipo do contrato sem campo sobrando, nenhuma
/// informação oculta de outro assento aparece (regra de ouro 3, 04 A2.1) e o replay (snapshot + eventos) termina nos
/// mesmos stacks do snapshot final.
/// </summary>
public sealed class FrameFixtureFilesTests
{
    private static readonly Regex PublicPlayerId = new("^p_[0-9a-f]{12}$", RegexOptions.CultureInvariant);
    private static readonly string[] SettlementKeys = ["total", "busted", "rank"];

    public static TheoryData<string> Slugs()
    {
        var data = new TheoryData<string>();
        foreach (var s in FrameFixtureScenarios.All) data.Add(s.Slug);
        return data;
    }

    private sealed record Line(int Seq, string To, string Kind, JsonElement Frame)
    {
        /// <summary>Envelope do evento (no ack de <c>Resync</c>, vai em <c>payload</c>).</summary>
        public JsonElement Env => Kind == "event" ? Frame : Frame.GetProperty("payload");
        public string Type => Env.GetProperty("type").GetString()!;
        public JsonElement Payload => Env.GetProperty("payload");
        public long Version => Env.GetProperty("stateVersion").GetInt64();
    }

    private static List<Line> Read(string slug)
    {
        var path = Path.Combine(FrameFixtureTests.FixturesDir, slug + ".jsonl");
        Assert.True(File.Exists(path), $"{slug}.jsonl não existe (regrave com {FrameFixtureTests.UpdateVariable}=1)");
        var lines = new List<Line>();
        var n = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement.Clone();
            Assert.Equal(["seq", "to", "kind", "frame"], root.EnumerateObject().Select(p => p.Name));
            var line = new Line(root.GetProperty("seq").GetInt32(), root.GetProperty("to").GetString()!, root.GetProperty("kind").GetString()!, root.GetProperty("frame"));
            Assert.Equal(++n, line.Seq);
            Assert.Contains(line.Kind, new[] { "event", "ack:Resync" });
            lines.Add(line);
        }
        return lines;
    }

    [Fact]
    public void There_are_exactly_the_20_scenario_files_and_a_readme()
    {
        var files = Directory.GetFiles(FrameFixtureTests.FixturesDir, "*.jsonl").Select(Path.GetFileNameWithoutExtension).Order().ToList();
        Assert.Equal(20, FrameFixtureScenarios.All.Count);
        Assert.Equal(FrameFixtureScenarios.All.Select(s => s.Slug).Order(), files);
        Assert.True(File.Exists(Path.Combine(FrameFixtureTests.FixturesDir, "README.md")));
        Assert.Equal(20, FrameFixtureScenarios.All.Select(s => s.Slug).Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Slugs))]
    public void Every_line_deserializes_and_hides_what_the_seat_may_not_see(string slug)
    {
        var lines = Read(slug);
        Assert.NotEmpty(lines);
        int? me = null;
        long last = -1;
        foreach (var l in lines)
        {
            var raw = l.Frame.GetRawText();
            Assert.DoesNotContain("bot", raw, StringComparison.OrdinalIgnoreCase);
            if (l.Kind == "ack:Resync") Assert.True(l.Frame.GetProperty("ok").GetBoolean(), $"{slug} #{l.Seq}: ack não ok");

            if (l.Type == EventTypes.SessionReplaced)
            {
                Assert.Equal("{}", l.Payload.GetRawText());
                continue;
            }
            var where = $"{slug} #{l.Seq} {l.Type}";
            FrameChecks.AssertMatchesContract(new OutboundFrame(FrameRecipient.Group.Instance, l.Type, l.Version, l.Env));
            if (l.Type == EventTypes.TableSnapshot) me = l.Payload.GetProperty("yourSeat").GetInt32();
            Assert.NotNull(me);

            // Versões em sequência por conexão, depois do 1º snapshot (03 §3.2).
            if (l.Kind == "event")
            {
                if (l.Type == EventTypes.TableSnapshot) last = l.Version;
                else
                {
                    Assert.True(last >= 0 && l.Version == last + 1, $"{where}: v{l.Version} depois de v{last}");
                    last = l.Version;
                }
            }

            FrameChecks.Walk(l.Payload, null, (obj, owner) =>
            {
                var mine = owner is null || owner == me;
                if (obj.TryGetProperty("faceUp", out var faceUp))
                {
                    if (faceUp.ValueKind == JsonValueKind.False && !mine)
                        Assert.True(obj.EnumerateObject().Select(p => p.Name).SequenceEqual(["faceUp"]), $"{where}: fechada do assento {owner}: {obj.GetRawText()}");
                    if (obj.TryGetProperty("origin", out var origin) && origin.GetString() == "showdown")
                        Assert.True(l.Type is EventTypes.ShowdownRevealed or EventTypes.TableSnapshot, $"{where}: carta de showdown");
                }
                if (obj.TryGetProperty("slot", out _) && !obj.TryGetProperty("deadline", out _))
                    Assert.True(mine, $"{where}: slot do assento {owner}: {obj.GetRawText()}");
                if (obj.TryGetProperty("playerId", out var pid)) Assert.Matches(PublicPlayerId, pid.GetString()!);
                if (l.Type != EventTypes.ShowdownRevealed)
                    foreach (var key in SettlementKeys)
                        Assert.False(obj.TryGetProperty(key, out _), $"{where}: chave {key}");
            });
            if (l.Type == EventTypes.TurnStarted && l.Payload.TryGetProperty("legal", out var legal) && legal.ValueKind == JsonValueKind.Object)
                Assert.Equal(me, l.Payload.GetProperty("seat").GetInt32());
            if (l.Type == EventTypes.TableSnapshot && l.Payload.GetProperty("turn") is { ValueKind: JsonValueKind.Object } turn
                && turn.GetProperty("legal").ValueKind == JsonValueKind.Object)
                Assert.Equal(me, turn.GetProperty("seat").GetInt32());
        }
    }

    [Theory]
    [MemberData(nameof(Slugs))]
    public void Replaying_the_events_over_the_snapshot_reaches_the_final_snapshot(string slug)
    {
        var lines = Read(slug);
        var final = lines[^1];
        Assert.Equal("ack:Resync", final.Kind);
        Assert.Equal(EventTypes.TableSnapshot, final.Type);

        var stacks = new SortedDictionary<int, long>();
        long version = -1;
        foreach (var l in lines)
        {
            if (l.Type == EventTypes.SessionReplaced) continue;
            var p = l.Payload;
            if (l.Type == EventTypes.TableSnapshot)
            {
                if (l.Kind == "ack:Resync" && version == l.Version) Assert.Equal(stacks, SnapshotStacks(p));
                stacks = SnapshotStacks(p);
                version = l.Version;
                continue;
            }
            version = l.Version;
            switch (l.Type)
            {
                case EventTypes.SeatChanged:
                    var s = p.GetProperty("seat");
                    var n = s.GetProperty("seat").GetInt32();
                    if (s.GetProperty("status").GetString() == "empty") stacks.Remove(n);
                    else stacks[n] = s.GetProperty("stack").GetInt64();
                    break;
                case EventTypes.AntesPosted:
                    foreach (var a in p.GetProperty("posted").EnumerateArray()) stacks[a.GetProperty("seat").GetInt32()] -= a.GetProperty("amount").GetInt64();
                    break;
                case EventTypes.BetPlaced:
                    stacks[p.GetProperty("seat").GetInt32()] = p.GetProperty("stack").GetInt64();
                    break;
                case EventTypes.BettingRoundEnded:
                    foreach (var u in p.GetProperty("uncalledReturned").EnumerateArray()) stacks[u.GetProperty("seat").GetInt32()] += u.GetProperty("amount").GetInt64();
                    break;
                case EventTypes.PotsAwarded:
                    foreach (var st in p.GetProperty("stacks").EnumerateArray()) stacks[st.GetProperty("seat").GetInt32()] = st.GetProperty("stack").GetInt64();
                    break;
            }
        }
        Assert.Equal(version, final.Version);
        Assert.Equal(SnapshotStacks(final.Payload), stacks);
        Assert.Contains(final.Payload.GetProperty("phase").GetString(), new[] { "Showdown", "Payout", "WaitingForPlayers" });
        Assert.Equal(JsonValueKind.Null, final.Payload.GetProperty("turn").ValueKind);
    }

    private static SortedDictionary<int, long> SnapshotStacks(JsonElement snapshot)
    {
        var d = new SortedDictionary<int, long>();
        foreach (var seat in snapshot.GetProperty("seats").EnumerateArray())
            if (seat.GetProperty("status").GetString() != "empty")
                d[seat.GetProperty("seat").GetInt32()] = seat.GetProperty("stack").GetInt64();
        return d;
    }

    // ------------------------------------------------------------ o que cada cenário promete ao Mobile

    private static IEnumerable<JsonElement> Of(List<Line> lines, string type) =>
        lines.Where(l => l.Type == type && l.Kind == "event").Select(l => l.Payload);

    [Theory]
    [MemberData(nameof(Slugs))]
    public void Each_file_contains_what_its_scenario_promises(string slug)
    {
        var lines = Read(slug);
        var number = int.Parse(slug[..2]);
        var awarded = Of(lines, EventTypes.PotsAwarded).Single();
        var showdown = Of(lines, EventTypes.ShowdownRevealed).Select(p => (JsonElement?)p).SingleOrDefault();
        var strikes = Of(lines, EventTypes.AfkStrike).ToList();
        var snapshots = lines.Count(l => l.Type == EventTypes.TableSnapshot);

        switch (number)
        {
            case 1 or 2: // W.O.
                Assert.True(awarded.GetProperty("byForfeit").GetBoolean());
                Assert.Null(showdown);
                Assert.Equal(number == 2, Of(lines, EventTypes.HitPhaseEnded).Any());
                break;
            case 7: // estouro único
                Assert.Equal(1, showdown!.Value.GetProperty("hands").EnumerateArray().Count(h => h.GetProperty("busted").GetBoolean()));
                break;
            case 8: // todos estourados
                Assert.All(showdown!.Value.GetProperty("hands").EnumerateArray(), h => Assert.True(h.GetProperty("busted").GetBoolean()));
                break;
            case 9: // baralho vazio
                Assert.Contains(Of(lines, EventTypes.HitPhaseEnded), p => p.GetProperty("reason").GetString() is "DeckEmpty" or "deckEmpty");
                break;
            case 10 or 11: // side pots
                Assert.True(awarded.GetProperty("pots").GetArrayLength() >= (number == 10 ? 2 : 3));
                break;
            case 12: // recompra só para o dono
                Assert.Single(lines, l => l.Type == EventTypes.RebuyOffer);
                break;
            case 13: // aposta não paga
                Assert.Contains(Of(lines, EventTypes.BettingRoundEnded), p => p.GetProperty("uncalledReturned").GetArrayLength() > 0);
                break;
            case 14: // empate
                Assert.Contains(awarded.GetProperty("pots").EnumerateArray(), p => p.GetProperty("winners").GetArrayLength() >= 2);
                break;
            case 15: // desistente na rodada 2 fora do showdown
                Assert.Equal(3, showdown!.Value.GetProperty("hands").GetArrayLength());
                break;
            case 16 or 17 or 18: // AFK
                Assert.True(number == 18 ? Of(lines, EventTypes.PlayerStayed).Any(p => p.GetProperty("auto").GetBoolean()) : strikes.Count > 0);
                if (number == 17) Assert.Contains(Of(lines, EventTypes.PlayerRemoved), p => p.GetProperty("reason").GetString() is "afk" or "Afk");
                break;
            case 19 or 20: // reconexão
                Assert.Contains(lines, l => l.Type == EventTypes.SessionReplaced);
                Assert.True(snapshots >= 3, $"{slug}: só {snapshots} snapshots");
                Assert.True(lines.Select(l => l.To).Distinct().Count() >= 2);
                break;
        }
        if (number is not (1 or 2)) Assert.NotNull(showdown);
    }
}
