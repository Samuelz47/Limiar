/// Cliente do hub da mesa (docs/03 §3; testes MOB-01 e, com o `ServerClock`, MOB-02).
///
/// - Conecta com o JWT (`access_token`) e `pv` (docs/03 §3.1) por um [HubTransport].
/// - Reconecta sozinho com backoff `[0, 1, 2, 5, 10]` s e depois a cada 10 s (docs/03 §3.1). Não
///   reconecta depois de `ClientOutdated` (versão velha) nem de `SessionReplaced` (outra conexão do
///   mesmo usuário assumiu: brigar por ela derrubaria a outra).
/// - Lê o envelope (`EventEnvelope`) e entrega em [events] só na ordem do contrato:
///   `v == last+1` aplica, `v ≤ last` ignora, `v > last+1` chama `Resync` ([EventSequencer]).
///   Eventos de conexão (`stateVersion` 0, sem mesa) vão para [notices].
/// - Alimenta o [ServerClock] com o `serverTime` dos eventos e com `SyncClock` ao conectar.
///
/// O cliente só envia intenções e repassa o estado do servidor; não calcula nada de jogo
/// (`AGENTS.md` §4, regra 1). O estado montado a partir de [events] é cache (M3-T5).
library;

import 'dart:async';
import 'dart:math';

import '../../contracts/contracts.dart';
import '../../contracts/json_util.dart' show asMap;
import '../time/server_clock.dart';
import 'event_sequencer.dart';
import 'hub_transport.dart';

/// Esperas entre tentativas de reconexão (docs/03 §3.1); depois da última, repete a última.
const List<Duration> kReconnectBackoff = <Duration>[
  Duration.zero,
  Duration(seconds: 1),
  Duration(seconds: 2),
  Duration(seconds: 5),
  Duration(seconds: 10),
];

/// Espera antes da tentativa [attempt] (0 = primeira depois da queda).
Duration reconnectDelay(
  int attempt, [
  List<Duration> schedule = kReconnectBackoff,
]) => schedule[attempt < schedule.length ? attempt : schedule.length - 1];

/// Prazo de uma invocação no hub. Passou disso, a chamada falha com [TimeoutException].
const Duration kInvokeTimeout = Duration(seconds: 10);

/// Estado da conexão, para a UI (banner "reconectando" é da M3-T12).
enum HubStatus {
  /// Ainda não chamou [HubClient.start] ou chamou [HubClient.stop].
  idle,

  /// Primeira tentativa em andamento.
  connecting,

  /// Conectado.
  connected,

  /// Caiu (ou não conseguiu) e vai tentar de novo pelo backoff.
  reconnecting,

  /// Parou de vez por ordem do servidor: veja [HubClient.closeReason].
  closed,
}

/// Por que o cliente parou de vez ([HubStatus.closed]).
enum HubCloseReason {
  /// `ClientOutdated`: `pv` abaixo do mínimo; o app precisa ser atualizado.
  clientOutdated,

  /// `SessionReplaced`: outra conexão do mesmo usuário assumiu.
  sessionReplaced,
}

/// Comando recusado pelo hub como chamada inválida (não é um `CommandAck` com erro).
class HubInvokeException implements Exception {
  HubInvokeException(this.method, this.cause);

  final String method;
  final Object cause;

  @override
  String toString() => 'HubInvokeException($method)';
}

/// `commandId` novo: UUID v4 (docs/03 §3.3), de [Random.secure].
String newCommandId([Random? random]) {
  final r = random ?? Random.secure();
  final b = List<int>.generate(16, (_) => r.nextInt(256));
  b[6] = (b[6] & 0x0f) | 0x40;
  b[8] = (b[8] & 0x3f) | 0x80;
  final h = b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
  return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-'
      '${h.substring(16, 20)}-${h.substring(20)}';
}

class HubClient {
  HubClient({
    required this._transport,
    required this.clock,
    this._backoff = kReconnectBackoff,
    this.clockSamplesOnConnect = kClockSamples,
    this.invokeTimeout = kInvokeTimeout,
  });

  final HubTransport _transport;
  final List<Duration> _backoff;

  /// Relógio alimentado por este cliente.
  final ServerClock clock;

  /// Quantos `SyncClock` mandar a cada conexão (0 desliga).
  final int clockSamplesOnConnect;

