import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/hub_fakes.dart';
import '../../../support/table_harness.dart';

/// Campos da D-228 e D-231 (`docs/03` §3.6, regras 6 a 9): o app copia o que o servidor mandou.
/// Os números abaixo não fecham com a conta antiga de propósito: se o app somar ou subtrair, falha.
void main() {
  // Mesa de 4 em compras (fixture 04): assentos 0..3, você é o 3.
  final base = stateAfter('04-aposta-call-compra', 30);

  TableState apply(
    TableState s,
    ServerEventPayload payload, {
    String? handId = 'mesma',
  }) =>
      reduceTable(
        s,
        EventEnvelope(
          type: 'x',
          tableId: s.tableId,
          handId: handId == 'mesma' ? s.handId : handId,
          stateVersion: s.stateVersion + 1,
          serverTime: s.serverTime,
          payload: payload,
        ),
      )!;

  test('AntesPosted: copia stack, handContrib e status', () {
    final s = apply(
      base,
      const AntesPostedPayload(
        posted: <AntePostedDto>[
          AntePostedDto(
            seat: 0,
            amount: 10,
            allIn: false,
            stack: 777,
            handContrib: 33,
            status: SeatStatus.allIn,
          ),
        ],
        pots: <PotDto>[],
      ),
    );
    final seat = s.seat(0)!;
    expect(seat.stack, 777);
    expect(seat.handContrib, 33);
    expect(seat.status, SeatStatus.allIn);
  });

  test('BetPlaced: copia handContrib e status (não soma chipsAdded)', () {
    final s = apply(
      base,
      const BetPlacedPayload(
        seat: 1,
        action: BetAction.call,
        chipsAdded: 40,
        roundContrib: 40,
        stack: 500,
        currentBet: 40,
        potTotal: 80,
        auto: false,
        handContrib: 999,
        status: SeatStatus.stayed,
      ),
    );
    final seat = s.seat(1)!;
    expect(seat.handContrib, 999);
    expect(seat.stack, 500);
    expect(seat.status, SeatStatus.stayed);
  });

  test('BettingRoundEnded: copia seats, zera roundContrib e não usa o '
      'uncalledReturned nas fichas', () {
    final before = apply(
      base,
      const BetPlacedPayload(
        seat: 1,
        action: BetAction.bet,
        chipsAdded: 100,
        roundContrib: 100,
        stack: 400,
        currentBet: 100,
        potTotal: 140,
        auto: false,
      ),
    );
    final s = apply(
      before,
      const BettingRoundEndedPayload(
        round: 2,
        uncalledReturned: <UncalledReturnedDto>[
          UncalledReturnedDto(seat: 1, amount: 60),
        ],
        pots: <PotDto>[],
        seats: <SeatChipsDto>[
          SeatChipsDto(
            seat: 1,
            stack: 461,
            handContrib: 49,
            status: SeatStatus.active,
          ),
        ],
      ),
    );
    final seat = s.seat(1)!;
    expect(seat.stack, 461);
    expect(seat.handContrib, 49);
    expect(seat.roundContrib, 0);
  });

  test('handCleared limpa a mão sem depender do handId e depois aplica o '
      'assento', () {
    final button = base.view.buttonSeat!;
    final seat = base.seat(button)!;
    final s = apply(
      base,
      SeatChangedPayload(
        seat: SeatDto(
          seat: button,
          status: SeatStatus.sittingOut,
          playerId: seat.playerId,
          displayName: seat.displayName,
          avatarSku: seat.avatarSku,
          cardBackSku: seat.cardBackSku,
          stack: 0,
          roundContrib: 0,
          handContrib: 0,
          afkStrikes: 0,
        ),
        handCleared: true,
      ),
    );
    expect(s.view.phase, TablePhases.waitingForPlayers);
    expect(s.view.limit, isNull);
    expect(s.view.pots, isEmpty);
    expect(s.view.turn, isNull);
    for (final x in s.seats.where((x) => x.status != SeatStatus.empty)) {
      expect(x.cards, isEmpty, reason: 'assento ${x.seat}');
      expect(x.handContrib, 0);
      expect(x.roundContrib, 0);
    }
    expect(s.seat(button)!.status, SeatStatus.sittingOut);
  });

  test('HandEnded preenche o ending; HandStarted e o fim da mão limpam', () {
    final ended =
        apply(base, const HandEndedPayload(nextHandAt: 9000, payoutAt: 7000));
    expect(
      ended.view.ending,
      const HandEndingDto(payoutAt: 7000, nextHandAt: 9000),
    );
    expect(ended.nextHandAt, 9000);

    final started = apply(
      ended,
      const HandStartedPayload(
        handNumber: 2,
        buttonSeat: 0,
        firstToActSeat: 1,
        ante: 10,
        participants: <int>[0, 1, 2, 3],
        deckCount: 35,
      ),
    );
    expect(started.view.ending, isNull);
    expect(started.nextHandAt, isNull);

    final cleared = apply(
      ended,
      SeatChangedPayload(seat: ended.seat(0)!, handCleared: true),
    );
    expect(cleared.view.ending, isNull);
  });

  test('HandEnded sem payoutAt (servidor antigo): sem ending', () {
    final s = apply(base, const HandEndedPayload(nextHandAt: 9000));
    expect(s.view.ending, isNull);
    expect(s.nextHandAt, 9000);
  });

  test('enterPayout só mexe na fase Showdown com ending', () {
    expect(identical(enterPayout(base), base), isTrue);
    final showdown = base.copyWith(
      view: base.view.copyWith(phase: TablePhases.showdown),
    );
    expect(identical(enterPayout(showdown), showdown), isTrue);
    final ended = apply(
      showdown,
      const HandEndedPayload(nextHandAt: 9000, payoutAt: 7000),
    );
    expect(enterPayout(ended).view.phase, TablePhases.payout);
  });

  // App novo com servidor antigo: as mesmas fixtures sem nenhum campo novo.
  for (final file in fixtureFiles()) {
    final name = file.uri.pathSegments.last;
    test('$name sem os campos novos ainda chega ao snapshot final', () {
      TableState? state;
      for (final line in fixtureLines(file)) {
        final frame = line['frame'] as Map<String, dynamic>;
        final old = _withoutNewFields(frame) as Map<String, dynamic>;
        if (line['kind'] == 'ack:Resync') {
          final server = ResyncAck.fromJson(old).payload!;
          if (state!.stateVersion != server.stateVersion) continue;
          final choice =
              (server.payload as TableSnapshotPayload).reveal?.yourChoice?.slot;
          final mine =
              choice == null ? state : recordRevealChoice(state, choice);
          expect(mine.toSnapshotEnvelope(), server, reason: name);
          continue;
        }
        final env = EventEnvelope.fromJson(old);
        if (env.stateVersion == 0) continue;
        state = reduceTable(state, env);
      }
      expect(state, isNotNull);
    });
  }
}

/// Tira do fio tudo que a D-228 e a D-231 acrescentaram.
Object? _withoutNewFields(Object? node, [String? parent]) {
  if (node is List<dynamic>) {
    return <Object?>[for (final x in node) _withoutNewFields(x, parent)];
  }
  if (node is! Map<String, dynamic>) return node;
  final out = <String, dynamic>{
    for (final e in node.entries)
      e.key: _withoutNewFields(e.value, e.key),
  };
  for (final k in <String>['handCleared', 'payoutAt', 'ending']) {
    out.remove(k);
  }
  out
    ..remove('halfPotTo')
    ..remove('potTo');
  if (parent == 'posted') {
    out
      ..remove('stack')
      ..remove('handContrib')
      ..remove('status');
  }
  if (out['type'] == 'BetPlaced') {
    (out['payload'] as Map<String, dynamic>)
      ..remove('handContrib')
      ..remove('status');
  }
  if (out['type'] == 'BettingRoundEnded') {
    (out['payload'] as Map<String, dynamic>).remove('seats');
  }
  return out;
}
