/// Sonda de sincronia do playtest (M3-T15, `docs/qa/m3-playtest.md`): a cada `HandEnded`, pede ao
/// servidor o snapshot da mesa (`Resync` **sem aplicar**) e compara com o cache local na mesma
/// `stateVersion`. É o DoD da T15 ("snapshot do app = snapshot do servidor ao fim de cada mão")
/// medido no aparelho, com o mesmo critério do `table_replay_test.dart` sobre as 20 fixtures.
///
/// Só existe em build de teste: [kSyncProbeEnabled] exige `--dart-define=SYNC_PROBE=true` e nunca
/// liga no flavor `prod`. Não muda o estado da mesa nem decide nada de jogo (regra de ouro 1): só
/// observa e conta. Custa 1 chamada de hub por mão (o limite é 10/s, `03` §3.3).
library;

import 'dart:async';
import 'dart:convert';

import 'package:flutter/foundation.dart';

import '../../../app/flavor.dart';
import '../../../contracts/contracts.dart';
import 'table_reducer.dart' show recordRevealChoice;
import 'table_state.dart';

/// Liga a sonda (`--dart-define=SYNC_PROBE=true`), nunca em `prod`.
final bool kSyncProbeEnabled =
    const bool.fromEnvironment('SYNC_PROBE') && Flavor.current != Flavor.prod;

/// Busca o snapshot da mesa **sem aplicar** (`HubClient.peekSnapshot`). `null` = sem snapshot.
typedef SnapshotFetcher = Future<EventEnvelope?> Function(String tableId);

enum SyncVerdict {
  /// Cache local igual ao snapshot do servidor na mesma versão.
  ok,

  /// Diferente: bug de dessincronia (o relatório leva o `handId` e as diferenças).
  desync,

  /// Não deu para comparar (a chamada falhou ou a mesa andou antes da resposta). Não conta como
  /// erro, mas o playtest anota quantas foram.
  skipped,
}

@immutable
final class SyncCheck {
  const SyncCheck({
    required this.handId,
    required this.stateVersion,
    required this.verdict,
    this.detail = const <String>[],
  });

  final String handId;
  final int stateVersion;
  final SyncVerdict verdict;

  /// Diferenças (`desync`) ou o motivo (`skipped`).
  final List<String> detail;

  String toLine() {
    final head = 'hand=$handId v=$stateVersion ${verdict.name.toUpperCase()}';
    return detail.isEmpty ? head : '$head\n  ${detail.join('\n  ')}';
  }
}

class SyncProbe extends ChangeNotifier {
  SyncProbe({required SnapshotFetcher fetch, void Function(String)? log})
    : _fetch = fetch,
      _log = log ?? debugPrint;

  final SnapshotFetcher _fetch;
  final void Function(String) _log;

  final List<SyncCheck> _checks = <SyncCheck>[];
  TableState? _latest;
  _Pending? _pending;
  String? _probedHand;

  List<SyncCheck> get checks => List<SyncCheck>.unmodifiable(_checks);
  int get ok => _count(SyncVerdict.ok);
  int get desync => _count(SyncVerdict.desync);
  int get skipped => _count(SyncVerdict.skipped);

  int _count(SyncVerdict v) => _checks.where((c) => c.verdict == v).length;

  /// Ouvinte do `tableStoreProvider` (`container.listen`).
  void onState(TableState? previous, TableState? next) {
    _latest = next;
    final e = next?.lastEvent;
    if (next != null &&
        e != null &&
        e.payload is HandEndedPayload &&
        !identical(e, previous?.lastEvent) &&
        e.handId != null &&
        e.handId != _probedHand) {
      _probedHand = e.handId;
      unawaited(_probe(next.tableId, e.handId!));
    }
    _resolve();
  }

