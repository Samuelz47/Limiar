import 'dart:async';
import 'dart:io';

import 'hub_fakes.dart';

/// Transporte que, ligado o `blackhole`, aceita a chamada e nunca responde: o socket morreu em
/// silêncio (o aparelho não viu o `onclose`), como depois de minutos em background.
class BlackholeTransport extends FakeTransport {
  bool blackhole = false;

  /// Conexão nova é saudável: o `blackhole` vale só para o socket que morreu.
  @override
  Future<void> connect({
    required void Function(Object? frame) onEvent,
    required void Function(Object? error) onClosed,
  }) {
    blackhole = false;
    return super.connect(onEvent: onEvent, onClosed: onClosed);
  }

  @override
  Future<Object?> invoke(String method, Map<String, dynamic> argument) {
    if (blackhole && connected) {
      final inv = Invocation(method, argument);
      invocations.add(inv);
      return inv.result.future; // nunca completa
    }
    return super.invoke(method, argument);
  }
}

/// `TableSnapshot` do jogador no assento 0, com o turno dele aberto até [deadline].
Map<String, dynamic> turnSnapshotFrame(
  int v, {
  required int deadline,
  required int serverTime,
  String tableId = 'tbl_a',
}) {
  final f = snapshotFrame(v, tableId: tableId);
  f['handId'] = '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f';
  f['serverTime'] = serverTime;
  final p = f['payload'] as Map<String, dynamic>;
  p['phase'] = 'HitOrStay';
  p['turn'] = <String, dynamic>{
    'turnId': 63,
    'seat': 0,
    'phase': 'HitOrStay',
    'bettingRound': null,
    'deadline': deadline,
    'legal': null,
  };
  return f;
}

/// Servidor falso mínimo: mesa com o turno do jogador aberto, `SyncClock`, `Resync` e um comando
/// idempotente por `commandId` (docs/03 §3.3). Reconexão entrega o snapshot atual.
class FakeGameServer {
  FakeGameServer({
    required this.transport,
    required this.serverNow,
    required this.deadline,
    this.version = 10,
  });

  final FakeTransport transport;

  /// Relógio do servidor (epoch ms UTC).
  final int Function() serverNow;

  /// Prazo do turno aberto.
  int deadline;
  int version;

  /// `commandId` → versão que o comando gerou. Aplicado uma vez só.
  final Map<String, int> applied = <String, int>{};

  /// O servidor aplica o próximo comando, mas a resposta se perde: a rede cai antes do ack.
  bool dropBeforeNextAck = false;

  Map<String, dynamic> snapshot() => turnSnapshotFrame(
        version,
        deadline: deadline,
        serverTime: serverNow(),
      );

  void install() {
    transport.onConnectAttempt = () {
      transport.onConnectFrames
        ..clear()
        ..add(snapshot());
    };
    transport.autoReply['SyncClock'] = (_) => <String, dynamic>{
          'ok': true,
          'commandId': '00000000-0000-0000-0000-000000000000',
          'payload': <String, dynamic>{'serverTime': serverNow()},
          'error': null,
        };
    transport.autoReply['Resync'] = (_) => resyncAckFrame(snapshot());
    transport.autoReply['PlaceBet'] = _placeBet;
  }

  Object? _placeBet(Map<String, dynamic> arg) {
    final id = arg['commandId'] as String;
    final v =
        applied.putIfAbsent(id, () => ++version); // repetir não aplica de novo
    if (dropBeforeNextAck) {
      dropBeforeNextAck = false;
      networkDown();
      throw const SocketException('conexão caiu antes do ack');
    }
    return <String, dynamic>{
      'ok': true,
      'commandId': id,
      'stateVersion': v,
      'error': null,
    };
  }

  /// A rede some: a conexão cai e as tentativas falham até [networkUp].
  void networkDown() {
    transport.failNextConnects = 1 << 30;
    transport.drop();
  }

  void networkUp() => transport.failNextConnects = 0;
}
