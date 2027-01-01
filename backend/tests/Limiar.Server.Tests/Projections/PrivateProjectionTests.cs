using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Hand;
using Limiar.Engine.Table;
using Limiar.Persistence;
using Limiar.Server.Auth;
using Limiar.Server.Matchmaking;
using Limiar.Server.Projections;
using Limiar.Server.Social;
using Limiar.Server.Tables;
using Limiar.Server.Tests.Matchmaking;

namespace Limiar.Server.Tests.Projections;

/// <summary>
/// PRV-22 (03 §3.12.10, §3.12.13, 04 A2.1): na partida privada, <c>TableSnapshot</c> leva <c>privateTable: true</c> para
/// todos e na pública o campo fica ausente; nenhum frame ou snapshot marca qual assento é bot, campos e avatares têm o
/// mesmo formato para humanos e bots, sem <c>memberId</c> e sem vazamento de cartas fechadas (PROJ-01..PROJ-11).
/// </summary>
public sealed class PrivateProjectionTests
{
    [Fact]
    public async Task PRV_22_snapshot_has_privateTable_only_on_private_tables_and_hides_bot_identity_and_closed_cards()
    {
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var names = new SeatNames(secret);
        var directory = new OpaquePlayerDirectory(secret, names);
        var walletReader = new StubBalanceReader(800);
        var projector = new Projector(directory, walletReader);

        await using var h = new MatchmakerHarness(
            seed: 42,
            names: names,
            privateTables: new PrivateTableOptions { MaxTables = 10, StallSeconds = 15, MaxBotReplacements = 2 },
            configureWallet: o => o.CheckPrivateStart = _ => null);

        // 1. Mesa pública: privateTable DEVE estar ausente no JSON do TableSnapshot.
        var pubSeat = await h.SeatAsync("pub-a", buyIn: 600);
        var pubActor = h.Table(pubSeat.TableId).Actor;
        var pubBuilder = new SnapshotBuilder(projector, h.Clock);
        var pubSnap = pubBuilder.Build(pubActor.Current, "rookie", pubSeat.Seat, pubSeat.PlayerId, privateTable: false)!;
        var pubPayload = pubSnap.Envelope.GetProperty("payload");
        Assert.False(pubPayload.TryGetProperty("privateTable", out _), "privateTable deve ser ausente em mesa pública");

        // 2. Mesa privada: 2 humanos + 2 bots.
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        h.User(aId.ToString("D"), balance: 1_000);
        h.User(bId.ToString("D"), balance: 1_000);
        var start = new PrivateStart(Guid.NewGuid(), PrivateStart.NewTableId(), aId, FillWithBots: true,
        [
            new PrivatePlayer(aId, "AnaClara", PrivateEntryVia.Host, ["DEVA"], "198.51.100.1"),
            new PrivatePlayer(bId, "PedroSp", PrivateEntryVia.Link, ["DEVB"], "198.51.100.1"),
        ]);
        Assert.True((await h.Matchmaker.StartAsync(start)).Ok);
        await h.AdvanceUntilAsync(() => h.Sink.Updates.Where(u => u.TableId == start.TableId).SelectMany(u => u.Events).OfType<HandEnded>().Count() >= 2);

        var privTable = h.Table(start.TableId);
        Assert.True(privTable.IsPrivate);

        // Projeta TODOS os lotes da mesa privada e confere ausência de marcadores de bot, memberId e nomes gerados.
        var allFrames = h.Sink.Updates.Where(u => u.TableId == start.TableId)
            .SelectMany(u => projector.Project(u))
            .ToList();
        Assert.NotEmpty(allFrames);

        foreach (var frame in allFrames)
        {
            var raw = frame.Envelope.GetRawText();
            Assert.DoesNotContain("isBot", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("memberId", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("profile", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(aId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(bId.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);

            // PROJ-01: em CardsDealt de cada assento, só o próprio recebe cartas fechadas.
            if (frame.Type == EventTypes.CardsDealt && frame.Recipient is FrameRecipient.GroupExcept)
                Assert.Equal(JsonValueKind.Null, frame.Envelope.GetProperty("payload").GetProperty("yourCards").ValueKind);
        }

        // Snapshot de cada humano sentado: privateTable == true, mesmas chaves nos assentos de humanos e bots, sem nome gerado.
        foreach (var seat in privTable.Seats.Where(s => s is { IsBot: false }))
        {
            var snap = pubBuilder.Build(privTable.Actor.Current, privTable.Tier, seat!.Seat, seat.PlayerId, privateTable: privTable.IsPrivate)!;
            var payload = snap.Envelope.GetProperty("payload");
            Assert.True(payload.GetProperty("privateTable").GetBoolean());

            var occupiedSeats = payload.GetProperty("seats").EnumerateArray()
                .Where(s => s.GetProperty("status").GetString() != "empty")
                .ToList();
            Assert.Equal(4, occupiedSeats.Count);

            // Conjunto de campos de assento é idêntico entre humanos e bots (04 A2.1 / PRV-22).
            string[] expectedKeys = occupiedSeats[0].EnumerateObject().Select(p => p.Name).Order().ToArray();
            foreach (var s in occupiedSeats)
            {
                Assert.Equal(expectedKeys, s.EnumerateObject().Select(p => p.Name).Order().ToArray());
                var name = s.GetProperty("displayName").GetString()!;
                Assert.False(DisplayNames.IsGenerated(name), $"nome gerado '{name}' vazou na mesa privada");
                var avatar = s.GetProperty("avatarSku").GetString()!;
                Assert.Contains(avatar, new[] { "avatar_fox", "avatar_owl" });
                Assert.StartsWith("p_", s.GetProperty("playerId").GetString()!, StringComparison.Ordinal);

                // Cartas fechadas de outros assentos não têm "value" nem "slot" (PROJ-01).
                if (!s.GetProperty("isYou").GetBoolean())
                {
                    foreach (var card in s.GetProperty("cards").EnumerateArray())
                    {
                        if (!card.GetProperty("faceUp").GetBoolean())
                        {
                            Assert.False(card.TryGetProperty("value", out _));
                            Assert.False(card.TryGetProperty("slot", out _));
                        }
                    }
                }
            }

            // Bots usam só o elenco privado; humanos usam os nicks.
            var botNames = privTable.Seats.Where(s => s is { IsBot: true })
                .Select(b => occupiedSeats.Single(s => s.GetProperty("seat").GetInt32() == b!.Seat).GetProperty("displayName").GetString()!)
                .ToList();
            Assert.All(botNames, bn => Assert.Contains(bn, PrivateBotNames.Roster));
            var humanNames = privTable.Seats.Where(s => s is { IsBot: false })
                .Select(hu => occupiedSeats.Single(s => s.GetProperty("seat").GetInt32() == hu!.Seat).GetProperty("displayName").GetString()!)
                .ToList();
            Assert.Equal(["AnaClara", "PedroSp"], humanNames.Order());
        }
    }

    private sealed class StubBalanceReader(long balance) : IWalletBalanceReader
    {
        public long GetBalance(string playerId) => balance;
    }
}
