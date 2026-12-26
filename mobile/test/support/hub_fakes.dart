import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:limiar/core/net/hub_transport.dart';

/// Fixtures da M2-T11 (os testes rodam com `mobile/` como diretório atual).
final Directory framesDir = Directory('../backend/tests/fixtures/frames');

List<File> fixtureFiles() =>
    framesDir
        .listSync()
        .whereType<File>()
        .where((f) => f.path.endsWith('.jsonl'))
        .toList()
      ..sort((a, b) => a.path.compareTo(b.path));

List<Map<String, dynamic>> fixtureLines(File f) => f
    .readAsLinesSync()
    .where((l) => l.trim().isNotEmpty)
    .map((l) => jsonDecode(l) as Map<String, dynamic>)
    .toList();

/// Cópia profunda do JSON (como o fio entregaria um objeto novo).
Map<String, dynamic> cloneJson(Map<String, dynamic> m) =>
    jsonDecode(jsonEncode(m)) as Map<String, dynamic>;

/// `TableSnapshot` real (1º frame da fixture 20) com mesa e versão trocadas.
Map<String, dynamic> snapshotFrame(int v, {String tableId = 'tbl_a'}) {
  final first = fixtureLines(
    File('${framesDir.path}/20-reconexao-compras-resync.jsonl'),
  ).first;
  final frame = cloneJson(first['frame'] as Map<String, dynamic>);
  frame['stateVersion'] = v;
  frame['tableId'] = tableId;
  return frame;
}

/// O mesmo snapshot com uma mão em curso: depois do `JOGAR`, a mesa aparece sem a tela de procura
/// (`docs/05` §4.2, D-242). O [snapshotFrame] puro é a mesa à espera dos bots.
Map<String, dynamic> playingFrame(int v, {String tableId = 'tbl_a'}) {
  final frame = snapshotFrame(v, tableId: tableId)
    ..['handId'] = '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f';
  (frame['payload'] as Map<String, dynamic>)
    ..['phase'] = 'Betting'
    ..['handNumber'] = 1;
  return frame;
}

/// Evento de mesa simples e válido (`PlayerReady`).
Map<String, dynamic> eventFrame(
  int v, {
  String tableId = 'tbl_a',
  int serverTime = 1796320800000,
}) => <String, dynamic>{
  'type': 'PlayerReady',
  'tableId': tableId,
  'handId': '6b1d9a0e-5c8e-4b8e-9d0f-1a2b3c4d5e6f',
  'stateVersion': v,
  'serverTime': serverTime,
  'payload': <String, dynamic>{'seat': v % 6},
};

/// `PlayerRemoved` do assento [seat] (o 0 é o do jogador na fixture 20).
Map<String, dynamic> removedFrame(
  int v, {
  String reason = 'left',
  int seat = 0,
  String tableId = 'tbl_a',
}) => eventFrame(v, tableId: tableId)
  ..['type'] = 'PlayerRemoved'
  ..['payload'] = <String, dynamic>{'seat': seat, 'reason': reason};

/// Evento de conexão (`stateVersion` 0, sem mesa).
Map<String, dynamic> noticeFrame(
  String type, {
  Map<String, dynamic>? payload,
}) => <String, dynamic>{
  'type': type,
  'tableId': '',
  'handId': null,
  'stateVersion': 0,
  'serverTime': 1796320800000,
  'payload': payload ?? <String, dynamic>{},
};

Map<String, dynamic> resyncAckFrame(Map<String, dynamic> snapshot) =>
    <String, dynamic>{
      'ok': true,
      'commandId': '00000000-0000-0000-0000-000000000000',
      'payload': snapshot,
      'stateVersion': snapshot['stateVersion'],
      'error': null,
    };

class Invocation {
  Invocation(this.method, this.argument);
  final String method;
  final Map<String, dynamic> argument;
  final Completer<Object?> result = Completer<Object?>();
}

/// Transporte em memória: o teste empurra frames e responde às invocações.
class FakeTransport implements HubTransport {
  /// Quantas das próximas chamadas a [connect] falham.
  int failNextConnects = 0;
  int connectCalls = 0;

  /// Chamado a cada tentativa de [connect] (antes de falhar ou conectar).
  void Function()? onConnectAttempt;
  int disconnectCalls = 0;
  bool connected = false;

  /// Resposta automática por método; sem entrada, a invocação fica pendente em [pending].
  final Map<String, Object? Function(Map<String, dynamic> arg)> autoReply =
      <String, Object? Function(Map<String, dynamic> arg)>{};

  final List<Invocation> invocations = <Invocation>[];
  final List<Invocation> pending = <Invocation>[];

  /// Frames entregues durante o `connect` (ex.: snapshot automático do `OnConnectedAsync`).
  final List<Map<String, dynamic>> onConnectFrames = <Map<String, dynamic>>[];

  void Function(Object? frame)? _onEvent;
  void Function(Object? error)? _onClosed;

  List<Invocation> calls(String method) =>
      invocations.where((i) => i.method == method).toList();

  @override
  Future<void> connect({
    required void Function(Object? frame) onEvent,
    required void Function(Object? error) onClosed,
  }) async {
    connectCalls++;
    onConnectAttempt?.call();
    if (failNextConnects > 0) {
      failNextConnects--;
      throw const SocketException('sem rede');
    }
    _onEvent = onEvent;
    _onClosed = onClosed;
    connected = true;
    for (final f in onConnectFrames) {
      onEvent(cloneJson(f));
    }
  }

  @override
  Future<void> disconnect() async {
    disconnectCalls++;
    connected = false;
    _onEvent = null;
    _onClosed = null;
  }

  @override
  Future<Object?> invoke(String method, Map<String, dynamic> argument) {
    if (!connected) {
      return Future<Object?>.error(StateError('hub desconectado'));
    }
    final inv = Invocation(method, argument);
    invocations.add(inv);
    final auto = autoReply[method];
    if (auto != null) {
      inv.result.complete(auto(argument));
    } else {
      pending.add(inv);
    }
    return inv.result.future;
  }

  /// O servidor empurra um frame pelo método `Event`.
  void push(Object? frame) {
    final h = _onEvent;
    if (h == null) throw StateError('não conectado');
    h(frame is Map<String, dynamic> ? cloneJson(frame) : frame);
  }

  /// A conexão cai sem o cliente pedir.
  void drop() {
    final h = _onClosed;
    connected = false;
    _onEvent = null;
    _onClosed = null;
    h?.call(const SocketException('caiu'));
  }
}
