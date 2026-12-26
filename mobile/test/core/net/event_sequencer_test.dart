import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/net/event_sequencer.dart';

import '../../support/hub_fakes.dart';

EventEnvelope ev(int v, {String table = 'tbl_a'}) =>
    EventEnvelope.fromJson(eventFrame(v, tableId: table));

EventEnvelope snap(int v, {String table = 'tbl_a'}) =>
    EventEnvelope.fromJson(snapshotFrame(v, tableId: table));

List<int> vs(SequencerResult r) => r.apply.map((e) => e.stateVersion).toList();

/// MOB-01 (docs/04): `v == last+1` aplica, `v ≤ last` ignora, gap → `Resync` (docs/03 §3.2).
void main() {
  late EventSequencer s;

  setUp(() {
    s = EventSequencer();
    expect(vs(s.offer(snap(5))), <int>[5]);
  });

  test('v == last+1 aplica', () {
    final r = s.offer(ev(6));
    expect(vs(r), <int>[6]);
    expect(r.needsResync, isFalse);
    expect(s.lastVersion, 6);
  });

  test('v ≤ last ignora sem pedir Resync', () {
    for (final v in <int>[5, 4, 1]) {
      final r = s.offer(ev(v));
      expect(r.apply, isEmpty);
      expect(r.needsResync, isFalse);
    }
    expect(s.lastVersion, 5);
  });

  test('v > last+1 guarda e pede Resync da mesa', () {
    final r = s.offer(ev(7));
    expect(r.apply, isEmpty);
    expect(r.resyncTableId, 'tbl_a');
    expect(s.bufferedCount, 1);
    expect(s.lastVersion, 5);
  });

  test('o buraco preenchido libera o buffer em ordem', () {
    s.offer(ev(8));
    s.offer(ev(7));
    expect(vs(s.offer(ev(6))), <int>[6, 7, 8]);
    expect(s.bufferedCount, 0);
  });

  test('snapshot descarta o que cobre e aplica o resto do buffer', () {
    s
      ..offer(ev(7))
      ..offer(ev(8))
      ..offer(ev(9));
    final r = s.offer(snap(8));
    expect(vs(r), <int>[8, 9]);
    expect(r.needsResync, isFalse);
    expect(s.lastVersion, 9);
  });

  test('snapshot que não fecha o buraco pede outro Resync', () {
    s
      ..offer(ev(7))
      ..offer(ev(12));
    final r = s.offer(snap(7));
    expect(vs(r), <int>[7]);
    expect(r.resyncTableId, 'tbl_a');
  });

  test('snapshot velho é ignorado; igual é reaplicado', () {
    s.offer(ev(6));
    expect(s.offer(snap(5)).apply, isEmpty);
    expect(vs(s.offer(snap(6))), <int>[6]);
  });

  test(
    'sem base: guarda e pede Resync; o snapshot aplica o que vier depois',
    () {
      final fresh = EventSequencer();
      final r = fresh.offer(ev(3, table: 'tbl_b'));
      expect(r.resyncTableId, 'tbl_b');
      fresh.offer(ev(4, table: 'tbl_b'));
      expect(vs(fresh.offer(snap(3, table: 'tbl_b'))), <int>[3, 4]);
    },
  );

  test('outra mesa limpa o buffer da anterior', () {
    s.offer(ev(9)); // buffer da tbl_a
    expect(vs(s.offer(snap(1, table: 'tbl_b'))), <int>[1]);
    expect(s.bufferedCount, 0);
    expect(s.tableId, 'tbl_b');
    expect(vs(s.offer(ev(2, table: 'tbl_b'))), <int>[2]);
  });

  test('invalid pede Resync só se há mesa', () {
    expect(s.invalid().resyncTableId, 'tbl_a');
    expect(EventSequencer().invalid().needsResync, isFalse);
  });

  test('reset esquece tudo', () {
    s.offer(ev(9));
    s.reset();
    expect(s.tableId, isNull);
    expect(s.lastVersion, isNull);
    expect(s.bufferedCount, 0);
  });

  test('buffer tem limite', () {
    for (var v = 7; v < 7 + kSequencerBufferLimit + 10; v++) {
      s.offer(ev(v));
    }
    expect(s.bufferedCount, lessThanOrEqualTo(kSequencerBufferLimit));
  });
}
