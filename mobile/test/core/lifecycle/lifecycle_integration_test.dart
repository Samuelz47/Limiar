import 'dart:async';

import 'package:fake_async/fake_async.dart';
import 'package:flutter/widgets.dart' show AppLifecycleState;
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/lifecycle/command_outbox.dart';
import 'package:limiar/core/lifecycle/lifecycle_controller.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/state/table_store.dart';

import '../../support/fake_game_server.dart';
import '../../support/hub_fakes.dart';

/// App inteiro contra um servidor falso, no tempo falso (`fakeAsync`): nenhum `sleep` real.
///
/// O relógio local do aparelho **para** durante o background ([sleepDevice]), como o monotônico
/// do Android em suspensão: é o que torna o timer errado se o cliente não renovar o relógio.
class Rig {
  Rig(this.async, {Duration probeTimeout = kResumeProbeTimeout}) {
    clock = ServerClock(localNow: local);
    transport = BlackholeTransport();
    server = FakeGameServer(
      transport: transport,
      serverNow: serverNow,
      deadline: s0 + 30000, // turno de 30 s aberto em t = 0
    )..install();
    hub = HubClient(transport: transport, clock: clock);
    container = ProviderContainer(
      overrides: [tableEventsProvider.overrideWithValue(hub.events)],
    )..listen(tableStoreProvider, (_, __) {});
    lifecycle = LifecycleController(hub: hub, probeTimeout: probeTimeout)
      ..addListener(() => banner.add(lifecycle.showReconnecting));
    outbox = CommandOutbox(hub: hub);
  }

  static const int s0 = 1796320800000; // servidor em t = 0
  static const int l0 =
      1796320790000; // aparelho em t = 0 (10 s atrás do servidor)

  final FakeAsync async;
  int slept = 0;
  late final ServerClock clock;
  late final BlackholeTransport transport;
  late final FakeGameServer server;
  late final HubClient hub;
  late final ProviderContainer container;
  late final LifecycleController lifecycle;
  late final CommandOutbox outbox;

  /// Cada mudança de visibilidade do banner, em ordem.
  final List<bool> banner = <bool>[];

  int local() => l0 + async.elapsed.inMilliseconds - slept;
  int serverNow() => s0 + async.elapsed.inMilliseconds;

  void sleepDevice(Duration d) => slept += d.inMilliseconds;

  void start() {
    unawaited(hub.start());
    async.flushMicrotasks();
  }

  void dispose() {
    container.dispose();
    lifecycle.dispose();
    unawaited(hub.dispose());
    async.flushMicrotasks();
  }

  TableStateView get table {
    final s = container.read(tableStoreProvider)!;
    return (version: s.stateVersion, deadline: s.view.turn!.deadline);
  }

  /// O que o timer mostraria agora: `deadline − serverNow` (nunca um contador local).
  Duration get remaining => clock.remaining(table.deadline);

  /// O que o servidor sabe: o prazo menos o tempo que passou de verdade.
  Duration get truth => Duration(milliseconds: server.deadline - serverNow());

  /// Chama o ciclo de vida e devolve se já terminou.
  bool Function() lifecycleEvent(AppLifecycleState s) {
    var done = false;
    unawaited(lifecycle.onAppLifecycleState(s).then((_) => done = true));
    async.flushMicrotasks();
    return () => done;
  }
}

typedef TableStateView = ({int version, int deadline});

PlaceBetCommand bet(String id) => PlaceBetCommand(
  commandId: id,
  tableId: 'tbl_a',
  handId: '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f',
  turnId: 63,
  action: BetAction.raise,
  amount: 120,
);

const String cmdId = 'e1c00000-0000-4000-8000-000000000001';

