/// Avisos do servidor sobre a mesa (`ServerNotice`, docs/03 §3.6; docs/05 §4.3).
///
/// Guarda qual aviso está na tela. Cada um aparece **uma vez por mesa**, mesmo que chegue repetido
/// (o servidor o manda de novo a quem reconecta) e fica até o jogador fechar, também depois da
/// volta ao lobby. O cliente não decide nada: só repete o que o servidor avisou.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../contracts/contracts.dart';
import '../../core/net/hub_client.dart';
import 'lobby_controller.dart';

enum TableNotice {
  /// Manutenção: a mesa encerra no fim da mão.
  draining,

  /// `TABLE_SUSPENDED`: a mesa encerra por falha do servidor. Vale mais que o [draining].
  suspended,
}

class TableNotices extends ChangeNotifier {
  TableNotices({required HubClient hub, required LobbyController lobby})
      : _hub = hub,
        _lobby = lobby {
    _sub = hub.notices.listen(_onNotice);
    lobby.addListener(_show);
    hub.serverNotices.toList().forEach(_onNotice);
  }

  final HubClient _hub;
  final LobbyController _lobby;
  late final StreamSubscription<EventEnvelope> _sub;

  /// Avisos à espera de o lobby saber que o jogador está naquela mesa.
  final Map<String, TableNotice> _pending = <String, TableNotice>{};
  final Map<String, TableNotice> _shown = <String, TableNotice>{};
  TableNotice? _current;

  /// Aviso na tela, ou `null`.
  TableNotice? get current => _current;

  void dismiss() {
    if (_current == null) return;
    _current = null;
    notifyListeners();
  }

  void _onNotice(EventEnvelope e) {
    final p = e.payload;
    if (p is! ServerNoticePayload) return;
    switch (p.code) {
      case NoticeCodes.tableSuspended:
        _add(e.tableId, TableNotice.suspended);
      case NoticeCodes.draining:
        // Vai para todas as conexões, sem mesa: vale para quem tem uma.
        final table = _lobby.tableId ?? _hub.tableId;
        if (table != null) _add(table, TableNotice.draining);
    }
  }

  void _add(String table, TableNotice notice) {
    final held = _pending[table];
    if (held == null || notice.index > held.index) _pending[table] = notice;
    _show();
  }

  void _show() {
    final table = _lobby.tableId;
    if (table == null) return;
    final notice = _pending.remove(table);
    if (notice == null) return;
    final before = _shown[table];
    if (before != null && before.index >= notice.index) return;
    _shown[table] = notice;
    _current = notice;
    notifyListeners();
  }

  @override
  void dispose() {
    unawaited(_sub.cancel());
    _lobby.removeListener(_show);
    super.dispose();
  }
}