  final Duration invokeTimeout;

  final EventSequencer _sequencer = EventSequencer();
  final StreamController<EventEnvelope> _events =
      StreamController<EventEnvelope>.broadcast(sync: true);
  final StreamController<EventEnvelope> _notices =
      StreamController<EventEnvelope>.broadcast(sync: true);
  final StreamController<HubStatus> _status =
      StreamController<HubStatus>.broadcast(sync: true);
  final StreamController<String> _notSeated =
      StreamController<String>.broadcast(sync: true);
  final Map<String, EventEnvelope> _serverNotices = <String, EventEnvelope>{};

  HubStatus _current = HubStatus.idle;
  HubCloseReason? _closeReason;
  int _generation =
      0; // cada conexão; callbacks de conexões velhas são ignorados
  int _attempt = 0;
  Timer? _retry;
  bool _resyncInFlight = false;
  int _resyncGeneration = -1;
  bool _disposed = false;

  /// Eventos de mesa na ordem do contrato (`TableSnapshot` repõe a base).
  Stream<EventEnvelope> get events => _events.stream;

  /// Eventos de conexão (`stateVersion` 0): `ServerNotice`, `SessionReplaced`, `ClientOutdated`.
  Stream<EventEnvelope> get notices => _notices.stream;

  /// O último `ServerNotice` de cada código nesta conexão, para quem começou a ouvir [notices]
  /// depois de ele chegar (o hub sobe antes do app).
  Iterable<EventEnvelope> get serverNotices => _serverNotices.values;

  /// Mudanças de [status].
  Stream<HubStatus> get statusChanges => _status.stream;

  /// `Resync` respondeu `NOT_SEATED`: o jogador já não está na mesa (o id vem no evento). O
  /// `PlayerRemoved` dele se perdeu enquanto estava offline; a UI descarta a mesa (M3-T17, P-33).
  Stream<String> get notSeated => _notSeated.stream;

  HubStatus get status => _current;

  HubCloseReason? get closeReason => _closeReason;

  /// Muda a cada conexão aberta, perdida ou encerrada. Quem enviou uma chamada com um valor e vê
  /// outro depois sabe que a conexão usada foi trocada, mesmo que já esteja `connected` de novo
  /// (o `CommandOutbox` usa para reenviar em vez de relançar o erro; M3-T17, P-43).
  int get connectionEpoch => _generation;

  /// Mesa atual e última versão aplicada (diagnóstico; a verdade é do servidor).
  String? get tableId => _sequencer.tableId;
  int? get lastStateVersion => _sequencer.lastVersion;

  /// Conecta (e mantém conectado até [stop] ou até o servidor mandar parar).
  Future<void> start() async {
    _checkAlive();
    if (_current == HubStatus.connecting ||
        _current == HubStatus.connected ||
        _current == HubStatus.reconnecting) {
      return;
    }
    _closeReason = null;
    _attempt = 0;
    _setStatus(HubStatus.connecting);
    await _connect();
  }

  /// Reconecta já, sem esperar o backoff (M3-T12: volta do background, conexão suspeita).
  ///
  /// - `reconnecting`: cancela a espera e tenta agora (zera o backoff).
  /// - `connected`: derruba a conexão atual (que pode estar morta sem o aparelho saber) e abre outra;
  ///   o servidor manda o `TableSnapshot` ao conectar (docs/03 §3.1).
  /// - `connecting`, `idle`, `closed`: não faz nada (nada a acelerar, não foi iniciado ou o servidor
  ///   mandou parar de vez).
  Future<void> reconnectNow() async {
    _checkAlive();
    switch (_current) {
      case HubStatus.idle:
      case HubStatus.closed:
      case HubStatus.connecting:
        return;
      case HubStatus.reconnecting:
        _retry?.cancel();
        _retry = null;
      case HubStatus.connected:
        _setStatus(HubStatus.reconnecting);
    }
    _attempt = 0;
    // Sem esperar o `disconnect`: uma conexão morta pode demorar a fechar, e abrir a nova não
    // depende disso (o `_connect` abaixo já invalida os callbacks da antiga com `_generation++`).
    unawaited(_transport.disconnect().catchError((Object _) {}));
    await _connect();
  }

