import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/lifecycle/command_outbox.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';

import '../../support/hub_fakes.dart';

const String cmdId = 'e1c00000-0000-4000-8000-000000000002';

PlaceBetCommand bet() => const PlaceBetCommand(
      commandId: cmdId,
      tableId: 'tbl_a',
      handId: '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f',
      turnId: 63,
      action: BetAction.raise,
      amount: 120,
    );

Map<String, dynamic> okAck() => <String, dynamic>{
      'ok': true,
      'commandId': cmdId,
      'stateVersion': 11,
      'error': null,
    };

void main() {
  late FakeTransport transport;
  late HubClient hub;
  late CommandOutbox outbox;

  setUp(() async {
    transport = FakeTransport();
    hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    outbox = CommandOutbox(hub: hub);
    await hub.start();
  });

  tearDown(() => hub.dispose());

  test(
    'P-43: a reconexão termina antes do erro da chamada → reenvia com o mesmo commandId',
    () async {
      final cmd = bet();
      CommandAck? ack;
      Object? error;
      final done = outbox.send(cmdId, () => hub.placeBet(cmd)).then<void>(
            (a) => ack = a,
            onError: (Object e) => error = e,
          );
      await pumpEventQueue();
      expect(transport.calls('PlaceBet'), hasLength(1));
      final first = transport.pending.single;
      final epoch = hub.connectionEpoch;

      // A rede cai e a reconexão (backoff 0) conclui **antes** de o erro da chamada pendente
      // chegar ao outbox: no instante do erro, o hub já está `connected` de novo.
      transport.drop();
      await pumpEventQueue();
      expect(hub.status, HubStatus.connected);
      expect(hub.connectionEpoch, isNot(epoch));
      transport.autoReply['PlaceBet'] = (_) => okAck();
      first.result.completeError(StateError('conexão perdida'));
      await done;

      expect(error, isNull, reason: 'o erro da queda não sobe');
      expect(ack!.ok, isTrue);
      final sent = transport.calls('PlaceBet');
      expect(sent, hasLength(2));
      expect(
        sent.map((i) => i.argument['commandId']),
        <String>[cmdId, cmdId],
        reason: 'o reenvio usa o mesmo commandId',
      );
      expect(outbox.pendingCount, 0);
    },
  );

  test('chamada recusada com a conexão de pé e a mesma segue subindo',
      () async {
    Object? error;
    final done = outbox
        .send(cmdId, () => hub.placeBet(bet()))
        .then<void>((_) {}, onError: (Object e) => error = e);
    await pumpEventQueue();
    transport.pending.single.result.completeError(StateError('recusada'));
    await done;
    expect(error, isA<HubInvokeException>());
    expect(transport.calls('PlaceBet'), hasLength(1), reason: 'não reenvia');
  });
}
