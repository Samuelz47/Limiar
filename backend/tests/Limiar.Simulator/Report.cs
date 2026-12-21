using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Limiar.Bots;
using Limiar.Engine.Events;
using Limiar.Engine.Table;

namespace Limiar.Simulator;

/// <summary>
/// <c>sim-report.json</c> (04 B3.3). Escrito à mão com <see cref="Utf8JsonWriter"/>: ordem de campos fixa,
/// números arredondados e sem relógio real, para que a mesma seed dê o mesmo arquivo byte a byte (o tempo de
/// parede sai no log, não no relatório: D-018).
/// </summary>
public static class Report
{
    public static byte[] Build(SimOptions o, Simulation sim, IReadOnlyList<Simulation.TableRunner> tables, int violations)
    {
        var st = sim.Stats;
        var house = Simulation.Total(tables);
        var ante = (double)o.TableConfig.Ante;
        var onTables = tables.Sum(t => t.State.ChipsOnTable);
        var totalBuyIns = house.BuyIns + house.Rebuys;

        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteNumber("seed", o.Seed);
            w.WriteNumber("hands", st.Hands);
            w.WriteNumber("violations", violations);
            w.WriteNumber("botFallbacks", st.BotFallbacks);

            w.WriteStartObject("config");
            w.WriteString("tier", o.Tier);
            w.WriteNumber("ante", o.TableConfig.Ante);
            w.WriteNumber("tables", o.Tables);
            w.WriteString("players", $"{o.MinPlayers}-{o.MaxPlayers}");
            w.WriteNumber("churn", o.Churn);
            w.WriteNumber("afkRate", o.AfkRate);
            w.WriteEndObject();

            w.WriteStartObject("chips");
            w.WriteNumber("totalBuyIns", totalBuyIns);
            w.WriteNumber("totalCashOuts", house.CashOuts);
            w.WriteNumber("onTables", onTables);
            w.WriteNumber("delta", totalBuyIns - house.CashOuts - onTables);
            w.WriteEndObject();

            if (sim.Projection is { } proj)
            {
                // INV-12: contagens determinísticas (dependem só da seed), então não quebram o byte a byte.
                w.WriteStartObject("projections");
                w.WriteBoolean("checked", true);
                w.WriteNumber("events", proj.Events);
                w.WriteNumber("frames", proj.Frames);
                w.WriteNumber("frameChecks", proj.FrameChecks);
                w.WriteEndObject();
            }

            w.WriteStartObject("byProfile");
            foreach (var (profile, p) in st.ByProfile)
            {
                w.WriteStartObject(Name(profile));
                w.WriteNumber("handsPlayed", p.HandsPlayed);
                w.WriteNumber("winRate", Ratio(p.Wins, p.HandsPlayed));
                w.WriteNumber("netPerHandInAntes", Ratio(p.Net / ante, p.HandsPlayed));
                w.WriteNumber("foldRate", Ratio(p.Folds, p.HandsPlayed));
                w.WriteNumber("allInRate", Ratio(p.AllIns, p.HandsPlayed));
                w.WriteNumber("hitRate", Ratio(p.Hits, p.Hits + p.Stays));
                w.WriteNumber("bustAtShowdown", Ratio(p.BustsAtShowdown, p.Showdowns));
                w.WriteEndObject();
            }
            w.WriteEndObject();

            w.WriteStartObject("hand");
            w.WriteNumber("showdownRate", Ratio(st.Showdowns, st.Hands));
            w.WriteNumber("forfeitRate", Ratio(st.Forfeits, st.Hands));
            w.WriteNumber("avgPotInAntes", Ratio(st.PotTotal / ante, st.Hands));
            w.WriteNumber("sidePotRate", Ratio(st.SidePotHands, st.Hands));
            w.WriteNumber("allInHandRate", Ratio(st.AllInHands, st.Hands));
            w.WriteNumber("allBustedRate", Ratio(st.AllBusted, st.Hands));
            w.WriteNumber("deckExhaustedRate", Ratio(st.DeckExhausted, st.Hands));
            w.WriteNumber("avgTurnsPerHand", Ratio(st.Turns, st.Hands));
            w.WriteEndObject();

            w.WriteStartObject("limits");
            for (var l = 5; l <= 12; l++)
                w.WriteNumber(l.ToString(System.Globalization.CultureInfo.InvariantCulture), Ratio(st.Limits.GetValueOrDefault(l), st.Hands));
            w.WriteEndObject();

            w.WriteStartObject("activity");
            w.WriteNumber("botCommands", st.BotCommands);
            w.WriteNumber("seated", st.Seated);
            w.WriteNumber("rebuys", st.Rebuys);
            w.WriteNumber("leaves", st.Leaves);
            w.WriteNumber("forfeitsMidHand", st.ForfeitsMidHand);
            w.WriteNumber("afkTimeouts", st.AfkTimeouts);
            w.WriteNumber("afkRemovals", st.AfkRemovals);
            w.WriteNumber("brokeRemovals", st.BrokeRemovals);
            w.WriteEndObject();

            w.WriteEndObject();
        }
        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    public static string Name(BotProfile p) => JsonNamingPolicy.CamelCase.ConvertName(p.ToString());