void main() {
  group('MOB-04 background durante o turno → volta → snapshot → timer correto', () {
    test('socket morto em silêncio: sonda falha, reconecta, snapshot e timer certos', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        expect(rig.hub.status, HubStatus.connected);
        expect(rig.table.version, 10);
        expect(rig.remaining, const Duration(seconds: 30));

        async.elapse(const Duration(seconds: 2));
        expect(rig.remaining, const Duration(seconds: 28));

        // Vai para o background no meio do turno; o socket morre sem aviso e o servidor segue.
        rig.lifecycleEvent(AppLifecycleState.paused);
        rig.transport.blackhole = true;
        rig.server.version = 12; // eventos que o app não viu
        async.elapse(const Duration(seconds: 8));
        rig.sleepDevice(const Duration(seconds: 8));
        expect(rig.truth, const Duration(seconds: 20));
        expect(
          rig.remaining,
          const Duration(seconds: 28),
          reason: 'relógio local parado: o timer ainda está velho',
        );

        // Volta. A sonda (Resync) não responde; passado o prazo, reconecta sem esperar backoff.
        final done = rig.lifecycleEvent(AppLifecycleState.resumed);
        async.elapse(kResumeProbeTimeout + const Duration(seconds: 1));
        expect(done(), isTrue);

        expect(rig.hub.status, HubStatus.connected);
        expect(rig.transport.connectCalls, 2);
        expect(rig.table.version, 12, reason: 'snapshot do servidor');
        expect(
          rig.table.deadline,
          Rig.s0 + 30000,
          reason: 'mesmo prazo do turno',
        );
        expect(
          rig.remaining,
          rig.truth,
          reason: 'timer = deadline − serverNow, com o relógio renovado',
        );
        expect(rig.banner, <bool>[true, false]);
        expect(rig.lifecycle.showReconnecting, isFalse);
        rig.dispose();
      });
    });

    test(
      'socket vivo: Resync traz o snapshot, relógio renovado, banner não pisca',
      () {
        fakeAsync((async) {
          final rig = Rig(async)..start();
          async.elapse(const Duration(seconds: 2));
          final syncsBefore = rig.transport.calls('SyncClock').length;

          rig.lifecycleEvent(AppLifecycleState.paused);
          rig.server.version = 12;
          async.elapse(const Duration(seconds: 8));
          rig.sleepDevice(const Duration(seconds: 8));
          expect(rig.remaining, isNot(rig.truth));

          final done = rig.lifecycleEvent(AppLifecycleState.resumed);
          async.flushMicrotasks();
          expect(done(), isTrue);

          expect(rig.transport.connectCalls, 1, reason: 'não reconectou à toa');
          expect(rig.transport.calls('Resync'), hasLength(1));
          expect(rig.table.version, 12);
          expect(rig.remaining, const Duration(seconds: 20));
          expect(rig.remaining, rig.truth);
          expect(
            rig.transport.calls('SyncClock').length - syncsBefore,
            kClockSamples,
          );
          expect(rig.banner, isEmpty);
          rig.dispose();
        });
      },
    );

    test('inactive → resumed (sem ir ao background) não pede nada', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        rig.lifecycleEvent(AppLifecycleState.inactive);
        rig.lifecycleEvent(AppLifecycleState.resumed);
        expect(rig.transport.calls('Resync'), isEmpty);
        expect(rig.transport.connectCalls, 1);
        rig.dispose();
      });
    });

    test('voltou durante a espera do backoff: tenta já, sem esperar', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        rig.lifecycleEvent(AppLifecycleState.paused);
        rig.server.networkDown();
        async.elapse(const Duration(seconds: 6)); // em backoff (próxima em 8 s)
        expect(rig.hub.status, HubStatus.reconnecting);
        rig.server.networkUp();
        expect(rig.lifecycle.showReconnecting, isTrue);

        rig.lifecycleEvent(AppLifecycleState.resumed);
        async.flushMicrotasks();
        expect(rig.hub.status, HubStatus.connected);
        expect(rig.lifecycle.showReconnecting, isFalse);
        rig.dispose();
      });
    });
  });

  group('MOB-05 sem rede por 20 s → reconecta → snapshot; sem ação duplicada', () {
    test('mesmo commandId reenviado, o servidor aplica uma vez só', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();

        // O jogador toca em Aumentar. O servidor aplica, mas a rede cai antes do ack.
        rig.server.dropBeforeNextAck = true;
        CommandAck? ack;
        unawaited(
          rig.outbox
              .send(cmdId, () => rig.hub.placeBet(bet(cmdId)))
              .then((a) => ack = a),
        );
        async.flushMicrotasks();
        async.elapse(Duration.zero);
        expect(rig.server.applied, <String, int>{cmdId: 11});
        expect(ack, isNull);
        expect(rig.outbox.pendingCount, 1);
        expect(rig.hub.status, HubStatus.reconnecting);
        expect(rig.lifecycle.showReconnecting, isTrue);

        // 20 s sem rede, com o backoff de [0, 1, 2, 5, 10] s.
        async.elapse(const Duration(seconds: 20));
        expect(rig.hub.status, HubStatus.reconnecting);
        expect(ack, isNull, reason: 'segue esperando a rede, sem reenviar');
        expect(rig.transport.calls('PlaceBet'), hasLength(1));
        expect(rig.lifecycle.showReconnecting, isTrue);

        // A rede volta; a próxima tentativa conecta e o snapshot repõe a mesa.
        rig.server.networkUp();
        async.elapse(const Duration(seconds: 10));
        expect(rig.hub.status, HubStatus.connected);
        expect(rig.table.version, 11, reason: 'snapshot da reconexão');
        expect(rig.lifecycle.showReconnecting, isFalse);

        final sent = rig.transport.calls('PlaceBet');
        expect(sent, hasLength(2));
        expect(sent.map((i) => i.argument['commandId']), <String>[
          cmdId,
          cmdId,
        ], reason: 'o reenvio usa o mesmo commandId');
        expect(
          rig.server.applied,
          hasLength(1),
          reason: 'efeito aplicado 1 vez',
        );
        expect(ack!.ok, isTrue);
        expect(ack!.commandId, cmdId);
        expect(ack!.stateVersion, 11, reason: 'mesmo ack da 1ª aplicação');
        expect(rig.outbox.pendingCount, 0);
        expect(rig.banner, <bool>[true, false]);
        rig.dispose();
      });
    });

    test('evento fora de ordem depois de reconectar → Resync converge', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        rig.server.networkDown();
        async.elapse(const Duration(seconds: 20));
        rig.server
          ..networkUp()
          ..version = 11;
        async.elapse(const Duration(seconds: 10));
        expect(rig.hub.status, HubStatus.connected);
        expect(rig.table.version, 11);
        expect(
          rig.transport.calls('Resync'),
          isEmpty,
          reason: 'o snapshot da conexão basta',
        );

        // O servidor andou 3 versões; só a última chega (as outras se perderam).
        rig.server.version = 14;
        rig.transport.push(eventFrame(14));
        async.flushMicrotasks();
        expect(rig.transport.calls('Resync'), hasLength(1));
        expect(rig.table.version, 14);
        rig.dispose();
      });
    });

    test(
      'sem resposta com a conexão "de pé": reconecta e reenvia o mesmo id',
      () {
        fakeAsync((async) {
          final rig = Rig(async)..start();
          rig.transport.blackhole = true; // o ack nunca vem
          CommandAck? ack;
          unawaited(
            rig.outbox
                .send(cmdId, () => rig.hub.placeBet(bet(cmdId)))
                .then((a) => ack = a),
          );
          async.flushMicrotasks();
          expect(rig.transport.calls('PlaceBet'), hasLength(1));

          async.elapse(kInvokeTimeout + const Duration(seconds: 1));
          expect(rig.transport.connectCalls, 2);
          expect(rig.transport.calls('PlaceBet'), hasLength(2));
          expect(
            rig.transport.calls('PlaceBet').map((i) => i.argument['commandId']),
            <String>[cmdId, cmdId],
          );
          expect(ack!.ok, isTrue);
          expect(rig.server.applied, hasLength(1));
          rig.dispose();
        });
      },
    );

    test('passada a janela de 60 s o servidor esqueceu o id: desiste', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        rig.server.networkDown();
        Object? error;
        unawaited(
          rig.outbox
              .send(cmdId, () => rig.hub.placeBet(bet(cmdId)))
              .then<void>((_) {}, onError: (Object e) => error = e),
        );
        async.elapse(kCommandRetryWindow + const Duration(seconds: 1));
        expect(error, isA<CommandNotConfirmedException>());
        expect(rig.outbox.pendingCount, 0);
        expect(rig.transport.calls('PlaceBet'), isEmpty);
        rig.dispose();
      });
    });

    test(
      'hub que recusa a chamada com a conexão de pé: erro, sem reenviar',
      () {
        fakeAsync((async) {
          final rig = Rig(async)..start();
          rig.transport.autoReply['PlaceBet'] = (_) =>
              throw StateError('chamada inválida');
          Object? error;
          unawaited(
            rig.outbox
                .send(cmdId, () => rig.hub.placeBet(bet(cmdId)))
                .then<void>((_) {}, onError: (Object e) => error = e),
          );
          async.flushMicrotasks();
          async.elapse(Duration.zero);
          expect(error, isA<HubInvokeException>());
          expect(
            rig.transport.calls('PlaceBet'),
            hasLength(1),
            reason: 'sem reenvio',
          );
          expect(rig.outbox.pendingCount, 0);
          rig.dispose();
        });
      },
    );

    test('o mesmo commandId já no ar não vira dois envios', () {
      fakeAsync((async) {
        final rig = Rig(async)..start();
        final a = rig.outbox.send(cmdId, () => rig.hub.placeBet(bet(cmdId)));
        final b = rig.outbox.send(cmdId, () => rig.hub.placeBet(bet(cmdId)));
        expect(identical(a, b), isTrue);
        async.flushMicrotasks();
        expect(rig.transport.calls('PlaceBet'), hasLength(1));
        rig.dispose();
      });
    });
  });
}