  /// Renova o relógio com uma rajada de `SyncClock` (a mesma de ao conectar). Depois de um tempo
  /// em background o relógio monotônico do aparelho pode ter parado (docs/03 §3.2): as amostras
  /// novas empurram as velhas para fora da mediana. Erros de rede são engolidos.
  Future<void> refreshClock() => _syncClockBurst(_generation);

  /// Desconecta e não tenta de novo.
  Future<void> stop() async {
    _generation++;
    _retry?.cancel();
    _retry = null;
    if (_current != HubStatus.closed) _setStatus(HubStatus.idle);
    await _transport.disconnect();
  }

  /// Para de vez e fecha os streams.
  Future<void> dispose() async {
    if (_disposed) return;
    await stop();
    _disposed = true;
    await _events.close();
    await _notices.close();
    await _status.close();
    await _notSeated.close();
  }

  // ---- Comandos (docs/03 §3.3). Só intenções; o servidor valida tudo. ----

  Future<CommandAck> joinMatchmaking(JoinMatchmakingCommand c) =>
      _command('JoinMatchmaking', c.toJson());
  Future<CommandAck> cancelMatchmaking(CancelMatchmakingCommand c) =>
      _command('CancelMatchmaking', c.toJson());
  Future<CommandAck> leaveTable(LeaveTableCommand c) =>
      _command('LeaveTable', c.toJson());
  Future<CommandAck> setLeaveAfterHand(SetLeaveAfterHandCommand c) =>
      _command('SetLeaveAfterHand', c.toJson());
  Future<CommandAck> leaveSettledHand(LeaveSettledHandCommand c) =>
      _command('LeaveSettledHand', c.toJson());
  Future<CommandAck> chooseReveal(ChooseRevealCommand c) =>
      _command('ChooseReveal', c.toJson());
  Future<CommandAck> placeBet(PlaceBetCommand c) =>
      _command('PlaceBet', c.toJson());
  Future<CommandAck> hitOrStay(HitOrStayCommand c) =>
      _command('HitOrStay', c.toJson());
  Future<CommandAck> rebuy(RebuyCommand c) => _command('Rebuy', c.toJson());

  /// Pede o snapshot da mesa e o aplica pela mesma regra de ordem. Devolve o ack.
  Future<ResyncAck> resync(String tableId) async {
    final ack = await _fetchResync(tableId);
    _applyResync(tableId, ack);
    return ack;
  }

  /// Pede o snapshot da mesa **sem aplicar** (sonda de sincronia do playtest, `SyncProbe`).
  /// `null` se o servidor não mandou snapshot (ex.: `NOT_SEATED`). Conta no rate limit (`03` §3.3).
  Future<EventEnvelope?> peekSnapshot(String tableId) async {
    final ack = await _fetchResync(tableId);
    return ack.ok ? ack.payload : null;
  }

  Future<ResyncAck> _fetchResync(String tableId) async {
    final raw = await _invoke(
      'Resync',
      ResyncCommand(tableId: tableId).toJson(),
    );
    return ResyncAck.fromJson(asMap(raw));
  }

  void _applyResync(String tableId, ResyncAck ack) {
    final snapshot = ack.payload;
    if (ack.ok && snapshot != null) {
      _deliver(_sequencer.offer(snapshot));
    } else if (ack.error?.code == ErrorCodes.notSeated) {
      _sequencer.reset(); // não está mais nessa mesa: nada a esperar dela
      if (!_notSeated.isClosed) _notSeated.add(tableId);
    }
  }

  /// Uma amostra de relógio por `SyncClock` (ida e volta).
  Future<void> syncClock() async {
    final sent = clock.localNowMs;
    final raw = await _invoke(
      'SyncClock',
      SyncClockCommand(clientTime: sent).toJson(),
    );
    final received = clock.localNowMs;
    final ack = SyncClockAck.fromJson(asMap(raw));
    final result = ack.payload;
    if (ack.ok && result != null) {
      clock.addRoundTrip(
        clientSentMs: sent,
        serverTimeMs: result.serverTime,
        clientReceivedMs: received,
      );
    }
  }

  // ---- Conexão ----

