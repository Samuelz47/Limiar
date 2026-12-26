import 'dart:async';

import 'package:fake_async/fake_async.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/hub_fakes.dart';

Future<void> settle() async {
  for (var i = 0; i < 10; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}

void main() {
  late FakeTransport transport;
  late int local;
  late ServerClock clock;
  late HubClient hub;
  late List<EventEnvelope> applied;
  late List<EventEnvelope> notices;

  List<int> versions() => applied.map((e) => e.stateVersion).toList();

  HubClient build({int clockSamples = 0}) {
    final c = HubClient(
      transport: transport,
      clock: clock,
      clockSamplesOnConnect: clockSamples,
    );
    c.events.listen(applied.add);
    c.notices.listen(notices.add);
    return c;
  }

  setUp(() {
    transport = FakeTransport();
    local = 1796320790000;
    clock = ServerClock(localNow: () => local);
    applied = <EventEnvelope>[];
    notices = <EventEnvelope>[];
    hub = build();
  });

  tearDown(() => hub.dispose());

  group('MOB-01 ordem dos eventos', () {
    setUp(() async {
      await hub.start();
      transport.push(snapshotFrame(10));
    });

    test('v == last+1 aplica, na ordem', () {
      transport
        ..push(eventFrame(11))
        ..push(eventFrame(12))
        ..push(eventFrame(13));
      expect(versions(), <int>[10, 11, 12, 13]);
      expect(hub.lastStateVersion, 13);
      expect(transport.calls('Resync'), isEmpty);
    });

    test('v ≤ last é ignorado (repetido ou velho)', () {
      transport
        ..push(eventFrame(11))
        ..push(eventFrame(11))
        ..push(eventFrame(9))
        ..push(eventFrame(10))
        ..push(eventFrame(12));
      expect(versions(), <int>[10, 11, 12]);
      expect(transport.calls('Resync'), isEmpty);
    });

    test('gap chama Resync uma vez e o snapshot repõe a base', () async {
      transport
        ..push(eventFrame(11))
        ..push(eventFrame(13)) // falta o 12
        ..push(eventFrame(14))
        ..push(eventFrame(15));
      expect(versions(), <int>[10, 11]);
      final resyncs = transport.calls('Resync');
      expect(
        resyncs,
        hasLength(1),
        reason: 'um Resync por buraco, não um por evento',
      );
      expect(resyncs.single.argument, <String, dynamic>{'tableId': 'tbl_a'});

      // o snapshot chega na versão 14: o 13 e o 14 já estão nele; o 15 vem do buffer
      resyncs.single.result.complete(resyncAckFrame(snapshotFrame(14)));
      await settle();
      expect(versions(), <int>[10, 11, 14, 15]);
      expect(applied[2].payload, isA<TableSnapshotPayload>());
      expect(hub.lastStateVersion, 15);

      transport.push(eventFrame(16));
      expect(versions().last, 16);
    });

    test('evento que chega antes do ack do Resync não é perdido', () async {
      transport.push(eventFrame(12)); // gap: falta o 11
      final resync = transport.calls('Resync').single;
      transport
        ..push(eventFrame(13))
        ..push(eventFrame(14));
      resync.result.complete(resyncAckFrame(snapshotFrame(12)));
      await settle();
      expect(versions(), <int>[10, 12, 13, 14]);
    });

    test('snapshot mais velho que o estado aplicado é ignorado', () {
      transport
        ..push(eventFrame(11))
        ..push(eventFrame(12))
        ..push(snapshotFrame(11));
      expect(versions(), <int>[10, 11, 12]);
    });

    test(
      'se ainda houver buraco depois do snapshot, pede outro Resync',
      () async {
        transport
          ..push(eventFrame(12)) // falta o 11
          ..push(eventFrame(20)); // e também do 13 ao 19
        final first = transport.calls('Resync').single;
        first.result.complete(resyncAckFrame(snapshotFrame(12)));
        await settle();
        expect(versions(), <int>[10, 12]);
        expect(transport.calls('Resync'), hasLength(2));
        transport
            .calls('Resync')[1]
            .result
            .complete(resyncAckFrame(snapshotFrame(20)));
        await settle();
        expect(versions(), <int>[10, 12, 20]);
      },
    );

    test('Resync com NOT_SEATED esquece a mesa', () async {
      transport.push(eventFrame(12));
      transport.calls('Resync').single.result.complete(<String, dynamic>{
        'ok': false,
        'commandId': '00000000-0000-0000-0000-000000000000',
        'payload': null,
        'error': <String, dynamic>{'code': 'NOT_SEATED', 'message': 'x'},
      });
      await settle();
      expect(hub.tableId, isNull);
      expect(hub.lastStateVersion, isNull);
    });

    test('payload fora do contrato não é aplicado e chama Resync', () {
      final bad = eventFrame(11)
        ..['payload'] = <String, dynamic>{'seat': 'três'};
      transport.push(bad);
      expect(versions(), <int>[10]);
      expect(transport.calls('Resync'), hasLength(1));
    });

    test('evento de outra mesa sem snapshot pede Resync dessa mesa', () {
      transport.push(eventFrame(3, tableId: 'tbl_b'));
      expect(versions(), <int>[10]);
      expect(transport.calls('Resync').single.argument['tableId'], 'tbl_b');
    });

    test('snapshot de outra mesa troca a base', () {
      transport
        ..push(snapshotFrame(2, tableId: 'tbl_b'))
        ..push(eventFrame(3, tableId: 'tbl_b'));
      expect(hub.tableId, 'tbl_b');
      expect(versions(), <int>[10, 2, 3]);
    });

    test('serverTime dos eventos alimenta o ServerClock', () {
      transport.push(eventFrame(11, serverTime: local + 2500));
      expect(clock.offsetMs, isNonZero);
    });
  });

  group('eventos de conexão (stateVersion 0)', () {
    setUp(() async {
      await hub.start();
      transport.push(snapshotFrame(10));
    });

    test('ServerNotice vai para notices e não mexe na ordem', () {
      transport.push(
        noticeFrame(
          'ServerNotice',
          payload: <String, dynamic>{'code': 'DRAINING', 'message': 'm'},
        ),
      );
      transport.push(eventFrame(11));
      expect(notices.single.payload, isA<ServerNoticePayload>());
      expect(versions(), <int>[10, 11]);
      expect(hub.status, HubStatus.connected);
    });

    test('SessionReplaced fecha e não reconecta', () {
      fakeAsync((async) {
        transport.push(noticeFrame('SessionReplaced'));
        async.flushMicrotasks();
        expect(hub.status, HubStatus.closed);
        expect(hub.closeReason, HubCloseReason.sessionReplaced);
        expect(transport.connected, isFalse);
        final before = transport.connectCalls;
        async.elapse(const Duration(minutes: 2));
        expect(transport.connectCalls, before);
      });
    });

    test('ClientOutdated no connect fecha com o motivo', () async {
      await hub.stop();
      transport.onConnectFrames.add(noticeFrame('ClientOutdated'));
      await hub.start();
      await settle();
      expect(hub.status, HubStatus.closed);
      expect(hub.closeReason, HubCloseReason.clientOutdated);
    });
  });

  group('reconexão com backoff [0, 1, 2, 5, 10] s e depois a cada 10 s', () {
    test('reconnectDelay segue o contrato', () {
      expect(
        <int>[for (var i = 0; i < 8; i++) reconnectDelay(i).inSeconds],
        <int>[0, 1, 2, 5, 10, 10, 10, 10],
      );
    });

    test('sem rede: start em 0 s e novas tentativas depois de 0, 1, 2, 5, 10, 10 s', () {
      fakeAsync((async) {
        transport.failNextConnects = 1000;
        final times = <int>[];
        transport.onConnectAttempt = () => times.add(async.elapsed.inSeconds);
        unawaited(hub.start());
        async.elapse(const Duration(seconds: 30));
        expect(times, <int>[0, 0, 1, 3, 8, 18, 28]);
        expect(hub.status, HubStatus.reconnecting);
      });
    });

    test('queda reconecta na hora, recebe o snapshot e zera o backoff', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        transport.push(snapshotFrame(10));
        expect(hub.status, HubStatus.connected);

        transport.onConnectFrames.add(
          snapshotFrame(15),
        ); // OnConnectedAsync manda o snapshot
        transport.drop();
        expect(hub.status, HubStatus.reconnecting);
        async.flushTimers();
        expect(hub.status, HubStatus.connected);
        expect(transport.connectCalls, 2);
        expect(versions(), <int>[10, 15]);

        // depois de conectar, a próxima queda volta a esperar 0 s
        transport.drop();
        async.elapse(Duration.zero);
        expect(transport.connectCalls, 3);
      });
    });

    test('stop() não reconecta', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        unawaited(hub.stop());
        async.flushMicrotasks();
        expect(hub.status, HubStatus.idle);
        async.elapse(const Duration(minutes: 1));
        expect(transport.connectCalls, 1);
      });
    });
  });

  group('SyncClock ao conectar (MOB-02)', () {
    test('5 amostras por ida e volta ao conectar', () async {
      await hub.dispose();
      hub = build(clockSamples: kClockSamples);
      transport.autoReply['SyncClock'] = (arg) {
        expect(arg.keys, <String>['clientTime']);
        return <String, dynamic>{
          'ok': true,
          'commandId': '00000000-0000-0000-0000-000000000000',
          'payload': <String, dynamic>{'serverTime': local + 7000},
          'error': null,
        };
      };
      await hub.start();
      await settle();
      expect(transport.calls('SyncClock'), hasLength(kClockSamples));
      expect(clock.sampleCount, kClockSamples);
      expect(clock.offsetMs, 7000);
      expect(clock.remaining(local + 7000 + 3000), const Duration(seconds: 3));
    });
  });

  group('comandos', () {
    test(
      'PlaceBet vai com o JSON do contrato e devolve o CommandAck',
      () async {
        await hub.start();
        final id = newCommandId();
        final future = hub.placeBet(
          PlaceBetCommand(
            commandId: id,
            tableId: 'tbl_a',
            handId: '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f',
            turnId: 57,
            action: BetAction.raise,
            amount: 120,
          ),
        );
        final inv = transport.calls('PlaceBet').single;
        expect(inv.argument['commandId'], id);
        expect(inv.argument['action'], 'raise');
        inv.result.complete(<String, dynamic>{
          'ok': false,
          'commandId': id,
          'error': <String, dynamic>{'code': 'STALE_TURN', 'message': 'x'},
        });
        final ack = await future;
        expect(ack.ok, isFalse);
        expect(ack.error?.code, ErrorCodes.staleTurn);
      },
    );

    test('erro de invocação vira HubInvokeException', () async {
      await hub.start();
      final future = hub.leaveTable(
        LeaveTableCommand(commandId: newCommandId(), tableId: 'tbl_a'),
      );
      transport
          .calls('LeaveTable')
          .single
          .result
          .completeError(StateError('inválido'));
      await expectLater(future, throwsA(isA<HubInvokeException>()));
    });

    test('newCommandId é UUID v4', () {
      final re = RegExp(
        r'^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$',
      );
      final ids = <String>{for (var i = 0; i < 200; i++) newCommandId()};
      expect(ids, hasLength(200));
      expect(ids.every(re.hasMatch), isTrue);
    });
  });

  group('MOB-01 com o fio real (fixtures M2-T11)', () {
    final files = fixtureFiles();

    test('as 20 fixtures existem', () => expect(files, hasLength(20)));

    for (final file in files) {
      final name = file.uri.pathSegments.last;
      test('$name: aplica tudo em ordem, sem Resync', () async {
        final lines = fixtureLines(file);
        // agrupa por conexão (u<i>-c<n>): cada uma é uma conexão nova do mesmo cliente
        final byConnection = <String, List<Map<String, dynamic>>>{};
        for (final l in lines) {
          if (l['kind'] == 'event') {
            byConnection
                .putIfAbsent(l['to'] as String, () => <Map<String, dynamic>>[])
                .add(l['frame'] as Map<String, dynamic>);
          }
        }
        for (final entry in byConnection.entries) {
          final frames = entry.value;
          transport.onConnectFrames
            ..clear()
            ..add(
              frames.first,
            ); // o 1º frame de cada conexão é o snapshot automático
          if (hub.status == HubStatus.closed) {
            await hub.dispose();
            hub = build();
          }
          await hub.start();
          for (final f in frames.skip(1)) {
            if (transport.connected) transport.push(f);
          }
        }
        expect(transport.calls('Resync'), isEmpty, reason: name);
        // cada versão de mesa entregue uma vez, crescente; o snapshot da reconexão pode repetir a última
        final tableVersions = versions();
        for (var i = 1; i < tableVersions.length; i++) {
          final prev = tableVersions[i - 1];
          final cur = tableVersions[i];
          final isSnapshot = applied[i].payload is TableSnapshotPayload;
          expect(
            isSnapshot ? cur >= prev : cur == prev + 1,
            isTrue,
            reason: '$name: $prev → $cur',
          );
        }
        final expected = lines
            .where((l) => l['kind'] == 'event')
            .map(
              (l) =>
                  (l['frame'] as Map<String, dynamic>)['stateVersion'] as int,
            )
            .where((v) => v > 0)
            .length;
        expect(applied, hasLength(expected), reason: name);
      });
    }

    test('20-reconexao: frame perdido → Resync → estado final igual ao do servidor', () async {
      final lines = fixtureLines(
        fixtureFiles().singleWhere(
          (f) => f.path.endsWith('20-reconexao-compras-resync.jsonl'),
        ),
      );
      final c1 = lines
          .where((l) => l['to'] == 'u0-c1' && l['kind'] == 'event')
          .map((l) => l['frame'] as Map<String, dynamic>)
          .where((f) => f['stateVersion'] != 0)
          .toList();
      final finalAck = lines.last['frame'] as Map<String, dynamic>;
      final finalVersion =
          (finalAck['payload'] as Map<String, dynamic>)['stateVersion'] as int;

      transport.onConnectFrames.add(c1.first);
      await hub.start();
      // perde o 10º frame da conexão
      for (final f in c1.skip(1)) {
        if (f['stateVersion'] != 10) transport.push(f);
      }
      final resync = transport.calls('Resync').single;
      expect(resync.argument['tableId'], 'tf1xture00001');
      expect(versions(), List<int>.generate(9, (i) => i + 1));
      resync.result.complete(finalAck);
      await settle();
      expect(hub.lastStateVersion, finalVersion);
      expect(
        applied.last.payload,
        ResyncAck.fromJson(finalAck).payload!.payload,
      );
    });
  });
}
