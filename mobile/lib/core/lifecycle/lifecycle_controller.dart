/// Ciclo de vida do app e estado de conexão para a UI (M3-T12; testes MOB-04 e MOB-05).
///
/// O cliente não é fonte de verdade: ao voltar do background ou ao reconectar, o que vale é o
/// snapshot do servidor (docs/03 §3.1, §3.2). Esta classe só decide **quando** pedir o estado de
/// novo e **quando** o banner "reconectando" aparece. Não calcula nada de jogo
/// (`AGENTS.md` §4, regra 1) e o timer continua sendo `deadline − serverNow` do `ServerClock`.
///
/// Política:
/// - Ao voltar de `paused`/`hidden` (não de um simples `inactive`: notificação, seletor de apps):
///   - `reconnecting`: tenta agora, sem esperar o backoff ([HubClient.reconnectNow]).
///   - `connected`: o socket pode ter morrido em silêncio no background. Pede `Resync` da mesa
///     (ou um `SyncClock`, no lobby) como sonda, com prazo curto ([probeTimeout]). Sem resposta,
///     reconecta já; o servidor manda o `TableSnapshot` ao conectar. Respondendo, renova o relógio
///     ([HubClient.refreshClock]): o relógio monotônico do aparelho pode ter parado em background.
/// - Parada de vez por ordem do servidor (`SessionReplaced`, `ClientOutdated`; M3-T17, docs/05 §4.3):
///   [terminal] diz qual, o app mostra a tela cheia e **nada reconecta sozinho**. Só
///   [resumeSession] (toque em `JOGAR AQUI`, só para `SessionReplaced`) volta a conectar; ao
///   conectar, se havia mesa, pede o estado de novo (o jogador pode ter saído dela nesse meio-tempo).
/// - Banner: visível enquanto o hub está `reconnecting` e, se havia mesa, até chegar o snapshot
///   dela. Uma volta do background com a conexão saudável é silenciosa (sem piscar).
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart' show AppLifecycleState;

import '../../contracts/contracts.dart';
import '../net/hub_client.dart';

/// Quanto esperar a sonda de volta do background antes de dar a conexão por morta.
const Duration kResumeProbeTimeout = Duration(seconds: 4);

class LifecycleController extends ChangeNotifier {
  LifecycleController({
    required HubClient hub,
    this.probeTimeout = kResumeProbeTimeout,
  }) : _hub = hub {
    _statusSub = hub.statusChanges.listen(_onStatus);
    _eventsSub = hub.events.listen(_onEvent);
    _visible = _computeVisible();
    if (hub.status == HubStatus.closed) {
      _terminal = _shownTerminal = hub.closeReason;
      _catchUpAfterClose = true;
    }
  }

  final HubClient _hub;
  final Duration probeTimeout;
  late final StreamSubscription<HubStatus> _statusSub;
  late final StreamSubscription<EventEnvelope> _eventsSub;

  bool _awaitingSnapshot = false;
  bool _catchUpAfterClose = false;
  HubCloseReason? _terminal;
  bool _wentToBackground = false;
  bool _visible = false;
  bool _disposed = false;
  int _foregroundRun = 0;

  /// O banner "reconectando" deve aparecer.
  bool get showReconnecting => _visible;

  /// O servidor mandou o app parar de vez (tela cheia, docs/05 §4.3), ou `null`.
  HubCloseReason? get terminal => _terminal;

  /// `JOGAR AQUI` (docs/05 §4.3): o jogador escolheu assumir a sessão neste aparelho. Só vale para
  /// `SessionReplaced`; com `ClientOutdated` reconectar seria recusado de novo.
  Future<void> resumeSession() async {
    if (_disposed || _terminal != HubCloseReason.sessionReplaced) return;
    try {
      await _hub.start();
    } catch (_) {
      // `start` não lança com o hub vivo; descartado: nada a fazer.
    }
  }

  /// Reconectou e a mesa ainda não voltou ao estado do servidor.
  @visibleForTesting
  bool get awaitingSnapshot => _awaitingSnapshot;

