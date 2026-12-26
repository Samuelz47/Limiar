import 'dart:async';
import 'dart:io';

import 'package:fake_async/fake_async.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/lifecycle/command_outbox.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/state/table_commands.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/action_bar_controller.dart';

import '../../../support/action_harness.dart';
import '../../../support/hub_fakes.dart';
import '../../../support/table_harness.dart';

class _FixedStore extends TableStore {
  _FixedStore(this.initial);

  final TableState? initial;

  @override
  TableState? build() => initial;
}

Map<String, dynamic> _ok(Map<String, dynamic> arg) => <String, dynamic>{
  'ok': true,
  'commandId': arg['commandId'],
  'stateVersion': 12,
  'error': null,
};

/// MOB-05 na UI (M3-T8): o toque cria **um** `commandId`; se a rede cai antes do ack, o
/// `CommandOutbox` reenvia o mesmo comando (mesmo `commandId`, mesmo JSON).
void main() {
  late FakeTransport transport;
  late HubClient hub;
  late ProviderContainer container;

  void setUpRig(TableState state) {
    transport = FakeTransport();
    hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    container = ProviderContainer(
      overrides: [
        tableStoreProvider.overrideWith(() => _FixedStore(state)),
        tableCommandsProvider.overrideWithValue(
          HubTableCommands(
            hub: hub,
            outbox: CommandOutbox(hub: hub),
          ),
        ),
      ],
    )..listen(tableStoreProvider, (_, __) {});
  }

  test('a rede cai antes do ack: o reenvio repete o mesmo commandId', () {
    fakeAsync((async) {
      final s = myTurn(
        hitOrStayState(),
        phase: 'HitOrStay',
        legal: kLegalHit,
        turnId: 63,
      );
      setUpRig(s);
      unawaited(hub.start());
      async.flushMicrotasks();

      var calls = 0;
      transport.autoReply['HitOrStay'] = (arg) {
        calls++;
        if (calls == 1) {
          // o servidor aplicou, mas a conexão cai antes do ack (e a 1ª tentativa de volta falha)
          transport.failNextConnects = 1;
          transport.drop();
          throw const SocketException('caiu antes do ack');
        }
        return _ok(arg);
      };

      final ctl = container.read(actionControllerProvider.notifier);
      unawaited(ctl.hitOrStay(HitDecision.hit));
      async.flushMicrotasks();
      async.elapse(const Duration(seconds: 30));

      final sent = transport.calls('HitOrStay');
      expect(sent, hasLength(2));
      expect(
        sent[0].argument['commandId'],
        sent[1].argument['commandId'],
        reason: 'reenvio com o mesmo commandId',
      );
      expect(sent[0].argument, sent[1].argument, reason: 'mesmo JSON');
      expect(sent[0].argument['turnId'], 63);
      expect(sent[0].argument['decision'], 'hit');
      final ui = container.read(actionControllerProvider);
      expect(ui.sending, isNull);
      expect(ui.toast, isNull);
      expect(ui.actedTurn, (handId: s.handId!, turnId: 63));

      container.dispose();
      unawaited(hub.dispose());
      async.flushMicrotasks();
    });
  });

  test('sem confirmar dentro da janela de 60 s: toast e botões liberados', () {
    fakeAsync((async) {
      final s = myTurn(
        hitOrStayState(),
        phase: 'HitOrStay',
        legal: kLegalHit,
        turnId: 63,
      );
      setUpRig(s);
      unawaited(hub.start());
      async.flushMicrotasks();
      transport.autoReply['HitOrStay'] = (arg) {
        transport.failNextConnects = 1 << 30;
        transport.drop();
        throw const SocketException('caiu');
      };

      final ctl = container.read(actionControllerProvider.notifier);
      unawaited(ctl.hitOrStay(HitDecision.stay));
      async.flushMicrotasks();
      async.elapse(kCommandRetryWindow + const Duration(seconds: 1));

      final ui = container.read(actionControllerProvider);
      expect(ui.sending, isNull);
      expect(ui.toast, kNotConfirmedText);
      expect(ui.actedTurn, isNull, reason: 'sem ack: não sabemos se valeu');
      async.elapse(kToastDuration);
      expect(container.read(actionControllerProvider).toast, isNull);

      container.dispose();
      unawaited(hub.dispose());
      async.flushMicrotasks();
    });
  });

  test('cada método monta o JSON do contrato', () async {
    setUpRig(hitOrStayState());
    await hub.start();
    for (final m in <String>[
      'PlaceBet',
      'ChooseReveal',
      'Rebuy',
      'HitOrStay',
    ]) {
      transport.autoReply[m] = _ok;
    }
    final cmds = container.read(tableCommandsProvider)!;
    await cmds.placeBet(
      commandId: 'a',
      tableId: 't',
      handId: 'h',
      turnId: 3,
      action: BetAction.raise,
      amount: 80,
    );
    await cmds.chooseReveal(commandId: 'b', tableId: 't', handId: 'h', slot: 2);
    await cmds.rebuy(commandId: 'c', tableId: 't', amount: 500);
    expect(transport.calls('PlaceBet').single.argument, <String, dynamic>{
      'commandId': 'a',
      'tableId': 't',
      'handId': 'h',
      'turnId': 3,
      'action': 'raise',
      'amount': 80,
    });
    expect(transport.calls('ChooseReveal').single.argument['slot'], 2);
    expect(transport.calls('Rebuy').single.argument['amount'], 500);
    container.dispose();
    await hub.dispose();
  });
}
