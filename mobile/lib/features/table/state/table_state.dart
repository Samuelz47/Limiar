/// Estado da mesa no cliente: **cache** do `TableSnapshot` (docs/03 §3.6), nunca a verdade.
///
/// [TableState.view] tem a mesma forma do snapshot que o servidor mandaria para este assento na
/// mesma `stateVersion`; o resto são dados que o fio trouxe e o snapshot não carrega (resultado do
/// showdown, prêmios, oferta de recompra…), para a UI animar. Nada aqui é calculado pelo cliente
/// (`AGENTS.md` §4, regra 1): os valores vêm dos eventos (table_reducer.dart).
library;

import 'package:flutter/foundation.dart';

import '../../../contracts/contracts.dart';

@immutable
final class TableState {
  const TableState({
    required this.tableId,
    required this.handId,
    required this.stateVersion,
    required this.serverTime,
    required this.view,
    this.participants = const <int>[],
    this.stayedSeats = const <int>{},
    this.bettingRound,
    this.potTotal,
    this.showdown,
    this.awards,
    this.nextHandAt,
    this.rebuyOffer,
    this.removal,
    this.lastEvent,
  });

  /// Estado inicial a partir de um envelope `TableSnapshot`.
  factory TableState.fromSnapshot(
    EventEnvelope e, {
    RebuyOfferPayload? keepRebuyOffer,
  }) {
    final snap = e.payload as TableSnapshotPayload;
    return TableState(
      tableId: e.tableId,
      handId: e.handId,
      stateVersion: e.stateVersion,
      serverTime: e.serverTime,
      view: snap,
      // O snapshot não lista os participantes: quem tem carta está na mão.
      participants: <int>[
        for (final s in snap.seats)
          if (s.cards?.isNotEmpty ?? false) s.seat,
      ],
      stayedSeats: <int>{
        for (final s in snap.seats)
          if (s.status == SeatStatus.stayed) s.seat,
      },
      bettingRound: snap.turn?.bettingRound,
      nextHandAt: snap.ending?.nextHandAt,
      rebuyOffer: keepRebuyOffer,
      lastEvent: e,
    );
  }

  /// Envelope: mesa, mão (`null` entre mãos), última versão aplicada e `serverTime` dela.
  final String tableId;
  final String? handId;
  final int stateVersion;
  final int serverTime;

  /// O snapshot como o servidor o projetaria para [yourSeat] nesta versão.
  final TableSnapshotPayload view;

  /// Assentos da mão atual (`HandStarted.participants`, na ordem de ação).
  final List<int> participants;

  /// Assentos que pararam nesta mão (`PlayerStayed`). Só para o `status` voltar a `stayed` quando a
  /// aposta não paga devolve fichas a quem estava `allIn` (docs/03 §3.5, ordem do `status`).
  final Set<int> stayedSeats;

  /// Rodada de apostas atual (1 ou 2), copiada da fase/turno do servidor (`null` fora de `Betting`).
  final int? bettingRound;

  /// Último `BetPlaced.potTotal` da rodada em curso (fichas na mesa, incluindo as apostas ainda
  /// fora dos potes). `null` fora de uma rodada de apostas ou depois de um snapshot.
  final int? potTotal;

  /// `ShowdownRevealed` da mão (totais, estouro e ranking vêm só daqui).
  final ShowdownRevealedPayload? showdown;

  /// `PotsAwarded` da mão (vencedores e valores de cada pote).
  final PotsAwardedPayload? awards;

  /// `HandEnded.nextHandAt` ou `TableSnapshot.ending.nextHandAt` (epoch ms UTC).
  final int? nextHandAt;

  /// `RebuyOffer` deste assento, enquanto ele estiver `sittingOut`.
  final RebuyOfferPayload? rebuyOffer;

  /// `PlayerRemoved` deste assento (a UI volta ao lobby).
  final PlayerRemovedPayload? removal;

  /// Último evento aplicado (gatilho de animação/som). Não entra na igualdade.
  final EventEnvelope? lastEvent;