  /// Repasse de `WidgetsBindingObserver.didChangeAppLifecycleState`. O `Future` termina quando a
  /// volta ao primeiro plano termina de sincronizar (os testes esperam por ele).
  Future<void> onAppLifecycleState(AppLifecycleState state) async {
    switch (state) {
      case AppLifecycleState.paused:
      case AppLifecycleState.hidden:
        _wentToBackground = true;
      case AppLifecycleState.resumed:
        if (!_wentToBackground) return;
        _wentToBackground = false;
        await _onForeground();
      case AppLifecycleState.inactive:
      case AppLifecycleState.detached:
        break;
    }
  }

  Future<void> _onForeground() async {
    final run = ++_foregroundRun;
    switch (_hub.status) {
      case HubStatus.idle:
      case HubStatus.closed:
      case HubStatus.connecting:
        return;
      case HubStatus.reconnecting:
        await _reconnect();
        return;
      case HubStatus.connected:
        break;
    }
    try {
      final table = _hub.tableId;
      if (table != null) {
        await _hub.resync(table).timeout(probeTimeout);
      } else {
        await _hub.syncClock().timeout(probeTimeout);
      }
    } catch (_) {
      // Sem resposta (ou a chamada falhou): o socket morreu no background.
      if (run == _foregroundRun) await _reconnect();
      return;
    }
    if (_disposed) return;
    await _hub.refreshClock();
  }

  Future<void> _reconnect() async {
    if (_disposed) return;
    try {
      await _hub.reconnectNow();
    } catch (_) {
      // `reconnectNow` não lança com o hub vivo; hub descartado: nada a fazer.
    }
  }

  void _onStatus(HubStatus status) {
    switch (status) {
      case HubStatus.reconnecting:
        // Caiu com uma mesa aberta: o estado dela só volta com o snapshot do servidor.
        if (_hub.tableId != null) _awaitingSnapshot = true;
      case HubStatus.connected:
        if (_catchUpAfterClose) {
          _catchUpAfterClose = false;
          // Voltou depois de uma parada de vez: se havia mesa, o estado dela só vale com o
          // snapshot (o servidor manda ao conectar se ainda está sentado; senão `NOT_SEATED`).
          if (_hub.tableId != null) _awaitingSnapshot = true;
        }
        if (_awaitingSnapshot) {
          final table = _hub.tableId;
          if (table == null) {
            _awaitingSnapshot = false;
          } else {
            // O snapshot automático do `OnConnectedAsync` chega antes deste status. Se ainda
            // esperamos, o servidor não mandou (ou se perdeu): pede.
            unawaited(_catchUp(table));
          }
        }
      case HubStatus.closed:
        _awaitingSnapshot = false;
        _terminal = _hub.closeReason;
        _catchUpAfterClose = true;
      case HubStatus.idle:
        _awaitingSnapshot = false;
        _terminal = null;
      case HubStatus.connecting:
        _terminal = null;
    }
    _refresh();
  }

  void _onEvent(EventEnvelope e) {
    if (_awaitingSnapshot && e.payload is TableSnapshotPayload) {
      _awaitingSnapshot = false;
      _refresh();
    }
  }

  Future<void> _catchUp(String table) async {
    try {
      await _hub.resync(table);
    } catch (_) {
      // Caiu de novo ou não respondeu: reconecta (o snapshot vem com a conexão nova).
      if (_awaitingSnapshot) await _reconnect();
      return;
    }
    // Ack ok (o snapshot já passou por `events`) ou `NOT_SEATED` (não há mais mesa).
    _awaitingSnapshot = false;
    _refresh();
  }

  bool _computeVisible() =>
      _hub.status == HubStatus.reconnecting || _awaitingSnapshot;

  HubCloseReason? _shownTerminal;

  void _refresh() {
    final next = _computeVisible();
    if (_disposed || (next == _visible && _terminal == _shownTerminal)) return;
    _visible = next;
    _shownTerminal = _terminal;
    notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    unawaited(_statusSub.cancel());
    unawaited(_eventsSub.cancel());
    super.dispose();
  }
}