    private static double Ratio(double num, double den) => den == 0 ? 0 : Math.Round(num / den, 4, MidpointRounding.AwayFromZero);
}

/// <summary><c>failure-&lt;seed&gt;-&lt;hand&gt;.json</c> (04 B3.2): violações, estado completo antes/depois e log da mão.</summary>
public static class FailureDump
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string Write(string dir, SimOptions o, ViolationException failure)
    {
        var c = failure.Context;
        var root = new JsonObject
        {
            ["seed"] = o.Seed,
            ["globalHand"] = c.GlobalHand,
            ["table"] = c.Table,
            ["tableHandNumber"] = c.TableHandNumber,
            ["nowMs"] = c.NowMs,
            ["repro"] = $"dotnet run --project backend/tests/Limiar.Simulator -c Release -- --seed {o.Seed} --hands {c.GlobalHand} --tables {o.Tables} --players {o.MinPlayers}-{o.MaxPlayers} --tier {o.Tier} --churn {o.Churn.ToString(System.Globalization.CultureInfo.InvariantCulture)} --afk-rate {o.AfkRate.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            ["violations"] = new JsonArray([.. failure.Violations.Select(v => (JsonNode)new JsonObject { ["id"] = v.Id, ["message"] = v.Message })]),
            ["command"] = Command(c.Command),
            ["stateBefore"] = JsonSerializer.SerializeToNode(c.Before, Json),
            ["stateAfter"] = c.After is null ? null : JsonSerializer.SerializeToNode(c.After, Json),
            ["handCommands"] = new JsonArray([.. c.HandCommands.Select(Command)]),
            ["handEvents"] = new JsonArray([.. c.HandEvents.Select(Event)]),
            ["profiles"] = new JsonObject(c.Profiles.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)Report.Name(kv.Value)))),
        };

        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"failure-{o.Seed}-{c.GlobalHand}.json");
        File.WriteAllText(path, root.ToJsonString(Json) + "\n", new UTF8Encoding(false));
        return path;
    }

    private static JsonNode? Command(TableCommand? cmd) => cmd switch
    {
        null => null,
        PlayHand p => new JsonObject { ["type"] = nameof(PlayHand), ["command"] = Typed(p.Command) },
        _ => Typed(cmd),
    };

    private static JsonNode Event(DomainEvent e) => Typed(e);

    /// <summary>Serializa pelo tipo concreto (os tipos base são abstratos e não carregam os campos).</summary>
    private static JsonNode Typed(object o)
    {
        var node = JsonSerializer.SerializeToNode(o, o.GetType(), Json)!.AsObject();
        var typed = new JsonObject { ["type"] = o.GetType().Name };
        foreach (var (k, v) in node.ToList())
        {
            node.Remove(k);
            typed[k] = v;
        }
        return typed;
    }
}
