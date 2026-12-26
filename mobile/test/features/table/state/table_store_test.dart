import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';

import '../../../support/hub_fakes.dart';

Future<void> settle() async {
  for (var i = 0; i < 10; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}

List<EventEnvelope> fixtureEnvelopes(String suffix) =>
    fixtureLines(fixtureFiles().singleWhere((f) => f.path.endsWith(suffix)))
        .where((l) => l['kind'] == 'event')
        .map((l) => EventEnvelope.fromJson(l['frame'] as Map<String, dynamic>))
        .where((e) => e.stateVersion > 0)
        .toList();

EventEnvelope finalSnapshot(String suffix) => ResyncAck.fromJson(
  fixtureLines(fixtureFiles().singleWhere((f) => f.path.endsWith(suffix)))
          .last['frame']
      as Map<String, dynamic>,
).payload!;

void main() {
  group('com o HubClient (fio real das fixtures)', () {
    late FakeTransport transport;
    late HubClient hub;
    late ProviderContainer container;

    HubClient buildHub() => HubClient(
      transport: transport,
      clock: ServerClock(localNow: () => 1796320790000),
      clockSamplesOnConnect: 0,
    );

    ProviderContainer buildContainer() {
      final c = ProviderContainer(
        overrides: [
          tableEventsProvider.overrideWithValue(hub.events),
          serverClockProvider.overrideWithValue(hub.clock),
        ],
      );
      c.listen(tableStoreProvider, (_, __) {});
      return c;
    }

    setUp(() {
      transport = FakeTransport();
      hub = buildHub();
      container = buildContainer();
    });

    tearDown(() async {
      container.dispose();
      await hub.dispose();
    });

    for (final file in fixtureFiles()) {
      final name = file.uri.pathSegments.last;
      test('$name: hub → store chega ao snapshot final', () async {
        final lines = fixtureLines(file);
        final byConnection = <String, List<Map<String, dynamic>>>{};
        for (final l in lines) {
          if (l['kind'] == 'event') {
            byConnection
                .putIfAbsent(l['to'] as String, () => <Map<String, dynamic>>[])
                .add(l['frame'] as Map<String, dynamic>);
          }
        }
        for (final frames in byConnection.values) {
          transport.onConnectFrames
            ..clear()
            ..add(frames.first);
          if (hub.status == HubStatus.closed) {
            // SessionReplaced: o app abre um cliente novo e liga o store a ele.
            container.dispose();
            await hub.dispose();
            hub = buildHub();
            container = buildContainer();
          }
          await hub.start();
          for (final f in frames.skip(1)) {
            if (transport.connected) transport.push(f);
          }
        }
        final expected = ResyncAck.fromJson(
          lines.last['frame'] as Map<String, dynamic>,
        ).payload!;
        final state = container.read(tableStoreProvider)!;
        // depois de uma reconexão o store novo só conhece o snapshot da conexão nova
        expect(state.toSnapshotEnvelope(), expected, reason: name);
      });
    }

    test(
      '20: frame perdido → Resync → o snapshot do ack repõe o estado',
      () async {
        final frames =
            fixtureLines(
                  fixtureFiles().singleWhere(
                    (f) => f.path.endsWith('20-reconexao-compras-resync.jsonl'),
                  ),
                )
                .where((l) => l['to'] == 'u0-c1' && l['kind'] == 'event')
                .map((l) => l['frame'] as Map<String, dynamic>)
                .where((f) => f['stateVersion'] != 0)
                .toList();
        transport.onConnectFrames.add(frames.first);
        await hub.start();
        for (final f in frames.skip(1)) {
          if (f['stateVersion'] != 10) transport.push(f);
        }
        // parou no 9: o 11 em diante espera o Resync
        expect(container.read(tableStoreProvider)!.stateVersion, 9);
        final finalAck =
            fixtureLines(
                  fixtureFiles().singleWhere(
                    (f) => f.path.endsWith('20-reconexao-compras-resync.jsonl'),
                  ),
                ).last['frame']
                as Map<String, dynamic>;
        transport.calls('Resync').single.result.complete(finalAck);
        await settle();
        expect(
          container.read(tableStoreProvider)!.toSnapshotEnvelope(),
          ResyncAck.fromJson(finalAck).payload,
        );
      },
    );
  });

  group('store', () {
    late StreamController<EventEnvelope> events;
    late ProviderContainer container;

    setUp(() {
      events = StreamController<EventEnvelope>.broadcast(sync: true);
      container = ProviderContainer(
        overrides: [
          tableEventsProvider.overrideWithValue(events.stream),
          serverClockProvider.overrideWithValue(
            ServerClock(localNow: () => 1796320800000),
          ),
        ],
      );
      container.listen(tableStoreProvider, (_, __) {});
    });

    tearDown(() async {
      container.dispose();
      await events.close();
    });

    TableState? read() => container.read(tableStoreProvider);

    test('sem snapshot não há estado; evento solto é ignorado', () {
      final evs = fixtureEnvelopes('05-raise.jsonl');
      events.add(evs[1]);
      expect(read(), isNull);
      events.add(evs[0]);
      expect(read()!.stateVersion, evs[0].stateVersion);
    });

    test('TableSnapshot substitui o estado inteiro', () {
      final evs = fixtureEnvelopes('05-raise.jsonl');
      for (final e in evs.take(20)) {
        events.add(e);
      }
      expect(read()!.stateVersion, 20);
      final last = finalSnapshot('05-raise.jsonl');
      events.add(last);
      expect(read()!.toSnapshotEnvelope(), last);
      expect(read()!.showdown, isNull); // o snapshot não carrega o showdown
    });

    test('evento de outra mesa não mexe no estado', () {
      final evs = fixtureEnvelopes('05-raise.jsonl');
      events.add(evs[0]);
      final before = read();
      final other = EventEnvelope.fromJson(<String, dynamic>{
        ...evs[1].toJson(),
        'tableId': 'outra',
      });
      events.add(other);
      expect(read(), same(before));
    });

    test('seatProvider só notifica o assento que mudou', () async {
      final evs = fixtureEnvelopes('05-raise.jsonl');
      // até o TurnStarted do assento 3 (v17)
      for (final e in evs.takeWhile((e) => e.stateVersion <= 17)) {
        events.add(e);
      }
      final changes = <int, int>{for (var i = 0; i < 6; i++) i: 0};
      for (var i = 0; i < 6; i++) {
        container.listen(
          seatProvider(i),
          (_, __) => changes[i] = changes[i]! + 1,
        );
      }
      var turns = 0;
      container.listen(seatTurnProvider(3), (_, __) => turns++);

      // v18: BetPlaced (raise) do assento 3
      final raise = evs.singleWhere((e) => e.stateVersion == 18);
      expect(raise.payload, isA<BetPlacedPayload>());
      events.add(raise);
      await container.pump(); // o Riverpod reconstrói os dependentes em lote

      expect(changes, <int, int>{0: 0, 1: 0, 2: 0, 3: 1, 4: 0, 5: 0});
      expect(turns, 1); // o turno do 3 fechou
      final seat3 = container.read(seatProvider(3))!;
      expect(seat3.stack, 570);
      expect(seat3.roundContrib, 20);
      expect(container.read(currentBetProvider), 20);
      expect(container.read(potTotalProvider), 70);
    });

    test('yourLegalProvider: só na própria vez, como o servidor mandou', () {
      final evs = fixtureEnvelopes('05-raise.jsonl');
      for (final e in evs.takeWhile((e) => e.stateVersion <= 17)) {
        events.add(e);
      }
      expect(container.read(turnProvider)!.seat, 3);
      expect(container.read(yourLegalProvider), isNull);
      for (final e in evs.where(
        (e) => e.stateVersion == 18 || e.stateVersion == 19,
      )) {
        events.add(e);
      }
      final legal = container.read(yourLegalProvider);
      expect(legal, isA<BettingLegalDto>());
      expect((legal! as BettingLegalDto).callAmount, 20);
      expect(container.read(phaseProvider), (phase: 'Betting', step: null));
    });

    test('janela de revelação: PlayerReady e a própria escolha', () {
      final evs = fixtureEnvelopes('19-reconexao-janela-revelacao.jsonl');
      events
        ..add(evs[0])
        ..add(evs[1]);
      expect(container.read(revealProvider)!.readySeats, <int>[2]);
      expect(container.read(revealProvider)!.yourChoice!.slot, isNull);
      container.read(tableStoreProvider.notifier).recordRevealChoice(0);
      expect(container.read(revealProvider)!.yourChoice!.slot, 0);
    });

    test('12: RebuyOffer fica até o assento sair de sittingOut', () {
      for (final e in fixtureEnvelopes('12-allin-recompra.jsonl')) {
        events.add(e);
      }
      final offer = container.read(rebuyOfferProvider);
      expect(offer, isNotNull);
      expect(offer!.min, 200);
      // Resync com o assento ainda sittingOut: a oferta não está no snapshot, mas continua valendo
      events.add(finalSnapshot('12-allin-recompra.jsonl'));
      expect(container.read(rebuyOfferProvider), offer);

      final you = read()!.you!;
      events.add(
        EventEnvelope(
          type: 'SeatChanged',
          tableId: read()!.tableId,
          handId: null,
          stateVersion: read()!.stateVersion + 1,
          serverTime: read()!.serverTime,
          payload: SeatChangedPayload(
            seat: SeatDto(
              seat: you.seat,
              status: SeatStatus.active,
              playerId: you.playerId,
              displayName: you.displayName,
              avatarSku: you.avatarSku,
              cardBackSku: you.cardBackSku,
              stack: 400,
              roundContrib: 0,
              handContrib: 0,
              afkStrikes: 0,
            ),
          ),
        ),
      );
      expect(container.read(rebuyOfferProvider), isNull);
      final seat = container.read(seatProvider(you.seat))!;
      expect(seat.stack, 400);
      expect(seat.isYou, isTrue);
      expect(seat.cards, isEmpty);
    });

    test('showdown e prêmios ficam disponíveis como o servidor mandou', () {
      for (final e in fixtureEnvelopes('14-empate-divide-pote.jsonl')) {
        events.add(e);
      }
      final showdown = container.read(showdownProvider)!;
      final awards = container.read(awardsProvider)!;
      expect(showdown.hands, isNotEmpty);
      expect(awards.pots.single.winners, hasLength(2));
      expect(read()!.nextHandAt, isNotNull);
    });

    test('clear esquece a mesa', () {
      events.add(fixtureEnvelopes('05-raise.jsonl').first);
      container.read(tableStoreProvider.notifier).clear();
      expect(read(), isNull);
      expect(container.read(seatProvider(0)), isNull);
    });
  });

  group('reducer', () {
    test('cleanup sem HandStarted (handId some) volta a WaitingForPlayers', () {
      var s = reduceTable(null, fixtureEnvelopes('05-raise.jsonl').first);
      for (final e in fixtureEnvelopes('05-raise.jsonl').skip(1)) {
        s = reduceTable(s, e);
      }
      expect(s!.view.phase, 'Showdown');
      final seat1 = s.seat(1)!;
      final after = reduceTable(
        s,
        EventEnvelope(
          type: 'SeatChanged',
          tableId: s.tableId,
          handId: null,
          stateVersion: s.stateVersion + 1,
          serverTime: s.serverTime,
          payload: SeatChangedPayload(
            seat: SeatDto(
              seat: 1,
              status: SeatStatus.active,
              playerId: seat1.playerId,
              displayName: seat1.displayName,
              avatarSku: seat1.avatarSku,
              cardBackSku: seat1.cardBackSku,
              stack: seat1.stack,
              roundContrib: 0,
              handContrib: 0,
              afkStrikes: 0,
            ),
          ),
        ),
      )!;
      expect(after.handId, isNull);
      expect(after.view.phase, 'WaitingForPlayers');
      expect(after.view.handNumber, isNull);
      expect(after.view.limit, isNull);
      expect(after.view.pots, isEmpty);
      expect(after.view.deckCount, 0);
      expect(after.showdown, isNull);
      for (final seat in after.seats.where(
        (x) => x.status != SeatStatus.empty,
      )) {
        expect(seat.status, SeatStatus.active);
        expect(seat.cards, isEmpty);
      }
    });
  });
}
