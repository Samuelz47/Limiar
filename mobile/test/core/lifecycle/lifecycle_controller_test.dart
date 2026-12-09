import 'dart:async';

import 'package:fake_async/fake_async.dart';
import 'package:flutter/widgets.dart' show AppLifecycleState;
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/lifecycle/lifecycle_controller.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/hub_fakes.dart';

void main() {
  late FakeTransport transport;
  late HubClient hub;
  late LifecycleController lifecycle;
  late List<bool> banner;

  void build() {
    transport = FakeTransport();
    hub = HubClient(
      transport: transport,
      clock: ServerClock(localNow: () => 1796320790000),
      clockSamplesOnConnect: 0,
    );
    lifecycle = LifecycleController(hub: hub);
    banner = <bool>[];
    lifecycle.addListener(() => banner.add(lifecycle.showReconnecting));
  }

  void connectSeated(FakeAsync async) {
    unawaited(hub.start());
    async.flushMicrotasks();
    transport.push(snapshotFrame(10));
  }

  void dispose(FakeAsync async) {
    lifecycle.dispose();
    unawaited(hub.dispose());
    async.flushMicrotasks();
  }

  group('banner "reconectando"', () {
    test('no lobby: aparece com o hub reconectando e some ao conectar', () {
      fakeAsync((async) {
        build();
        unawaited(hub.start());
        async.flushMicrotasks();
        expect(lifecycle.showReconnecting, isFalse);

        transport.failNextConnects = 2;
        transport.drop();
        expect(lifecycle.showReconnecting, isTrue);
        expect(lifecycle.awaitingSnapshot, isFalse, reason: 'sem mesa');
        async.elapse(const Duration(seconds: 5));
        expect(hub.status, HubStatus.connected);
        expect(banner, <bool>[true, false]);
        dispose(async);
      });
    });

    test('sentado: fica até o snapshot, que o servidor manda ao conectar', () {
      fakeAsync((async) {
        build();
        connectSeated(async);
        transport.onConnectFrames.add(snapshotFrame(12));
        transport.drop();
        expect(lifecycle.showReconnecting, isTrue);
        expect(lifecycle.awaitingSnapshot, isTrue);

        async.flushTimers();
        expect(hub.lastStateVersion, 12);
        expect(lifecycle.showReconnecting, isFalse);
        expect(transport.calls('Resync'), isEmpty);
        expect(banner, <bool>[true, false]);
        dispose(async);
      });
    });

    test('sentado, snapshot não veio: pede Resync e some com o ack', () {
      fakeAsync((async) {
        build();
        connectSeated(async);
        transport.autoReply['Resync'] =
            (_) => resyncAckFrame(snapshotFrame(13));
        transport.drop();
        async.flushTimers();

        expect(transport.calls('Resync'), hasLength(1));
        expect(hub.lastStateVersion, 13);
        expect(lifecycle.showReconnecting, isFalse);
        dispose(async);
      });
    });

    test('Resync com NOT_SEATED (tirado da mesa offline): o banner some', () {
      fakeAsync((async) {
        build();
        connectSeated(async);
        transport.autoReply['Resync'] = (_) => <String, dynamic>{
              'ok': false,
              'commandId': '00000000-0000-0000-0000-000000000000',
              'payload': null,
              'error': <String, dynamic>{'code': 'NOT_SEATED', 'message': 'x'},
            };
        transport.drop();
        async.flushTimers();

        expect(transport.calls('Resync'), hasLength(1));
        expect(hub.tableId, isNull);
        expect(lifecycle.showReconnecting, isFalse);
        dispose(async);
      });
    });

    test('Resync falha logo depois de conectar: reconecta e tenta de novo', () {
      fakeAsync((async) {
        build();
        connectSeated(async);
        var calls = 0;
        transport.autoReply['Resync'] = (_) {
          if (++calls == 1) throw StateError('caiu');
          return resyncAckFrame(snapshotFrame(14));
        };
        transport.drop();
        async.flushTimers();

        expect(calls, 2);
        expect(transport.connectCalls, 3);
        expect(hub.lastStateVersion, 14);
        expect(lifecycle.showReconnecting, isFalse);
        dispose(async);
      });
    });

    test('SessionReplaced: para de esperar e não mostra o banner', () {
      fakeAsync((async) {
        build();
        connectSeated(async);
        transport.drop();
        expect(lifecycle.showReconnecting, isTrue);
        transport.onConnectFrames.add(noticeFrame('SessionReplaced'));
        async.flushTimers();
        expect(hub.status, HubStatus.closed);
        expect(lifecycle.showReconnecting, isFalse);
        dispose(async);
      });
    });
  });

  group('volta do background', () {
    test('no lobby usa SyncClock como sonda e não reconecta se responde', () {
      fakeAsync((async) {
        build();
        unawaited(hub.start());
        async.flushMicrotasks();
        transport.autoReply['SyncClock'] = (_) => <String, dynamic>{
              'ok': true,
              'commandId': '00000000-0000-0000-0000-000000000000',
              'payload': <String, dynamic>{'serverTime': 1796320800000},
              'error': null,
            };
        unawaited(lifecycle.onAppLifecycleState(AppLifecycleState.paused));
        unawaited(lifecycle.onAppLifecycleState(AppLifecycleState.resumed));
        async.flushMicrotasks();
        expect(transport.calls('SyncClock'), isNotEmpty);
        expect(transport.calls('Resync'), isEmpty);
        expect(transport.connectCalls, 1);
        dispose(async);
      });
    });

    test('hub parado (closed/idle): não faz nada', () {
      fakeAsync((async) {
        build();
        unawaited(lifecycle.onAppLifecycleState(AppLifecycleState.paused));
        unawaited(lifecycle.onAppLifecycleState(AppLifecycleState.resumed));
        async.flushMicrotasks();
        expect(transport.connectCalls, 0);
        dispose(async);
      });
    });
  });
}