  int get yourSeat => view.yourSeat;
  List<SeatDto> get seats => view.seats;

  /// Assento [index], ou `null` fora de 0..5.
  SeatDto? seat(int index) =>
      index >= 0 && index < view.seats.length ? view.seats[index] : null;

  /// O próprio assento.
  SeatDto? get you => seat(view.yourSeat);

  /// O snapshot equivalente (envelope + payload), para comparar com o do servidor.
  EventEnvelope toSnapshotEnvelope() => EventEnvelope(
    type: 'TableSnapshot',
    tableId: tableId,
    handId: handId,
    stateVersion: stateVersion,
    serverTime: serverTime,
    payload: view,
  );

  TableState copyWith({
    Object? handId = _keep,
    int? stateVersion,
    int? serverTime,
    TableSnapshotPayload? view,
    List<int>? participants,
    Set<int>? stayedSeats,
    Object? bettingRound = _keep,
    Object? potTotal = _keep,
    Object? showdown = _keep,
    Object? awards = _keep,
    Object? nextHandAt = _keep,
    Object? rebuyOffer = _keep,
    Object? removal = _keep,
    Object? lastEvent = _keep,
  }) => TableState(
    tableId: tableId,
    handId: _or(handId, this.handId),
    stateVersion: stateVersion ?? this.stateVersion,
    serverTime: serverTime ?? this.serverTime,
    view: view ?? this.view,
    participants: participants ?? this.participants,
    stayedSeats: stayedSeats ?? this.stayedSeats,
    bettingRound: _or(bettingRound, this.bettingRound),
    potTotal: _or(potTotal, this.potTotal),
    showdown: _or(showdown, this.showdown),
    awards: _or(awards, this.awards),
    nextHandAt: _or(nextHandAt, this.nextHandAt),
    rebuyOffer: _or(rebuyOffer, this.rebuyOffer),
    removal: _or(removal, this.removal),
    lastEvent: _or(lastEvent, this.lastEvent),
  );

  @override
  bool operator ==(Object other) =>
      identical(this, other) ||
      other is TableState &&
          other.tableId == tableId &&
          other.handId == handId &&
          other.stateVersion == stateVersion &&
          other.serverTime == serverTime &&
          other.view == view &&
          listEquals(other.participants, participants) &&
          setEquals(other.stayedSeats, stayedSeats) &&
          other.bettingRound == bettingRound &&
          other.potTotal == potTotal &&
          other.showdown == showdown &&
          other.awards == awards &&
          other.nextHandAt == nextHandAt &&
          other.rebuyOffer == rebuyOffer &&
          other.removal == removal;

  @override
  int get hashCode => Object.hash(
    tableId,
    handId,
    stateVersion,
    serverTime,
    view,
    Object.hashAll(participants),
    Object.hashAllUnordered(stayedSeats),
    bettingRound,
    potTotal,
    showdown,
    awards,
    nextHandAt,
    rebuyOffer,
    removal,
  );

  @override
  String toString() =>
      'TableState($tableId v$stateVersion ${view.phase}/${view.step})';
}

const Object _keep = Object();

T _or<T>(Object? value, T current) =>
    identical(value, _keep) ? current : value as T;

/// `copyWith` do snapshot gerado (os DTOs de `contracts.g.dart` não têm).
extension TableSnapshotCopy on TableSnapshotPayload {
  TableSnapshotPayload copyWith({
    String? phase,
    Object? step = _keep,
    Object? buttonSeat = _keep,
    Object? handNumber = _keep,
    Object? limit = _keep,
    int? ante,
    int? deckCount,
    List<SeatDto>? seats,
    List<PotDto>? pots,
    Object? turn = _keep,
    Object? reveal = _keep,
    int? currentBet,
    Object? ending = _keep,
    Object? results = _keep,
    Object? leaveAfterHand = _keep,
  }) => TableSnapshotPayload(
    protocolVersion: protocolVersion,
    tier: tier,
    ante: ante ?? this.ante,
    phase: phase ?? this.phase,
    step: _or(step, this.step),
    buttonSeat: _or(buttonSeat, this.buttonSeat),
    handNumber: _or(handNumber, this.handNumber),
    limit: _or(limit, this.limit),
    deckCount: deckCount ?? this.deckCount,
    yourSeat: yourSeat,
    seats: seats ?? this.seats,
    pots: pots ?? this.pots,
    turn: _or(turn, this.turn),
    reveal: _or(reveal, this.reveal),
    currentBet: currentBet ?? this.currentBet,
    ending: _or(ending, this.ending),
    results: _or(results, this.results),
    leaveAfterHand: _or(leaveAfterHand, this.leaveAfterHand),
  );
}