  Future<void> _connect() async {
    final gen = ++_generation;
    // o servidor repete o aviso na conexão nova, se ainda valer
    _serverNotices.clear();
    try {
      await _transport.connect(
        onEvent: (frame) {
          if (gen == _generation) _onFrame(frame);
        },
        onClosed: (_) {
          if (gen == _generation) _onDropped();
        },
      );
    } catch (_) {
      if (gen == _generation) _scheduleRetry();
      return;
    }
    if (gen != _generation) {
      return; // stop() ou ordem do servidor durante o connect
    }
    _attempt = 0;
    _setStatus(HubStatus.connected);
    unawaited(_syncClockBurst(gen));
  }

  void _onDropped() {
    _generation++;
    _scheduleRetry();
  }

  void _scheduleRetry() {
    if (_disposed ||
        _current == HubStatus.closed ||
        _current == HubStatus.idle) {
      return;
    }
    _setStatus(HubStatus.reconnecting);
    final delay = reconnectDelay(_attempt, _backoff);
    _attempt++;
    _retry?.cancel();
    _retry = Timer(delay, () {
      _retry = null;
      if (_current == HubStatus.reconnecting) unawaited(_connect());
    });
  }

  Future<void> _syncClockBurst(int gen) async {
    for (var i = 0; i < clockSamplesOnConnect && gen == _generation; i++) {
      try {
        await syncClock();
      } catch (_) {
        return; // caiu no meio: a próxima conexão tenta de novo
      }
    }
  }

  // ---- Frames ----

  void _onFrame(Object? frame) {
    final EventEnvelope envelope;
    try {
      envelope = EventEnvelope.fromJson(asMap(frame));
    } on ContractFormatException {
      // Payload fora do contrato: não aplica e pede o estado inteiro (json_util.dart).
      _deliver(_sequencer.invalid());
      return;
    }
    clock.addServerTime(envelope.serverTime);

    if (envelope.stateVersion == 0) {
      _onNotice(envelope);
      return;
    }
    _deliver(_sequencer.offer(envelope));
  }

  void _onNotice(EventEnvelope e) {
    final payload = e.payload;
    if (payload is ServerNoticePayload) _serverNotices[payload.code] = e;
    _notices.add(e);
    final reason = switch (e.payload) {
      ClientOutdatedPayload() => HubCloseReason.clientOutdated,
      SessionReplacedPayload() => HubCloseReason.sessionReplaced,
      _ => null,
    };
    if (reason == null) return;
    _closeReason = reason;
    _generation++;
    _retry?.cancel();
    _setStatus(HubStatus.closed);
    unawaited(_transport.disconnect());
  }

  void _deliver(SequencerResult r) {
    for (final e in r.apply) {
      _events.add(e);
    }
    final table = r.resyncTableId;
    if (table != null) _requestResync(table);
  }

  void _requestResync(String tableId) {
    // Um `Resync` por vez por conexão; o de uma conexão que caiu não conta.
    if ((_resyncInFlight && _resyncGeneration == _generation) ||
        _current != HubStatus.connected) {
      return;
    }
    _resyncInFlight = true;
    final gen = _resyncGeneration = _generation;
    unawaited(() async {
      ResyncAck ack;
      try {
        ack = await _fetchResync(tableId);
      } catch (_) {
        // Falhou (caiu, timeout): a reconexão traz o snapshot; o próximo buraco pede de novo.
        if (gen == _generation) _resyncInFlight = false;
        return;
      }
      if (gen != _generation) return; // resposta de uma conexão que já caiu
      _resyncInFlight =
          false; // antes de aplicar: se ainda houver buraco, pode pedir outro
      _applyResync(tableId, ack);
    }());
  }

  // ---- Invocação ----

  Future<CommandAck> _command(String method, Map<String, dynamic> json) async {
    final raw = await _invoke(method, json);
    return CommandAck.fromJson(asMap(raw));
  }

  Future<Object?> _invoke(String method, Map<String, dynamic> json) async {
    _checkAlive();
    try {
      return await _transport.invoke(method, json).timeout(invokeTimeout);
    } on TimeoutException {
      rethrow;
    } catch (e) {
      throw HubInvokeException(method, e);
    }
  }

  void _setStatus(HubStatus s) {
    if (_current == s) return;
    _current = s;
    if (!_status.isClosed) _status.add(s);
  }

  void _checkAlive() {
    if (_disposed) throw StateError('HubClient descartado');
  }
}
