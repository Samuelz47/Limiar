using System.Text.Json;
using System.Text.Json.Nodes;
using Limiar.Contracts;
using Limiar.Contracts.Commands;
using Limiar.Contracts.Private;
using Limiar.Contracts.Public;

namespace Limiar.Contracts.Tests;

/// <summary>Exemplos literais de docs/03 §3.2–§3.6: desserializa, reserializa e exige JSON idêntico.</summary>
public class RoundTripTests
{
    private const string H = "6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f";
    private const string C = "e1c2f3a4-0000-4000-8000-000000000001";

    public static TheoryData<string, Type, string> Samples => new()
    {
        // Comandos (§3.3)
        { "JoinMatchmaking", typeof(JoinMatchmakingCommand), $$"""{"commandId":"{{C}}","tier":"rookie","buyIn":600}""" },
        { "CancelMatchmaking", typeof(CancelMatchmakingCommand), $$"""{"commandId":"{{C}}"}""" },
        { "LeaveTable", typeof(LeaveTableCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q"}""" },
        { "SetLeaveAfterHand true (D-305)", typeof(SetLeaveAfterHandCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","enabled":true}""" },
        { "SetLeaveAfterHand false (D-305)", typeof(SetLeaveAfterHandCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","enabled":false}""" },
        { "LeaveSettledHand (D-305)", typeof(LeaveSettledHandCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}"}""" },
        { "ChooseReveal", typeof(ChooseRevealCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","slot":2}""" },
        { "PlaceBet raise", typeof(PlaceBetCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","turnId":57,"action":"raise","amount":120}""" },
        { "PlaceBet allIn (amount omitido)", typeof(PlaceBetCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","turnId":57,"action":"allIn"}""" },
        { "HitOrStay", typeof(HitOrStayCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","handId":"{{H}}","turnId":63,"decision":"hit"}""" },
        { "Rebuy", typeof(RebuyCommand), $$"""{"commandId":"{{C}}","tableId":"tbl_8f3k2q","amount":400}""" },
        { "Resync", typeof(ResyncCommand), """{"tableId":"tbl_8f3k2q"}""" },
        { "SyncClock", typeof(SyncClockCommand), """{"clientTime":1796320800000}""" },
        // Ack (§3.3)
        { "CommandAck ok", typeof(CommandAck), $$"""{"ok":true,"commandId":"{{C}}","stateVersion":1843,"error":null}""" },
        { "CommandAck erro", typeof(CommandAck), $$$"""{"ok":false,"commandId":"{{{C}}}","stateVersion":null,"error":{"code":"STALE_TURN","message":"Turno encerrado."}}""" },
        { "CommandAck erro com motivo (D-228)", typeof(CommandAck), $$$"""{"ok":false,"commandId":"{{{C}}}","stateVersion":null,"error":{"code":"SERVER_DRAINING","message":"x","reason":"REBUY_PENDING"}}""" },
        { "SyncClock ack", typeof(CommandAck<SyncClockResult>), $$"""{"ok":true,"commandId":"{{C}}","payload":{"serverTime":1796320800123},"stateVersion":null,"error":null}""" },
        // Envelope (§3.2)
        { "Envelope TurnStarted", typeof(EventEnvelope<TurnStartedPayload>),
          $$$"""{"type":"TurnStarted","tableId":"tbl_8f3k2q","handId":"{{{H}}}","stateVersion":1842,"serverTime":1796320800123,"payload":{"turnId":57,"seat":2,"phase":"Betting","bettingRound":1,"deadline":1796320820123,"legal":null}}""" },
        // Objetos comuns (§3.5)
        { "Seat oponente", typeof(SeatDto),
          """{"seat":2,"status":"active","playerId":"p_Q7x1","displayName":"Corvo_221","avatarSku":"avatar_owl","cardBackSku":"back_waves","stack":540,"roundContrib":20,"handContrib":30,"afkStrikes":0,"isYou":false,"cards":[{"faceUp":false},{"faceUp":false},{"faceUp":true,"value":5,"origin":"reveal"}]}""" },
        { "Seat vazio", typeof(SeatDto), """{"seat":2,"status":"empty"}""" },
        { "Pot", typeof(PotDto), """{"index":0,"amount":205,"eligibleSeats":[0,1,2,3]}""" },
        { "Legal apostas", typeof(BettingLegalDto), """{"canCheck":true,"callAmount":0,"canFold":false,"minBet":10,"minRaiseTo":null,"maxRaiseTo":540,"allInAmount":540,"halfPotTo":20,"potTo":40}""" },
        // D-024: BET-05 (ação fechada por all-in incompleto) → só call/fold; allInAmount null, nunca 0.
        { "Legal apostas BET-05", typeof(BettingLegalDto), """{"canCheck":false,"callAmount":50,"canFold":true,"minBet":null,"minRaiseTo":null,"maxRaiseTo":null,"allInAmount":null,"halfPotTo":null,"potTo":null}""" },
        // Eventos (§3.6)
        { "SeatChanged", typeof(SeatChangedPayload), """{"seat":{"seat":2,"status":"empty"}}""" },
        { "SeatChanged fim da mão (D-228)", typeof(SeatChangedPayload), """{"seat":{"seat":2,"status":"empty"},"handCleared":true}""" },
        { "HandStarted", typeof(HandStartedPayload), """{"handNumber":418,"buttonSeat":4,"firstToActSeat":0,"ante":10,"participants":[0,1,2,3,4],"deckCount":35}""" },
        { "AntesPosted", typeof(AntesPostedPayload), """{"posted":[{"seat":0,"amount":10,"allIn":false,"stack":530,"handContrib":10,"status":"active"}],"pots":[{"index":0,"amount":10,"eligibleSeats":[0]}]}""" },
        { "LimitRolled", typeof(LimitRolledPayload), """{"limit":9}""" },
        { "CardsDealt dono", typeof(CardsDealtPayload), """{"yourCards":[{"faceUp":false,"value":4,"slot":0},{"faceUp":false,"value":1,"slot":1},{"faceUp":false,"value":-2,"slot":2}],"deckCount":20}""" },
        { "CardsDealt outros", typeof(CardsDealtPayload), """{"yourCards":null,"deckCount":20}""" },
        { "RevealPhaseStarted", typeof(RevealPhaseStartedPayload), """{"deadline":1796320810123}""" },
        { "PlayerReady", typeof(PlayerReadyPayload), """{"seat":3}""" },
        { "CardsRevealed", typeof(CardsRevealedPayload), """{"reveals":[{"seat":0,"value":5,"auto":false}]}""" },
        { "CardsRevealed dono", typeof(OwnCardsRevealedPayload), """{"reveals":[{"seat":0,"value":5,"auto":false,"slot":1},{"seat":1,"value":3,"auto":true}]}""" },
        { "TurnStarted outros", typeof(TurnStartedPayload), """{"turnId":57,"seat":2,"phase":"Betting","bettingRound":1,"deadline":1796320820123,"legal":null}""" },
        { "TurnStarted da vez", typeof(OwnTurnStartedPayload), """{"turnId":57,"seat":2,"phase":"Betting","bettingRound":1,"deadline":1796320820123,"legal":{"canCheck":true,"callAmount":0,"canFold":false,"minBet":10,"minRaiseTo":null,"maxRaiseTo":540,"allInAmount":540,"halfPotTo":20,"potTo":40}}""" },
        { "TurnStarted compras", typeof(OwnTurnStartedPayload), """{"turnId":63,"seat":0,"phase":"HitOrStay","bettingRound":null,"deadline":1796320807000,"legal":{"canHit":true,"canStay":true}}""" },
        { "BetPlaced", typeof(BetPlacedPayload), """{"seat":2,"action":"raise","chipsAdded":110,"roundContrib":120,"stack":420,"currentBet":120,"potTotal":250,"auto":false,"handContrib":130,"status":"active"}""" },
        { "BettingRoundEnded", typeof(BettingRoundEndedPayload), """{"round":1,"uncalledReturned":[{"seat":2,"amount":60}],"pots":[{"index":0,"amount":205,"eligibleSeats":[0,1]}],"seats":[{"seat":2,"stack":480,"handContrib":70,"status":"active"}]}""" },
        { "PlayerHit", typeof(PlayerHitPayload), """{"seat":1,"card":{"faceUp":true,"value":-1,"origin":"hit"},"cardCount":4,"deckCount":14}""" },
        { "PlayerStayed", typeof(PlayerStayedPayload), """{"seat":1,"auto":false}""" },
        { "HitPhaseEnded", typeof(HitPhaseEndedPayload), """{"reason":"allStayed"}""" },
        { "HitPhaseEnded deckEmpty", typeof(HitPhaseEndedPayload), """{"reason":"deckEmpty"}""" },
        { "ShowdownRevealed", typeof(ShowdownRevealedPayload),
          """{"limit":9,"hands":[{"seat":0,"cards":[{"faceUp":true,"value":2,"origin":"showdown"},{"faceUp":true,"value":5,"origin":"reveal"},{"faceUp":true,"value":1,"origin":"showdown"},{"faceUp":true,"value":1,"origin":"hit"}],"total":9,"busted":false,"cardCount":4,"rank":1}]}""" },
        { "PotsAwarded", typeof(PotsAwardedPayload),
          """{"byForfeit":false,"pots":[{"index":0,"amount":250,"eligibleSeats":[0,1],"winners":[{"seat":0,"amount":125},{"seat":1,"amount":125}]}],"stacks":[{"seat":0,"stack":505},{"seat":1,"stack":125}]}""" },
        { "PotsAwarded com results (D-305)", typeof(PotsAwardedPayload),
          """{"byForfeit":false,"pots":[{"index":0,"amount":250,"eligibleSeats":[0,1],"winners":[{"seat":0,"amount":125},{"seat":1,"amount":125}]}],"stacks":[{"seat":0,"stack":505},{"seat":1,"stack":125}],"results":[{"seat":0,"contributed":125,"received":125,"net":0,"stackBeforePayout":380,"outcome":"Split"},{"seat":1,"contributed":125,"received":125,"net":0,"stackBeforePayout":0,"outcome":"Split"}]}""" },
        { "HandEnded", typeof(HandEndedPayload), """{"nextHandAt":1796320861000,"payoutAt":1796320858000}""" },
        { "AfkStrike", typeof(AfkStrikePayload), """{"seat":3,"strikes":1}""" },
        { "PlayerRemoved", typeof(PlayerRemovedPayload), """{"seat":3,"reason":"sessionReplaced"}""" },
        { "RebuyOffer", typeof(RebuyOfferPayload), """{"deadline":1796320871000,"min":200,"max":1000,"walletBalance":3150}""" },
        { "ServerNotice", typeof(ServerNoticePayload), """{"code":"DRAINING","message":"Atualização em 5 min."}""" },
        { "TableSnapshot", typeof(TableSnapshotPayload),
          """
          {"protocolVersion":1,"tier":"rookie","ante":10,"phase":"HitOrStay","step":null,"buttonSeat":4,"handNumber":418,"limit":9,"deckCount":14,"yourSeat":0,
           "seats":[
            {"seat":0,"status":"active","playerId":"p_A1","displayName":"Você","avatarSku":"avatar_fox","cardBackSku":"back_plain","stack":380,"roundContrib":0,"handContrib":120,"afkStrikes":0,"isYou":true,
             "cards":[{"faceUp":false,"value":2,"slot":0},{"faceUp":true,"value":5,"origin":"reveal","slot":1},{"faceUp":false,"value":1,"slot":2}]},
            {"seat":1,"status":"allIn","playerId":"p_Q7","displayName":"Corvo_221","avatarSku":"avatar_owl","cardBackSku":"back_waves","stack":0,"roundContrib":0,"handContrib":120,"afkStrikes":0,"isYou":false,
             "cards":[{"faceUp":false},{"faceUp":false},{"faceUp":true,"value":3,"origin":"reveal"},{"faceUp":true,"value":-1,"origin":"hit"}]},
            {"seat":2,"status":"empty"}],
           "pots":[{"index":0,"amount":250,"eligibleSeats":[0,1]}],
           "turn":{"turnId":63,"seat":0,"phase":"HitOrStay","bettingRound":null,"deadline":1796320807000,"legal":{"canHit":true,"canStay":true}},
           "reveal":null,
           "currentBet":0,"ending":null}
          """ },
        // D-024 (§3.6 reveal): os três estados de yourChoice.
        { "TableSnapshot ChoosingReveal", typeof(TableSnapshotPayload),
          """
          {"protocolVersion":1,"tier":"rookie","ante":10,"phase":"Dealing","step":"ChoosingReveal","buttonSeat":4,"handNumber":418,"limit":9,"deckCount":20,"yourSeat":0,
           "seats":[{"seat":2,"status":"empty"}],"pots":[{"index":0,"amount":40,"eligibleSeats":[0,1,3,4]}],"turn":null,
           "reveal":{"deadline":1796320810123,"readySeats":[0,3],"yourChoice":{"slot":1}},
           "currentBet":0,"ending":null}
          """ },
        // P-710 (§3.6 ending) e D-305 (results + leaveAfterHand): mão liquidada.
        { "TableSnapshot Showdown", typeof(TableSnapshotPayload),
          """
          {"protocolVersion":1,"tier":"rookie","ante":10,"phase":"Showdown","step":null,"buttonSeat":4,"handNumber":418,"limit":9,"deckCount":14,"yourSeat":0,
           "seats":[{"seat":2,"status":"empty"}],"pots":[],"turn":null,"reveal":null,"currentBet":0,
           "ending":{"payoutAt":1796320803000,"nextHandAt":1796320806000}}
          """ },
        { "TableSnapshot Showdown D-305", typeof(TableSnapshotPayload),
          """
          {"protocolVersion":1,"tier":"rookie","ante":10,"phase":"Showdown","step":null,"buttonSeat":4,"handNumber":418,"limit":9,"deckCount":14,"yourSeat":0,
           "seats":[{"seat":2,"status":"empty"}],"pots":[],"turn":null,"reveal":null,"currentBet":0,
           "ending":{"payoutAt":1796320803000,"nextHandAt":1796320806000},
           "results":[{"seat":0,"contributed":125,"received":125,"net":0,"stackBeforePayout":380,"outcome":"Split"},{"seat":1,"contributed":125,"received":125,"net":0,"stackBeforePayout":0,"outcome":"Split"}],
           "leaveAfterHand":true}
          """ },
        { "reveal sem escolha ainda", typeof(RevealWindowDto), """{"deadline":1796320810123,"readySeats":[3],"yourChoice":{"slot":null}}""" },
        { "reveal fora da mão", typeof(RevealWindowDto), """{"deadline":1796320810123,"readySeats":[],"yourChoice":null}""" },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Sample_round_trips_exactly(string name, Type type, string json)
    {
        var obj = JsonSerializer.Deserialize(json, type, ContractJson.Options);
        Assert.NotNull(obj);
        var back = JsonSerializer.Serialize(obj, type, ContractJson.Options);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(back)), $"{name}\n esperado: {json}\n obtido:   {back}");
    }

    /// <summary>D-228: os campos novos são opcionais, então o que foi gravado antes deles continua legível.</summary>
    [Theory]
    [InlineData(typeof(AntePostedDto), """{"seat":0,"amount":10,"allIn":false}""")]
    [InlineData(typeof(BetPlacedPayload), """{"seat":2,"action":"raise","chipsAdded":110,"roundContrib":120,"stack":420,"currentBet":120,"potTotal":250,"auto":false}""")]
    [InlineData(typeof(BettingRoundEndedPayload), """{"round":1,"uncalledReturned":[],"pots":[]}""")]
    [InlineData(typeof(HandEndedPayload), """{"nextHandAt":1796320861000}""")]
    [InlineData(typeof(BettingLegalDto), """{"canCheck":true,"callAmount":0,"canFold":false,"minBet":10,"minRaiseTo":null,"maxRaiseTo":540,"allInAmount":540}""")]
    public void Payload_without_the_D228_fields_is_still_read(Type type, string json) =>
        Assert.NotNull(JsonSerializer.Deserialize(json, type, ContractJson.Options));

    /// <summary>D-024: campos que podem ser <c>null</c> saem sempre no fio (nunca omitidos, nunca <c>0</c>).</summary>
    [Fact]
    public void Nullable_fields_of_D024_are_written_as_explicit_null()
    {
        Assert.Equal(
            """{"canCheck":false,"callAmount":50,"canFold":true,"minBet":null,"minRaiseTo":null,"maxRaiseTo":null,"allInAmount":null,"halfPotTo":null,"potTo":null}""",
            JsonSerializer.Serialize<LegalDtoBase>(new BettingLegalDto(false, 50, true, null, null, null, null), ContractJson.Options));
        Assert.Equal("""{"slot":null}""", JsonSerializer.Serialize(new RevealChoiceDto(null), ContractJson.Options));
        Assert.Equal("""{"deadline":5,"readySeats":[],"yourChoice":null}""",
            JsonSerializer.Serialize(new RevealWindowDto(5, [], null), ContractJson.Options));
    }

    /// <summary>D-024: <c>reveal</c>, <c>allInAmount</c> e <c>slot</c> são obrigatórios (podem ser <c>null</c>, não ausentes).</summary>
    [Theory]
    [InlineData(typeof(BettingLegalDto), """{"canCheck":false,"callAmount":50,"canFold":true,"minBet":null,"minRaiseTo":null,"maxRaiseTo":null}""")]
    [InlineData(typeof(RevealChoiceDto), """{}""")]
    [InlineData(typeof(RevealWindowDto), """{"deadline":1,"readySeats":[]}""")]
    [InlineData(typeof(TableSnapshotPayload), """{"protocolVersion":1,"tier":"rookie","ante":10,"phase":"WaitingForPlayers","step":null,"buttonSeat":null,"handNumber":null,"limit":null,"deckCount":0,"yourSeat":0,"seats":[],"pots":[],"turn":null,"currentBet":0}""")]
    public void Missing_required_D024_field_is_rejected(Type type, string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, ContractJson.Options));

    [Fact]
    public void Card_union_resolves_to_the_three_forms()
    {
        var cards = JsonSerializer.Deserialize<List<CardDtoBase>>(
            """[{"faceUp":false},{"faceUp":false,"value":4,"slot":1},{"faceUp":true,"value":3,"origin":"reveal"}]""", ContractJson.Options)!;
        Assert.IsType<HiddenCardDto>(cards[0]);
        Assert.IsType<OwnCardDto>(cards[1]);
        Assert.IsType<PublicCardDto>(cards[2]);
    }

    [Fact]
    public void Hidden_card_never_leaks_a_value_even_when_listed_with_others()
    {
        var json = JsonSerializer.Serialize<IReadOnlyList<CardDtoBase>>(
            [HiddenCardDto.Instance, PublicCardDto.Open(3, CardOrigin.Reveal)], ContractJson.Options);
        Assert.Equal("""[{"faceUp":false},{"value":3,"origin":"reveal","faceUp":true}]""", json);
    }
}