/// Resumo congelado do assento [seat] na mão liquidada, copiado de `view.results` (D-305).
/// Nunca calcula nem infere quando `results` está ausente.
HandResultDto? handResultFor(TableState? s, int seat) {
  final results = s?.view.results;
  if (results == null) return null;
  for (final r in results) {
    if (r.seat == seat) return r;
  }
  return null;
}

/// `true` quando o jogador local participa da mão atual (`handId != null`).
///
/// Em `Showdown`/`Payout`, quem sentou durante o intervalo (`waiting`) ou não consta em `results`
/// não pertence à mão liquidada; nas demais fases com mão, apenas assentos que não estão
/// `waiting`/`sittingOut`/`empty` participam (`docs/03` §3.3, D-305, SEC-D305-01).
bool isLocalInCurrentHand(TableState? s) {
  if (s == null || s.handId == null) return false;
  final you = s.you;
  if (you == null) return false;
  final settledPhase = s.view.phase == 'Showdown' || s.view.phase == 'Payout';
  if (settledPhase) {
    final results = s.view.results;
    if (results != null) {
      return handResultFor(s, you.seat) != null;
    }
    return you.status != SeatStatus.waiting &&
        you.status != SeatStatus.sittingOut &&
        you.status != SeatStatus.empty &&
        ((you.cards?.isNotEmpty ?? false) || you.status == SeatStatus.folded);
  }
  return you.status != SeatStatus.waiting &&
      you.status != SeatStatus.sittingOut &&
      you.status != SeatStatus.empty;
}

/// `true` durante a janela de contagem do Showdown (antes de `payoutAt`), quando nenhum sinal
/// do desfecho nem alteração de stack pode aparecer (`docs/05` §4.4, `docs/03` §3.6, D-305).
bool isCountingShowdown(TableState? s) =>
    s != null &&
    s.view.phase == 'Showdown' &&
    (s.view.ending != null ||
        s.view.results != null ||
        (s.awards != null && !s.awards!.byForfeit));

/// Stack a exibir para o assento [seat]: durante a contagem do Showdown mostra
/// `stackBeforePayout` do servidor; a partir de `Payout` (ou nas demais fases), `seat.stack`.
int? displayStackFor(TableState? s, int seat) {
  final dto = s?.seat(seat);
  if (dto == null) return null;
  if (isCountingShowdown(s)) {
    final result = handResultFor(s, seat);
    if (result != null) return result.stackBeforePayout;
  }
  return dto.stack;
}

/// `copyWith` do assento gerado.
extension SeatCopy on SeatDto {
  SeatDto copyWith({
    SeatStatus? status,
    int? stack,
    int? roundContrib,
    int? handContrib,
    int? afkStrikes,
    List<CardDto>? cards,
  }) => SeatDto(
    seat: seat,
    status: status ?? this.status,
    playerId: playerId,
    displayName: displayName,
    avatarSku: avatarSku,
    cardBackSku: cardBackSku,
    stack: stack ?? this.stack,
    roundContrib: roundContrib ?? this.roundContrib,
    handContrib: handContrib ?? this.handContrib,
    afkStrikes: afkStrikes ?? this.afkStrikes,
    isYou: isYou,
    cards: cards ?? this.cards,
  );
}
