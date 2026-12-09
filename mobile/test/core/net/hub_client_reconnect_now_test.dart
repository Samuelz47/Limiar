import 'dart:async';

import 'package:fake_async/fake_async.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/hub_fakes.dart';

void main() {
  late FakeTransport transport;
  late int local;
  late ServerClock clock;
  late HubClient hub;

  setUp(() {
    transport = FakeTransport();
    local = 1796320790000;
    clock = ServerClock(localNow: () => local);
    hub = HubClient(transport: transport, clock: clock);
    transport.autoReply['SyncClock'] = (_) => <String, dynamic>{
          'ok': true,
          'commandId': '00000000-0000-0000-0000-000000000000',
          'payload': <String, dynamic>{'serverTime': local + 7000},
          'error': null,
        };
  });

  group('reconnectNow (M3-T12)', () {
    test('em backoff: tenta já e zera o backoff', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        transport.failNextConnects = 2;
        transport.drop(); // 1ª tentativa (0 s) falha; a próxima espera 1 s
        async.elapse(const Duration(milliseconds: 1));
        expect(hub.status, HubStatus.reconnecting);
        expect(transport.connectCalls, 2);

        unawaited(
          hub.reconnectNow(),
        ); // não espera o 1 s; falha de novo (2ª falha)
        async.flushMicrotasks();
        expect(transport.connectCalls, 3);
        async.elapse(Duration.zero); // backoff voltou ao 0
        expect(transport.connectCalls, 4);
        expect(hub.status, HubStatus.connected);
      });
    });

    test('conectado: derruba o socket suspeito e abre outro', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        final statuses = <HubStatus>[];
        hub.statusChanges.listen(statuses.add);
        transport.onConnectFrames.add(snapshotFrame(20));
        final events = <int>[];
        hub.events.listen((e) => events.add(e.stateVersion));

        unawaited(hub.reconnectNow());
        async.flushMicrotasks();
        expect(transport.connectCalls, 2);
        expect(transport.disconnectCalls, greaterThanOrEqualTo(1));
        expect(statuses, <HubStatus>[
          HubStatus.reconnecting,
          HubStatus.connected,
        ]);
        expect(events, <int>[20], reason: 'snapshot da conexão nova');
      });
    });

    test('a conexão velha não derruba a nova ao fechar tarde', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        unawaited(hub.reconnectNow());
        async.flushMicrotasks();
        expect(hub.status, HubStatus.connected);
        expect(transport.connectCalls, 2);
        async.elapse(const Duration(minutes: 1));
        expect(transport.connectCalls, 2);
      });
    });

    test('idle, closed e connecting: não faz nada', () {
      fakeAsync((async) {
        unawaited(hub.reconnectNow());
        async.flushMicrotasks();
        expect(transport.connectCalls, 0);

        unawaited(hub.start());
        async.flushMicrotasks();
        transport.push(noticeFrame('SessionReplaced'));
        async.flushMicrotasks();
        expect(hub.status, HubStatus.closed);
        unawaited(hub.reconnectNow());
        async.flushMicrotasks();
        expect(transport.connectCalls, 1);
      });
    });
  });

  group('refreshClock (M3-T12)', () {
    test('uma rajada de $kClockSamples SyncClock que renova o offset', () {
      fakeAsync((async) {
        unawaited(hub.start());
        async.flushMicrotasks();
        expect(clock.offsetMs, 7000);

        transport.autoReply['SyncClock'] = (_) => <String, dynamic>{
              'ok': true,
              'commandId': '00000000-0000-0000-0000-000000000000',
              'payload': <String, dynamic>{'serverTime': local + 12000},
              'error': null,
            };
        final before = transport.calls('SyncClock').length;
        unawaited(hub.refreshClock());
        async.flushMicrotasks();
        expect(transport.calls('SyncClock').length - before, kClockSamples);
        expect(clock.offsetMs, 12000, reason: 'as velhas saem da mediana');
      });
    });

    test('sem conexão: engole o erro', () {
      fakeAsync((async) {
        var done = false;
        unawaited(hub.refreshClock().then((_) => done = true));
        async.flushMicrotasks();
        expect(done, isTrue);
      });
    });
  });
}
