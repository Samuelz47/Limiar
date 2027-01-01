using Limiar.Contracts;

namespace Limiar.Contracts.Tests;

public class SchemaTests
{
    private static string SchemasDir => Path.Combine(AppContext.BaseDirectory, "schemas");

    [Fact]
    public void Committed_schemas_match_the_generated_ones()
    {
        var generated = ContractSchemas.Generate();
        var committed = Directory.GetFiles(SchemasDir, "*.json").ToDictionary(p => Path.GetFileName(p), File.ReadAllText);

        Assert.Equal(generated.Keys.OrderBy(k => k, StringComparer.Ordinal), committed.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var (file, text) in generated)
            Assert.True(committed[file] == text, $"{file} está desatualizado: rode `dotnet build` em backend/ e commite backend/src/Limiar.Contracts/schemas.");
    }

    [Fact]
    public void Every_schema_is_valid_json_and_has_title()
    {
        foreach (var (file, text) in ContractSchemas.Generate())
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(text)!;
            Assert.Equal(Path.GetFileNameWithoutExtension(file), (string?)node["title"]);
        }
    }

    [Fact]
    public void Hidden_card_schema_has_no_value()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(ContractSchemas.Generate()["common.Card.hidden.json"])!;
        var props = node["properties"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal(["faceUp"], props);
    }

    [Fact]
    public void Catalog_covers_every_command_and_event_type()
    {
        foreach (var name in new[] { "JoinMatchmaking", "CancelMatchmaking", "LeaveTable", "SetLeaveAfterHand", "LeaveSettledHand", "ChooseReveal", "PlaceBet", "HitOrStay", "Rebuy", "Resync", "SyncClock" })
            Assert.Contains($"command.{name}", ContractSchemas.Catalog.Keys);

        var eventTypes = typeof(EventTypes).GetFields().Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(24, eventTypes.Count);
        foreach (var e in eventTypes)
            Assert.True(ContractSchemas.Catalog.ContainsKey($"event.{e}") || ContractSchemas.Catalog.ContainsKey($"event.{e}.private"), e);
    }

    [Fact]
    public void Error_codes_match_docs_03_section_3_4()
    {
        Assert.Equal(16, ErrorCodes.All.Count);
        Assert.Contains("CLIENT_OUTDATED", ErrorCodes.All);
        Assert.Contains("ENTRY_NOT_ALLOWED", ErrorCodes.All);
        Assert.Contains("STORE_ACCOUNT_REQUIRED", ErrorCodes.All);
        Assert.Contains("CHIP_DEBT", ErrorCodes.All);
        Assert.Contains("PRIVATE_LOSS_LIMIT", ErrorCodes.All);
        Assert.Equal(ErrorCodes.All.Count, ErrorCodes.All.Distinct().Count());
        Assert.Equal(1, ProtocolInfo.ProtocolVersion);
    }
}