  Future<void> _probe(String tableId, String handId) async {
    EventEnvelope? snap;
    try {
      snap = await _fetch(tableId);
    } catch (e) {
      _record(
        SyncCheck(
          handId: handId,
          stateVersion: _latest?.stateVersion ?? 0,
          verdict: SyncVerdict.skipped,
          detail: <String>['Resync falhou: $e'],
        ),
      );
      return;
    }
    if (snap == null || snap.payload is! TableSnapshotPayload) {
      _record(
        SyncCheck(
          handId: handId,
          stateVersion: _latest?.stateVersion ?? 0,
          verdict: SyncVerdict.skipped,
          detail: const <String>['Resync sem snapshot (NOT_SEATED?)'],
        ),
      );
      return;
    }
    // Uma sonda por vez: a anterior que ainda esperava a versão é descartada como `skipped`.
    final old = _pending;
    if (old != null) _skip(old, 'substituída por outra sonda');
    _pending = _Pending(handId, snap);
    _resolve();
  }

  /// Compara quando o cache chega exatamente à versão do snapshot (os eventos ≤ V podem chegar
  /// depois do ack, `03` M2-T6). Se o cache já passou dela, não dá para comparar.
  void _resolve() {
    final p = _pending;
    final s = _latest;
    if (p == null) return;
    final server = p.snapshot;
    if (s == null || s.tableId != server.tableId) {
      _pending = null;
      _skip(p, 'saiu da mesa antes de comparar');
      return;
    }
    if (s.stateVersion < server.stateVersion) {
      return; // espera os eventos que faltam
    }
    _pending = null;
    if (s.stateVersion > server.stateVersion) {
      _skip(p, 'cache em v=${s.stateVersion} passou do snapshot');
      return;
    }
    final diff = diffWithServer(s, server);
    _record(
      SyncCheck(
        handId: p.handId,
        stateVersion: server.stateVersion,
        verdict: diff.isEmpty ? SyncVerdict.ok : SyncVerdict.desync,
        detail: diff,
      ),
    );
  }

  void _skip(_Pending p, String why) => _record(
    SyncCheck(
      handId: p.handId,
      stateVersion: p.snapshot.stateVersion,
      verdict: SyncVerdict.skipped,
      detail: <String>[why],
    ),
  );

  void _record(SyncCheck c) {
    _checks.add(c);
    _log('[sync] ${c.toLine()}');
    notifyListeners();
  }

  /// Relatório para colar no `docs/qa/m3-playtest.md` (o selo da mesa copia este texto).
  String report() {
    final b = StringBuffer()
      ..writeln(
        'SYNC ok=$ok desync=$desync skipped=$skipped '
        '(mãos sondadas: ${_checks.length})',
      );
    if (_checks.isNotEmpty) b.writeln('última mão: ${_checks.last.handId}');
    for (final c in _checks) {
      if (c.verdict != SyncVerdict.ok) b.writeln(c.toLine());
    }
    return b.toString();
  }
}

final class _Pending {
  _Pending(this.handId, this.snapshot);
  final String handId;
  final EventEnvelope snapshot;
}

/// Diferenças entre o cache e o snapshot do servidor na mesma versão: `handId`, `stateVersion` e o
/// payload inteiro. `serverTime` fica de fora (é o relógio de quando o servidor montou o snapshot).
/// A escolha da própria carta não sai em evento: entra como no `table_replay_test.dart`.
List<String> diffWithServer(TableState local, EventEnvelope server) {
  final snap = server.payload as TableSnapshotPayload;
  var s = local;
  final choice = snap.reveal?.yourChoice?.slot;
  if (choice != null) s = recordRevealChoice(s, choice);
  final mine = s.toSnapshotEnvelope().toJson()..remove('serverTime');
  final theirs = server.toJson()..remove('serverTime');
  return _diff(_plain(mine), _plain(theirs), r'$');
}

/// JSON "puro" (mapas e listas comuns), para comparar por valor.
Object? _plain(Object? json) => jsonDecode(jsonEncode(json));

List<String> _diff(Object? a, Object? b, String path) {
  if (a is Map<String, dynamic> && b is Map<String, dynamic>) {
    return <String>[
      for (final k in <String>{...a.keys, ...b.keys})
        ..._diff(a[k], b[k], '$path.$k'),
    ];
  }
  if (a is List<dynamic> && b is List<dynamic>) {
    if (a.length != b.length) {
      return <String>['$path: cliente $a | servidor $b'];
    }
    return <String>[
      for (var i = 0; i < a.length; i++) ..._diff(a[i], b[i], '$path[$i]'),
    ];
  }
  return a == b
      ? const <String>[]
      : <String>['$path: cliente $a | servidor $b'];
}
