/// Ordem dos eventos da mesa (docs/03 §3.2; teste MOB-01).
///
/// Regra do contrato: `v == last+1` → aplica; `v ≤ last` → ignora; `v > last+1` → `Resync`.
/// O `TableSnapshot` é o estado inteiro (chega ao conectar e no ack do `Resync`) e repõe a base.
///
/// Esta classe só decide a ordem: não lê payload nem calcula nada de jogo (`AGENTS.md` §4, regra 1).
/// Eventos que chegam adiantados ficam num buffer curto; se o snapshot do `Resync` os alcançar, os
/// que vierem depois dele são aplicados em seguida, e os já cobertos por ele são descartados.
library;

import 'dart:collection';

import '../../contracts/contracts.dart';

/// Quantos eventos adiantados o buffer guarda. Passou disso, esvazia: o snapshot cobre tudo.
const int kSequencerBufferLimit = 256;

/// Resultado de [EventSequencer.offer].
class SequencerResult {
  const SequencerResult(this.apply, {this.resyncTableId});

  static const SequencerResult none = SequencerResult(<EventEnvelope>[]);

  /// Eventos a aplicar, nesta ordem (versões contíguas, ou um snapshot seguido delas).
  final List<EventEnvelope> apply;

  /// Mesa para a qual pedir `Resync`, ou `null`.
  final String? resyncTableId;

  bool get needsResync => resyncTableId != null;
}

class EventSequencer {
  String? _tableId;
  int? _last;
  final SplayTreeMap<int, EventEnvelope> _ahead =
      SplayTreeMap<int, EventEnvelope>();

  /// Mesa atual: a do último `TableSnapshot` aplicado ou a dos eventos à espera dele.
  String? get tableId => _tableId;

  /// `stateVersion` do último evento aplicado, ou `null` sem base (sem snapshot desta mesa).
  int? get lastVersion => _last;

  /// Eventos adiantados à espera do `Resync`.
  int get bufferedCount => _ahead.length;

  /// Decide o que fazer com um evento de mesa (`stateVersion > 0`).
  SequencerResult offer(EventEnvelope e) {
    if (e.payload is TableSnapshotPayload) return _snapshot(e);

    if (e.tableId != _tableId) _rebase(e.tableId, null);
    final last = _last;
    if (last == null) {
      // Sem base para esta mesa (ex.: acabou de sentar e o snapshot ainda não chegou).
      _buffer(e);
      return SequencerResult(const <EventEnvelope>[], resyncTableId: e.tableId);
    }
    if (e.stateVersion <= last) return SequencerResult.none;
    if (e.stateVersion == last + 1) {
      _last = e.stateVersion;
      return SequencerResult(<EventEnvelope>[e, ..._drain()]);
    }
    _buffer(e);
    return SequencerResult(const <EventEnvelope>[], resyncTableId: e.tableId);
  }

  /// Um evento chegou ilegível (payload fora do contrato). Não dá para aplicar: pede `Resync`
  /// da mesa atual, se houver.
  SequencerResult invalid() => _tableId == null
      ? SequencerResult.none
      : SequencerResult(const <EventEnvelope>[], resyncTableId: _tableId);

  /// Esquece a mesa (ex.: `Resync` respondeu `NOT_SEATED`).
  void reset() => _rebase(null, null);

  SequencerResult _snapshot(EventEnvelope e) {
    final last = _last;
    if (e.tableId == _tableId && last != null && e.stateVersion < last) {
      // Snapshot mais velho que o que já foi aplicado (ack atrasado): o estado atual é mais novo.
      return SequencerResult.none;
    }
    if (e.tableId != _tableId) _rebase(e.tableId, null);
    _last = e.stateVersion;
    final out = <EventEnvelope>[e, ..._drain()];
    // Ainda há buraco depois do snapshot: só outro `Resync` resolve.
    return SequencerResult(
      out,
      resyncTableId: _ahead.isEmpty ? null : _tableId,
    );
  }

  List<EventEnvelope> _drain() {
    final out = <EventEnvelope>[];
    var next = _last!;
    while (_ahead.isNotEmpty) {
      final first = _ahead.firstKey()!;
      if (first <= next) {
        _ahead.remove(first);
      } else if (first == next + 1) {
        out.add(_ahead.remove(first)!);
        next = first;
      } else {
        break;
      }
    }
    _last = next;
    return out;
  }

  void _buffer(EventEnvelope e) {
    if (_ahead.length >= kSequencerBufferLimit) _ahead.clear();
    _ahead.putIfAbsent(e.stateVersion, () => e);
  }

  void _rebase(String? tableId, int? last) {
    _ahead.clear();
    _tableId = tableId;
    _last = last;
  }
}
