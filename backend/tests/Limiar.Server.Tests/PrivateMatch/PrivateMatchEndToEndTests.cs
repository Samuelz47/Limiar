using System.Net;
using System.Text.Json;
using Limiar.Contracts;
using Limiar.Engine.Events;
using Limiar.Engine.Table;
using Limiar.Server.Social;
using Limiar.Server.Tests.Api;
using Limiar.Server.Tests.Persistence;

namespace Limiar.Server.Tests.PrivateMatch;

/// <summary>
/// Suíte ponta a ponta real de S1-T7a + S1-T7b + S1-T7d com ASP.NET Core real, SignalR Hub, HTTP,
/// <c>Matchmaker</c> real, <c>WaitingRooms</c> real, <c>PgPrivateEntryGate</c> real, <c>PgWalletService</c> real e
/// PostgreSQL 17 real (<c>limiar_app</c>) — sem fakes de <c>IPrivateTables</c> nem de <c>IPrivateEntryGate</c>.
/// </summary>
[Collection("pg")]
public sealed class PrivateMatchEndToEndTests(PgContainerFixture pg)
{
    private static readonly HashSet<string> AllowedBotNames = new(PrivateBotNames.Roster, StringComparer.Ordinal);

    [Fact(DisplayName = "E2E A1: 2 humanos + 2 bots (cota/trocas), retorno à sala e conservação exata no PG real")]
    public async Task E2E_01_TwoHumansTwoBots_QuotaReplacements_ReturnToRoom_AndLedgerConservation()
    {
        await using var db = await pg.CreateAsync();
        await using var host = new PrivateMatchHost(db, seed: 7101);

        // H1 e H2 com contas salvas, aparelhos distintos (mesma rede permitida em PRV-10).
        var h1 = await host.CreatePlayerAsync("Nando", savedAccount: true, balance: 2_000, device: "dev-h1");
        var h2 = await host.CreatePlayerAsync("Lia", savedAccount: true, balance: 2_000, device: "dev-h2");
        var c1 = await host.ConnectHubAsync(h1, autoPlay: true);
        var c2 = await host.ConnectHubAsync(h2, autoPlay: true);
        c1.AllInWhenPossible = true;
        c2.AllInWhenPossible = true;

        var room = await host.CreateRoomAsync(h1, fillWithBots: true);
        var code = await host.CreateLinkAsync(h1);
        await host.JoinRoomAsync(h2, code);

        var ready = await host.CurrentRoomAsync(h1);
        Assert.True(ready.GetProperty("canStart").GetBoolean());
        var confirming = await host.StartRoundAsync(h1, ready.GetProperty("version").GetInt32());
        var startId = confirming.GetProperty("start").GetProperty("startId").GetGuid();

        // H2 confirma → Matchmaker real debita os 2 no PG e cria mesa privada 2 + 2.
        var playing = await host.ConfirmRoundAsync(h2, startId);
        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        var tableId = playing.GetProperty("match").GetProperty("tableId").GetString()!;
        Assert.True(playing.GetProperty("match").GetProperty("seated").GetBoolean());

        await host.WaitForAsync(() => c1.TableId == tableId && c2.TableId == tableId, "TableSnapshot para H1 e H2");

        // Conferência durante playing: chip_ledger, house_ledger, table_escrow, private_table_entries, playersOnline e projeção.
        Assert.Equal(2, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{tableId}' AND reason = 'table_buyin' AND delta = -200"));
        Assert.Equal(2, await db.ScalarAsync($"SELECT count(*) FROM house_ledger WHERE ref_id = '{tableId}' AND reason = 'bot_buyin' AND delta = -200"));
        Assert.Equal(800, await db.ScalarAsync($"SELECT coalesce(sum(stack), 0) FROM table_escrow WHERE table_id = '{tableId}'"));
        Assert.Equal(2, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND host_user_id = '{h1.UserId}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND user_id = '{h1.UserId}' AND entry_via = 'host'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND user_id = '{h2.UserId}' AND entry_via = 'link'"));

        // PRV-09: mesa privada não entra em GET /api/rooms (playersOnline == 0).
        var lobbyRooms = await host.GetAsync(h1, "/api/rooms");
        Assert.All(lobbyRooms.EnumerateArray(), r => Assert.Equal(0, r.GetProperty("playersOnline").GetInt32()));

        // PRV-12 & PRV-16: link morreu, kick bloqueado em playing, leave sentado bloqueado.
        var h3 = await host.CreatePlayerAsync("Caio", savedAccount: true, balance: 2_000, device: "dev-h3");
        await host.JoinRoomAsync(h3, code, expected: "404 NOT_FOUND");
        var h2Member = playing.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("nickname").GetString() == "Lia").GetProperty("memberId").GetGuid();
        await host.OkAsync(h1, PrivateMatchHost.RoomPath + "/kick", new { memberId = h2Member }, expected: "409 MATCH_IN_PROGRESS");
        await host.OkAsync(h1, PrivateMatchHost.RoomPath + "/leave", expected: "409 SEATED");

        // PRV-21 & PRV-22: TableSnapshot tem privateTable=true, sem memberId nem marcador de bot, nomes só do elenco de 50.
        var snap = c1.LastSnapshot!.Value.GetProperty("payload");
        Assert.True(snap.GetProperty("privateTable").GetBoolean());
        var snapRaw = snap.GetRawText();
        Assert.DoesNotContain("memberId", snapRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isBot", snapRaw, StringComparison.OrdinalIgnoreCase);
        var seatNames = snap.GetProperty("seats").EnumerateArray()
            .Where(s => s.GetProperty("status").GetString() != "empty")
            .Select(s => s.GetProperty("displayName").GetString()!)
            .ToList();
        Assert.Equal(4, seatNames.Count);
        Assert.Contains("Nando", seatNames);
        Assert.Contains("Lia", seatNames);
        foreach (var botName in seatNames.Where(n => n is not "Nando" and not "Lia"))
            Assert.Contains(botName, AllowedBotNames);

        // Joga mãos com all-in até a partida terminar (quebra de humano ou esgotamento da cota de 4 bots = 800 da banca).
        await host.RunUntilAsync(() => !host.Tables.TryGetTable(tableId, out _), maxSteps: 2000);
        await host.WaitForAsync(async () =>
        {
            var cur = await host.CurrentRoomAsync(h1);
            return cur.GetProperty("phase").GetString() == "waiting";
        }, "retorno à sala em waiting");

        // Cota da banca respeitada (2 iniciais + até 2 trocas = no máximo 4 bots = 800 fichas) e conservação exata.
        var botBuyInTotal = await db.ScalarAsync($"SELECT coalesce(sum(-delta), 0) FROM house_ledger WHERE ref_id = '{tableId}' AND reason = 'bot_buyin'");
        Assert.InRange(botBuyInTotal, 400, 800);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'"));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(tableId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());

        // Flush do PersistenceWorker: hand_history.is_private = true e diários privados populados.
        await host.PersistenceWorker.FlushAsync(CancellationToken.None);
        Assert.True(await db.ScalarAsync($"SELECT count(*) FROM hand_history WHERE table_id = '{tableId}' AND is_private") >= 1);
        Assert.True(await db.ScalarAsync("SELECT count(*) FROM private_bot_daily") >= 1);

        // 2ª partida na mesma sala: H2 sai voluntariamente no meio da mão → 1 humano restante encerra com MATCH_FEW_PEOPLE e notice.returned.
        c1.ResetForNewMatch();
        c2.ResetForNewMatch();
        c1.AllInWhenPossible = false;
        c2.AllInWhenPossible = false;
        c1.Hold = true;
        c2.Hold = true;

        var waitingRoom = await host.CurrentRoomAsync(h1);
        var conf2 = await host.StartRoundAsync(h1, waitingRoom.GetProperty("version").GetInt32());
        var startId2 = conf2.GetProperty("start").GetProperty("startId").GetGuid();
        var play2 = await host.ConfirmRoundAsync(h2, startId2);
        var tableId2 = play2.GetProperty("match").GetProperty("tableId").GetString()!;

        await host.RunUntilAsync(() => host.Tables.TryGetTable(tableId2, out var t) && t.Actor.Current.State.Phase == TablePhase.InHand);
        var h1BeforeLeave = await host.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId));

        var leaveAck = await c2.LeaveTableAsync(tableId2);
        Assert.True(leaveAck.Ok);
        c1.StartPlaying();

        await host.RunUntilAsync(() => !host.Tables.TryGetTable(tableId2, out _), maxSteps: 600);
        await host.WaitForAsync(async () =>
        {
            var cur = await host.CurrentRoomAsync(h1);
            return cur.GetProperty("phase").GetString() == "waiting";
        }, "volta à sala após saída de H2");

        var after2 = await host.CurrentRoomAsync(h1);
        Assert.Equal("waiting", after2.GetProperty("phase").GetString());
        var notice = after2.GetProperty("notice");
        Assert.Equal("MATCH_FEW_PEOPLE", notice.GetProperty("code").GetString());
        var returned = notice.GetProperty("returned").GetInt64();
        var h1AfterEnd = await host.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId));
        Assert.Equal(h1BeforeLeave + returned, h1AfterEnd);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId2}'"));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(tableId2));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Empty(c1.Errors);
        Assert.Empty(c2.Errors);
    }

    [Fact(DisplayName = "E2E A2: 4 humanos sem bots (host, link, invite), retorno à sala e kick restaurado")]
    public async Task E2E_02_FourHumansNoBots_FullMatch_AndReturnToRoom()
    {
        await using var db = await pg.CreateAsync();
        await using var host = new PrivateMatchHost(db, seed: 7202);

        var h1 = await host.CreatePlayerAsync("Ana", savedAccount: true, balance: 2_000, device: "dev-1");
        var h2 = await host.CreatePlayerAsync("Beto", savedAccount: true, balance: 2_000, device: "dev-2");
        var h3 = await host.CreatePlayerAsync("Clara", savedAccount: true, balance: 2_000, device: "dev-3");
        var h4 = await host.CreatePlayerAsync("Diego", savedAccount: true, balance: 2_000, device: "dev-4");

        var f3 = await host.MakeFriendsAsync(h1, h3);
        var f4 = await host.MakeFriendsAsync(h1, h4);

        var c1 = await host.ConnectHubAsync(h1, autoPlay: true);
        var c2 = await host.ConnectHubAsync(h2, autoPlay: true);
        var c3 = await host.ConnectHubAsync(h3, autoPlay: true);
        var c4 = await host.ConnectHubAsync(h4, autoPlay: true);

        await host.CreateRoomAsync(h1, fillWithBots: false);
        var code = await host.CreateLinkAsync(h1);
        await host.JoinRoomAsync(h2, code);

        await host.OkAsync(h1, PrivateMatchHost.RoomPath + "/invites", new { friendId = f3 }, expected: "202");
        var inv3 = (await host.GetAsync(h3, "/api/invites"))[0].GetProperty("inviteId").GetGuid();
        await host.OkAsync(h3, "/api/invites/accept", new { inviteId = inv3 });

        await host.OkAsync(h1, PrivateMatchHost.RoomPath + "/invites", new { friendId = f4 }, expected: "202");
        var inv4 = (await host.GetAsync(h4, "/api/invites"))[0].GetProperty("inviteId").GetGuid();
        await host.OkAsync(h4, "/api/invites/accept", new { inviteId = inv4 });

        var ready = await host.CurrentRoomAsync(h1);
        Assert.True(ready.GetProperty("canStart").GetBoolean());
        var confirming = await host.StartRoundAsync(h1, ready.GetProperty("version").GetInt32());
        var startId = confirming.GetProperty("start").GetProperty("startId").GetGuid();
        await host.ConfirmRoundAsync(h2, startId);
        await host.ConfirmRoundAsync(h3, startId);
        var playing = await host.ConfirmRoundAsync(h4, startId);

        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        var tableId = playing.GetProperty("match").GetProperty("tableId").GetString()!;

        // 0 bots, 4 débitos de 200, escrow = 800, 4 entries com host/link/invite/invite.
        Assert.Equal(4, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{tableId}' AND reason = 'table_buyin' AND delta = -200"));
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM house_ledger WHERE ref_id = '{tableId}'"));
        Assert.Equal(800, await db.ScalarAsync($"SELECT coalesce(sum(stack), 0) FROM table_escrow WHERE table_id = '{tableId}'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND user_id = '{h1.UserId}' AND entry_via = 'host'"));
        Assert.Equal(1, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND user_id = '{h2.UserId}' AND entry_via = 'link'"));
        Assert.Equal(2, await db.ScalarAsync($"SELECT count(*) FROM private_table_entries WHERE table_id = '{tableId}' AND entry_via = 'invite'"));

        // Joga 2 mãos completas via SignalR real.
        await host.RunUntilAsync(() =>
            host.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<HandEnded>().Count() >= 2,
            maxSteps: 800);

        // H4 sai da mesa (4 → 3 sem bots): partida encerra e os 3 restantes voltam à sala com stacks devolvidos.
        var h1Before = await host.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId));
        Assert.True((await c4.LeaveTableAsync(tableId)).Ok);
        await host.RunUntilAsync(() => !host.Tables.TryGetTable(tableId, out _), maxSteps: 600);

        await host.WaitForAsync(async () =>
        {
            var cur = await host.CurrentRoomAsync(h1);
            return cur.GetProperty("phase").GetString() == "waiting";
        }, "retorno dos 4 humanos à sala");

        var after = await host.CurrentRoomAsync(h1);
        Assert.Equal("MATCH_FEW_PEOPLE", after.GetProperty("notice").GetProperty("code").GetString());
        var returnedH1 = after.GetProperty("notice").GetProperty("returned").GetInt64();
        Assert.Equal(h1Before + returnedH1, await host.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId)));

        // PRV-16: kick volta a funcionar em waiting.
        var h4Member = after.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("nickname").GetString() == "Diego").GetProperty("memberId").GetGuid();
        await host.OkAsync(h1, PrivateMatchHost.RoomPath + "/kick", new { memberId = h4Member }, expected: "204");

        // Persistência de hand_history + private_pair_daily + conservação exata.
        await host.PersistenceWorker.FlushAsync(CancellationToken.None);
        Assert.True(await db.ScalarAsync($"SELECT count(*) FROM hand_history WHERE table_id = '{tableId}' AND is_private") >= 2);
        Assert.True(await db.ScalarAsync("SELECT count(*) FROM private_pair_daily") >= 1);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'"));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(tableId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        Assert.Empty(c1.Errors);
        Assert.Empty(c2.Errors);
        Assert.Empty(c3.Errors);
        Assert.Empty(c4.Errors);
    }

    [Fact(DisplayName = "E2E B1-B4: recompra/complemento e recusas STORE_ACCOUNT_REQUIRED, CHIP_DEBT e PRIVATE_LOSS_LIMIT na sala e no Hub")]
    public async Task E2E_03_Rebuy_LossLimit1200_ChipDebt_AndGuestAccount_EndToEnd()
    {
        await using var db = await pg.CreateAsync();
        await using var host = new PrivateMatchHost(db, seed: 7303);

        // B4: convidado (sem google/apple) entra e espera com yourEntry = STORE_ACCOUNT_REQUIRED, é barrado no confirm, vincula google e confirma o MESMO startId!
        // Usamos 4 humanos (sem bots) para garantir 100% de determinismo na janela de recompra (nunca acaba por cota de bots).
        var h1 = await host.CreatePlayerAsync("Sara", savedAccount: true, balance: 3_000, device: "dev-sara");
        var guest = await host.CreatePlayerAsync("Vini", savedAccount: false, balance: 3_000, device: "dev-vini");
        var h3 = await host.CreatePlayerAsync("Ciro", savedAccount: true, balance: 3_000, device: "dev-ciro");
        var h4 = await host.CreatePlayerAsync("Duda", savedAccount: true, balance: 3_000, device: "dev-duda");
        var c1 = await host.ConnectHubAsync(h1, autoPlay: true);
        var c2 = await host.ConnectHubAsync(guest, autoPlay: true);
        var c3 = await host.ConnectHubAsync(h3, autoPlay: true);
        var c4 = await host.ConnectHubAsync(h4, autoPlay: true);

        await host.CreateRoomAsync(h1, fillWithBots: false);
        var code = await host.CreateLinkAsync(h1);
        await host.JoinRoomAsync(guest, code);
        await host.JoinRoomAsync(h3, code);
        await host.JoinRoomAsync(h4, code);

        var guestRoom = await host.CurrentRoomAsync(guest);
        Assert.Equal("STORE_ACCOUNT_REQUIRED", guestRoom.GetProperty("yourEntry").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, (await host.CurrentRoomAsync(h1)).GetProperty("yourEntry").ValueKind);

        var confirming = await host.StartRoundAsync(h1, (await host.CurrentRoomAsync(h1)).GetProperty("version").GetInt32());
        var startId = confirming.GetProperty("start").GetProperty("startId").GetGuid();
        await host.ConfirmRoundAsync(h3, startId);
        await host.ConfirmRoundAsync(h4, startId);
        await host.ConfirmRoundAsync(guest, startId, expected: "403 STORE_ACCOUNT_REQUIRED");

        // Vincula Google durante confirming e confirma o MESMO startId: partida começa!
        await host.LinkStoreAsync(guest, "google");
        var playing = await host.ConfirmRoundAsync(guest, startId);
        Assert.Equal("playing", playing.GetProperty("phase").GetString());
        var tableId = playing.GetProperty("match").GetProperty("tableId").GetString()!;

        // Joga com all-in até um dos 4 humanos zerar (janela de recompra de 10 s em WaitingForPlayers).
        c1.AllInWhenPossible = true;
        c2.AllInWhenPossible = true;
        c3.AllInWhenPossible = true;
        c4.AllInWhenPossible = true;
        var allPlayers = new[] { (h1, c1), (guest, c2), (h3, c3), (h4, c4) };
        Phone? targetPlayer = null;
        PrivateGameClient? targetClient = null;
        long targetStack = -1;
        for (var step = 0; step < 600; step++)
        {
            await host.SettleAsync();
            if (host.Tables.TryGetTable(tableId, out var t) && t.Actor.Current.State.Phase == TablePhase.WaitingForPlayers)
            {
                foreach (var (p, c) in allPlayers)
                {
                    var s = t.Seats.FirstOrDefault(x => x?.UserId == p.UserId);
                    if (s is not null)
                    {
                        var st = t.Actor.Current.State.Seats[s.Seat]?.Stack ?? -1;
                        if (st is >= 0 and < 200)
                        {
                            targetPlayer = p;
                            targetClient = c;
                            targetStack = st;
                            break;
                        }
                    }
                }
                if (targetPlayer is not null) break;
            }
            var due = host.Clock.NextDueMs ?? throw new InvalidOperationException("Sem prazo agendado");
            host.Clock.AdvanceTo(due);
        }
        Assert.NotNull(targetPlayer);
        var need = 200 - targetStack;
        var uid = Guid.Parse(targetPlayer!.UserId);

        // B1: valor inválido (1.000 quando zerado, ou acima de 200) é recusado com INVALID_AMOUNT.
        var invalidAmt = targetStack == 0 ? 1_000 : need + 10;
        var tooMuch = await targetClient!.RebuyAsync(invalidAmt, tableId);
        Assert.False(tooMuch.Ok);
        Assert.Equal(ErrorCodes.InvalidAmount, tooMuch.Error!.Code);

        // B3 no Hub: com dívida em purchases, Rebuy é recusado com CHIP_DEBT sem debitar.
        await db.ExecAsync($"""
            INSERT INTO purchases (user_id, store, sku, chips, state, refund_via, refund_debited, debt, store_transaction_id, store_checked_at)
            VALUES ('{uid}', 'google', 'chips_500', 500, 'refunded', 'store', 400, 100, 'tx-debt-hub', now());
            """);
        var balBefore = await host.Ledger.GetBalanceAsync(uid);
        var debtAck = await targetClient.RebuyAsync(need, tableId);
        Assert.False(debtAck.Ok);
        Assert.Equal(ErrorCodes.ChipDebt, debtAck.Error!.Code);
        Assert.Equal(balBefore, await host.Ledger.GetBalanceAsync(uid));
        await db.ExecAsync("DELETE FROM purchases WHERE store_transaction_id = 'tx-debt-hub'");

        // B4 no Hub: sem identidade de loja (apenas guest), Rebuy é recusado com STORE_ACCOUNT_REQUIRED.
        await db.ExecAsync($"DELETE FROM auth_identities WHERE user_id = '{uid}' AND provider IN ('google', 'apple')");
        var guestRebuyAck = await targetClient.RebuyAsync(need, tableId);
        Assert.False(guestRebuyAck.Ok);
        Assert.Equal(ErrorCodes.StoreAccountRequired, guestRebuyAck.Error!.Code);
        Assert.Equal(balBefore, await host.Ledger.GetBalanceAsync(uid));
        await host.LinkStoreAsync(targetPlayer, "google");

        // B1: recompra/complemento exato até 200 aceito no Hub e debitado exatamente no ledger!
        var okRebuy = await targetClient.RebuyAsync(need, tableId);
        Assert.True(okRebuy.Ok);
        Assert.Equal(balBefore - need, await host.Ledger.GetBalanceAsync(uid));

        // Garante que nenhum outro humano zerado fique sem recompra e encerre a mesa (4 → 3) antes da próxima mão.
        if (host.Tables.TryGetTable(tableId, out var tNow))
        {
            foreach (var (p, c) in allPlayers)
            {
                if (p == targetPlayer) continue;
                var s = tNow.Seats.FirstOrDefault(x => x?.UserId == p.UserId);
                if (s is not null && (tNow.Actor.Current.State.Seats[s.Seat]?.Stack ?? -1) == 0)
                    Assert.True((await c.RebuyAsync(200, tableId)).Ok);
            }
        }

        // Avança para a próxima pausa WaitingForPlayers com algum humano abaixo de 200 para provar PRIVATE_LOSS_LIMIT no Hub e depois na sala (sem deletar ledger!).
        Phone? limPlayer = null;
        PrivateGameClient? limClient = null;
        long limStack = -1;
        if (host.Clock.NextDueMs is { } nextMs) host.Clock.AdvanceTo(nextMs);
        for (var step = 0; step < 600; step++)
        {
            await host.SettleAsync();
            if (host.Tables.TryGetTable(tableId, out var t2) && t2.Actor.Current.State.Phase == TablePhase.WaitingForPlayers)
            {
                foreach (var (p, c) in allPlayers)
                {
                    var s = t2.Seats.FirstOrDefault(x => x?.UserId == p.UserId);
                    if (s is not null)
                    {
                        var st = t2.Actor.Current.State.Seats[s.Seat]?.Stack ?? -1;
                        if (st is >= 0 and < 200)
                        {
                            limPlayer = p;
                            limClient = c;
                            limStack = st;
                            break;
                        }
                    }
                }
                if (limPlayer is not null) break;
            }
            var due = host.Clock.NextDueMs ?? throw new InvalidOperationException("Sem prazo agendado");
            host.Clock.AdvanceTo(due);
        }
        Assert.NotNull(limPlayer);
        var limUid = Guid.Parse(limPlayer!.UserId);
        var limNeed = 200 - limStack;
        var limBalBefore = await host.Ledger.GetBalanceAsync(limUid);

        // B2 no Hub: com perda acumulada de 1.200 em partidas privadas nas últimas 24 h, Rebuy é recusado com PRIVATE_LOSS_LIMIT sem debitar.
        var pastTable = "tpastlimit01";
        var exitAt = host.Time.GetUtcNow().AddHours(-2);
        var other = Guid.Parse(limPlayer == h1 ? guest.UserId : h1.UserId);
        await db.ExecAsync($"""
            INSERT INTO private_table_entries (table_id, user_id, host_user_id, entry_via, created_at)
            VALUES ('{pastTable}', '{limUid}', '{other}', 'link', '{exitAt.AddMinutes(-10):O}');
            INSERT INTO chip_ledger (user_id, delta, balance_after, reason, ref_id, idempotency_key, created_at)
            VALUES ('{limUid}', -1200, 1800, 'table_buyin', '{pastTable}', 'e2e-lim-buyin', '{exitAt.AddMinutes(-10):O}');
            INSERT INTO wallet_operations (idempotency_key, kind, owner_type, user_id, tier, table_id, seat, amount, balance_after, created_at)
            VALUES ('e2e-lim-cashout', 'cashout', 'user', '{limUid}', 'rookie', '{pastTable}', 0, 0, 1800, '{exitAt:O}');
            """);
        var limitRebuyAck = await limClient!.RebuyAsync(limNeed, tableId);
        Assert.False(limitRebuyAck.Ok);
        Assert.Equal(ErrorCodes.PrivateLossLimit, limitRebuyAck.Error!.Code);
        Assert.Equal(limBalBefore, await host.Ledger.GetBalanceAsync(limUid));

        // Encerra a partida saindo com um jogador (4 → 3 sem bots) para voltar à sala em waiting e testar yourEntry + retryAt + 409 na sala!
        var leaver = limPlayer == h4 ? c3 : c4;
        Assert.True((await leaver.LeaveTableAsync(tableId)).Ok);
        await host.RunUntilAsync(() => !host.Tables.TryGetTable(tableId, out _), maxSteps: 600);
        await host.WaitForAsync(async () => (await host.CurrentRoomAsync(h1)).GetProperty("phase").GetString() == "waiting", "volta à sala");

        // B2 na sala: o jogador no limite vê yourEntry com limit=1200 e retryAt, e start/confirm retorna 409 PRIVATE_LOSS_LIMIT com os mesmos campos!
        var roomLimited = await host.CurrentRoomAsync(limPlayer);
        var yourEntryLim = roomLimited.GetProperty("yourEntry");
        Assert.Equal("PRIVATE_LOSS_LIMIT", yourEntryLim.GetProperty("code").GetString());
        Assert.Equal(1200, yourEntryLim.GetProperty("limit").GetInt32());
        Assert.True(yourEntryLim.GetProperty("retryAt").GetInt64() > host.Time.GetUtcNow().ToUnixTimeMilliseconds());

        if (limPlayer == h1)
        {
            var startLim = await host.StartRoundAsync(h1, roomLimited.GetProperty("version").GetInt32(), expected: "409 PRIVATE_LOSS_LIMIT");
            Assert.Equal(1200, startLim.GetProperty("limit").GetInt32());
            Assert.Equal(yourEntryLim.GetProperty("retryAt").GetInt64(), startLim.GetProperty("retryAt").GetInt64());
        }
        else
        {
            var h1Room = await host.CurrentRoomAsync(h1);
            var confLim = await host.StartRoundAsync(h1, h1Room.GetProperty("version").GetInt32());
            var sidLim = confLim.GetProperty("start").GetProperty("startId").GetGuid();
            var confirmLim = await host.ConfirmRoundAsync(limPlayer, sidLim, expected: "409 PRIVATE_LOSS_LIMIT");
            Assert.Equal(1200, confirmLim.GetProperty("limit").GetInt32());
            Assert.Equal(yourEntryLim.GetProperty("retryAt").GetInt64(), confirmLim.GetProperty("retryAt").GetInt64());
        }

        // B3 na sala: conta com dívida vê yourEntry.code = CHIP_DEBT e POST /start retorna 409 CHIP_DEBT.
        var hDebt = await host.CreatePlayerAsync("Bia", savedAccount: true, balance: 2_000, device: "dev-bia");
        await db.ExecAsync($"""
            INSERT INTO purchases (user_id, store, sku, chips, state, refund_via, refund_debited, debt, store_transaction_id, store_checked_at)
            VALUES ('{hDebt.UserId}', 'google', 'chips_500', 500, 'refunded', 'store', 300, 200, 'tx-debt-room', now());
            """);
        var debtRoom = await host.CreateRoomAsync(hDebt, fillWithBots: true);
        Assert.Equal("CHIP_DEBT", debtRoom.GetProperty("yourEntry").GetProperty("code").GetString());
        var hPeer = await host.CreatePlayerAsync("Otto", savedAccount: true, balance: 2_000, device: "dev-otto");
        var dCode = await host.CreateLinkAsync(hDebt);
        await host.JoinRoomAsync(hPeer, dCode);
        var dReady = await host.CurrentRoomAsync(hDebt);
        await host.StartRoundAsync(hDebt, dReady.GetProperty("version").GetInt32(), expected: "409 CHIP_DEBT");
    }

    [Fact(DisplayName = "E2E C4-C5 (PRV-19): queda do servidor no meio da mão devolve escrow via crash_refund e 2º boot é idempotente")]
    public async Task E2E_04_PRV_19_ServerCrashMidHand_RecoveryAndSecondBootIdempotency()
    {
        await using var db = await pg.CreateAsync();
        string tableId;
        Guid startId;
        Phone h1, h2;

        // Boot 1: partida privada joga 2 mãos completas e entra InHand na mão 3, então "cai" abruptamente (DisposeAsync sem drain/cash-out).
        await using (var host1 = new PrivateMatchHost(db, seed: 7404))
        {
            h1 = await host1.CreatePlayerAsync("Teo", savedAccount: true, balance: 2_000, device: "dev-teo");
            h2 = await host1.CreatePlayerAsync("Mel", savedAccount: true, balance: 2_000, device: "dev-mel");
            var c1 = await host1.ConnectHubAsync(h1, autoPlay: true);
            var c2 = await host1.ConnectHubAsync(h2, autoPlay: true);

            await host1.CreateRoomAsync(h1, fillWithBots: true);
            var code = await host1.CreateLinkAsync(h1);
            await host1.JoinRoomAsync(h2, code);

            var ready = await host1.CurrentRoomAsync(h1);
            var conf = await host1.StartRoundAsync(h1, ready.GetProperty("version").GetInt32());
            startId = conf.GetProperty("start").GetProperty("startId").GetGuid();
            var playing = await host1.ConfirmRoundAsync(h2, startId);
            tableId = playing.GetProperty("match").GetProperty("tableId").GetString()!;

            // Joga 2 mãos completas, depois segura os humanos para estacionar no meio da mão 3.
            await host1.RunUntilAsync(() =>
                host1.Sink.Updates.Where(u => u.TableId == tableId).SelectMany(u => u.Events).OfType<HandEnded>().Count() >= 2,
                maxSteps: 800);
            c1.Hold = true;
            c2.Hold = true;
            await host1.RunUntilAsync(() =>
                host1.Tables.TryGetTable(tableId, out var t) && t.Actor.Current.State.Phase == TablePhase.InHand,
                maxSteps: 200);
        } // Queda abrupta: nenhum cash-out rodou; escrows da mão 2 seguem gravados no PostgreSQL!

        var escrowsBeforeBoot = await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'");
        Assert.True(escrowsBeforeBoot >= 2);

        // Boot 2: servidor real sobe com Persistence:RecoverEscrowOnStartup=true + InstanceLock real.
        long h1AfterRecovery, h2AfterRecovery, humanRefunds, botRefunds;
        await using (var host2 = new PrivateMatchHost(db, seed: 7405))
        {
            // Força inicialização do WebApplicationFactory (executa HostedServices, incluindo EscrowRecoveryService).
            var integrity = await host2.AdminIntegrityAsync();
            Assert.Equal(0, integrity.PrivateTables);

            Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{tableId}'"));
            humanRefunds = await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{tableId}' AND reason = 'crash_refund'");
            botRefunds = await db.ScalarAsync($"SELECT count(*) FROM house_ledger WHERE ref_id = '{tableId}' AND reason = 'crash_refund'");
            Assert.True(humanRefunds >= 1);
            Assert.True(botRefunds >= 1);
            Assert.True(await db.ScalarAsync($"SELECT count(*) FROM wallet_operations WHERE table_id = '{tableId}' AND kind = 'crash'") >= 2);

            // Conservação exata no ledger e no sistema inteiro!
            Assert.Equal(0, await host2.Ledger.GetTableNetAsync(tableId));
            Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());

            // Sala não existe mais após reinício; startId antigo dá 404.
            await host2.CurrentRoomAsync(h1, expected: "404 NOT_FOUND");
            await host2.ConfirmRoundAsync(h2, startId, expected: "404 NOT_FOUND");

            h1AfterRecovery = await host2.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId));
            h2AfterRecovery = await host2.Ledger.GetBalanceAsync(Guid.Parse(h2.UserId));
        }

        // Boot 3 (idempotência): nenhum novo crash_refund, saldos idênticos.
        await using (var host3 = new PrivateMatchHost(db, seed: 7406))
        {
            _ = await host3.AdminIntegrityAsync();
            Assert.Equal(humanRefunds, await db.ScalarAsync($"SELECT count(*) FROM chip_ledger WHERE ref_id = '{tableId}' AND reason = 'crash_refund'"));
            Assert.Equal(botRefunds, await db.ScalarAsync($"SELECT count(*) FROM house_ledger WHERE ref_id = '{tableId}' AND reason = 'crash_refund'"));
            Assert.Equal(h1AfterRecovery, await host3.Ledger.GetBalanceAsync(Guid.Parse(h1.UserId)));
            Assert.Equal(h2AfterRecovery, await host3.Ledger.GetBalanceAsync(Guid.Parse(h2.UserId)));
            Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
        }
    }

    [Fact(DisplayName = "E2E D1-D2 (PRV-11/PRV-20): stop/resume e drain encerram privadas sem tocar pública e atualizam /admin/integrity")]
    public async Task E2E_05_PRV_20_EmergencyStopResume_AndDrain_WithPublicTableUntouched()
    {
        await using var db = await pg.CreateAsync();
        await using var host = new PrivateMatchHost(db, seed: 7505);

        // 1. Mesa privada #1 em InHand (H1 + H2 + 2 bots).
        var h1 = await host.CreatePlayerAsync("Ivo", savedAccount: true, balance: 2_000, device: "dev-ivo");
        var h2 = await host.CreatePlayerAsync("Lua", savedAccount: true, balance: 2_000, device: "dev-lua");
        var c1 = await host.ConnectHubAsync(h1, autoPlay: true);
        var c2 = await host.ConnectHubAsync(h2, autoPlay: true);
        c1.Hold = true;
        c2.Hold = true;

        await host.CreateRoomAsync(h1, fillWithBots: true);
        var code1 = await host.CreateLinkAsync(h1);
        await host.JoinRoomAsync(h2, code1);
        var conf1 = await host.StartRoundAsync(h1, (await host.CurrentRoomAsync(h1)).GetProperty("version").GetInt32());
        var play1 = await host.ConfirmRoundAsync(h2, conf1.GetProperty("start").GetProperty("startId").GetGuid());
        var privTable1 = play1.GetProperty("match").GetProperty("tableId").GetString()!;

        // 2. Sala privada #2 em confirming (H3 + H4, só H3 confirmou).
        var h3 = await host.CreatePlayerAsync("Rui", savedAccount: true, balance: 2_000, device: "dev-rui");
        var h4 = await host.CreatePlayerAsync("Zoe", savedAccount: true, balance: 2_000, device: "dev-zoe");
        var c3 = await host.ConnectHubAsync(h3, autoPlay: true);
        var c4 = await host.ConnectHubAsync(h4, autoPlay: true);
        await host.CreateRoomAsync(h3, fillWithBots: true);
        var code2 = await host.CreateLinkAsync(h3);
        await host.JoinRoomAsync(h4, code2);
        var conf2 = await host.StartRoundAsync(h3, (await host.CurrentRoomAsync(h3)).GetProperty("version").GetInt32());
        Assert.Equal("confirming", conf2.GetProperty("phase").GetString());

        // 3. Mesa pública em InHand (H5 + bots).
        var h5 = await host.CreatePlayerAsync("Pub", savedAccount: true, balance: 2_000, device: "dev-pub");
        var c5 = await host.ConnectHubAsync(h5, autoPlay: true);
        c5.Hold = true;
        Assert.True((await c5.JoinPublicAsync("rookie", 200)).Ok);

        await host.RunUntilAsync(() =>
            host.Tables.TryGetTable(privTable1, out var tp) && tp.Actor.Current.State.Phase == TablePhase.InHand
            && host.Tables.Tables.Any(t => !t.IsPrivate && t.Actor.Current.State.Phase == TablePhase.InHand),
            maxSteps: 200);
        var pubTableId = host.Tables.Tables.Single(t => !t.IsPrivate).TableId;

        // D1: fora do loopback → 404!
        host.RemoteIp = IPAddress.Parse("203.0.113.10");
        var outside = await host.AdminPostAsync("/admin/private-tables/stop");
        Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        // D1: loopback → stop encerra privada #1 no fim da mão, anula sala #2 em confirming, NÃO toca mesa pública!
        host.RemoteIp = IPAddress.Loopback;
        var stopRes = await host.AdminPostAsync("/admin/private-tables/stop");
        Assert.Equal(HttpStatusCode.OK, stopRes.StatusCode);
        var stopJson = JsonDocument.Parse(await stopRes.Content.ReadAsStringAsync()).RootElement;
        Assert.True(stopJson.GetProperty("stopped").GetBoolean());
        Assert.Equal(1, stopJson.GetProperty("tables").GetInt32());

        // Sala #2 foi anulada (0 débitos para H3/H4) e novo start retorna 503 NOT_AVAILABLE.
        var room2AfterStop = await host.CurrentRoomAsync(h3);
        Assert.Equal("waiting", room2AfterStop.GetProperty("phase").GetString());
        Assert.False(room2AfterStop.GetProperty("canStart").GetBoolean());
        Assert.Equal("NOT_AVAILABLE", room2AfterStop.GetProperty("startBlockedReason").GetString());
        Assert.Equal(2_000, await host.Ledger.GetBalanceAsync(Guid.Parse(h3.UserId)));
        Assert.Equal(2_000, await host.Ledger.GetBalanceAsync(Guid.Parse(h4.UserId)));
        await host.StartRoundAsync(h3, room2AfterStop.GetProperty("version").GetInt32(), expected: "503 NOT_AVAILABLE");

        // Deixa a mão corrente da mesa privada #1 terminar: devolve 100% e volta à sala com MATCH_STOPPED.
        c1.StartPlaying();
        c2.StartPlaying();
        await host.RunUntilAsync(() => !host.Tables.TryGetTable(privTable1, out _), maxSteps: 600);
        await host.WaitForAsync(async () => (await host.CurrentRoomAsync(h1)).GetProperty("phase").GetString() == "waiting", "volta à sala após stop");

        var room1AfterStop = await host.CurrentRoomAsync(h1);
        Assert.Equal("MATCH_STOPPED", room1AfterStop.GetProperty("notice").GetProperty("code").GetString());
        Assert.True(room1AfterStop.GetProperty("notice").GetProperty("returned").GetInt64() >= 0);
        Assert.Equal(0, await db.ScalarAsync($"SELECT count(*) FROM table_escrow WHERE table_id = '{privTable1}'"));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(privTable1));

        // Mesa pública continua viva e com H5 sentado!
        Assert.True(host.Tables.TryGetTable(pubTableId, out _));
        Assert.True(host.Tables.TryGetSeat(h5.UserId, out _));

        // /admin/integrity reflete privateTables=0, privateTablesStopped=true e privateBankNetToday exato do banco!
        await host.PersistenceWorker.FlushAsync(CancellationToken.None);
        var expectedBankNet = await db.ScalarAsync("SELECT coalesce(-sum(net_vs_bots), 0) FROM private_bot_daily WHERE day_utc = (now() AT TIME ZONE 'UTC')::date");
        var snapStopped = await host.AdminIntegrityAsync();
        Assert.Equal(0, snapStopped.PrivateTables);
        Assert.True(snapStopped.PrivateTablesStopped);
        Assert.Equal(expectedBankNet, snapStopped.PrivateBankNetToday);

        // Resume libera novas partidas privadas!
        var resumeRes = await host.AdminPostAsync("/admin/private-tables/resume");
        Assert.Equal(HttpStatusCode.OK, resumeRes.StatusCode);
        Assert.False((await host.AdminIntegrityAsync()).PrivateTablesStopped);

        // D2: Drain com nova privada #2 em InHand + sala #1 em confirming + mesa pública de H5!
        c3.Hold = true;
        c4.Hold = true;
        var room2Ready = await host.CurrentRoomAsync(h3);
        Assert.True(room2Ready.GetProperty("canStart").GetBoolean());
        var conf2New = await host.StartRoundAsync(h3, room2Ready.GetProperty("version").GetInt32());
        var play2 = await host.ConfirmRoundAsync(h4, conf2New.GetProperty("start").GetProperty("startId").GetGuid());
        var privTable2 = play2.GetProperty("match").GetProperty("tableId").GetString()!;

        var conf1New = await host.StartRoundAsync(h1, (await host.CurrentRoomAsync(h1)).GetProperty("version").GetInt32());
        Assert.Equal("confirming", conf1New.GetProperty("phase").GetString());

        await host.RunUntilAsync(() => host.Tables.TryGetTable(privTable2, out var t2) && t2.Actor.Current.State.Phase == TablePhase.InHand, maxSteps: 200);

        var drainRes = await host.AdminPostAsync("/admin/drain");
        Assert.Equal(HttpStatusCode.OK, drainRes.StatusCode);

        // Sala #1 em confirming anulada e canStart = false.
        var room1Draining = await host.CurrentRoomAsync(h1);
        Assert.Equal("waiting", room1Draining.GetProperty("phase").GetString());
        Assert.False(room1Draining.GetProperty("canStart").GetBoolean());

        // Libera jogadores: privada #2 e pública encerram ao fim da mão, escrow zera e fichas conservam 100%.
        c3.StartPlaying();
        c4.StartPlaying();
        c5.StartPlaying();
        await host.RunUntilAsync(() => host.Tables.Tables.Count == 0, maxSteps: 800);
        await host.SettleAsync();

        Assert.Equal(0, await db.ScalarAsync("SELECT count(*) FROM table_escrow"));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(privTable2));
        Assert.Equal(0, await host.Ledger.GetTableNetAsync(pubTableId));
        Assert.Equal(await db.GrantedAsync(), await db.ChipsInSystemAsync());
    }
}
