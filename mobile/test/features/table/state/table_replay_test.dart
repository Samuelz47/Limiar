import 'dart:async';

import 'package:fake_async/fake_async.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';

import '../../../support/hub_fakes.dart';

/// DoD da M3-T5: cada fixture da M2-T11 (`backend/tests/fixtures/frames`, uma visão de um assento)
/// reproduzida evento a evento sobre o primeiro `TableSnapshot` chega a um estado igual ao snapshot
/// final (o `ack:Resync` da última linha). Também confere os pontos do meio em que o servidor mandou
/// outro snapshot na mesma versão já aplicada (reconexão da 19 e da 20, `Resync` da 20).
void main() {
  final files = fixtureFiles();

  test('as 20 fixtures existem', () => expect(files, hasLength(20)));

  for (final file in files) {
    final name = file.uri.pathSegments.last;
    test('$name: replay chega ao snapshot final', () {
      final lines = fixtureLines(file);
      TableState? state;
      var checkpoints = 0;

      for (final line in lines) {
        final kind = line['kind'] as String;
        final frame = line['frame'] as Map<String, dynamic>;
        final where = '$name seq=${line['seq']}';
        final EventEnvelope env = kind == 'ack:Resync'
            ? ResyncAck.fromJson(frame).payload!
            : EventEnvelope.fromJson(frame);
        if (env.stateVersion == 0) continue; // evento de conexão

        if (env.payload is TableSnapshotPayload) {
          if (state != null && state.stateVersion == env.stateVersion) {
            _expectSameAsServer(state, env, where);
            checkpoints++;
          } else {
            expect(state, isNull, reason: '$where: snapshot fora de ponto');
          }
          if (kind == 'ack:Resync') continue; // o estado já é igual ao ack
        } else {
          expect(state, isNotNull, reason: '$where: evento sem snapshot');
          expect(env.stateVersion, state!.stateVersion + 1, reason: where);
        }
        state = reduceTable(state, env);
        expect(state!.stateVersion, env.stateVersion, reason: where);
      }

      expect(lines.last['kind'], 'ack:Resync');
      expect(checkpoints, greaterThanOrEqualTo(1), reason: name);
    });
  }

  _payoutTests();
}

/// Snapshot final (o `ack:Resync`) da fixture que começa com [prefix].
EventEnvelope _finalSnapshot(String prefix) => ResyncAck.fromJson(
  fixtureLines(
        fixtureFiles().singleWhere(
          (f) => f.uri.pathSegments.last.startsWith(prefix),
        ),
      ).last['frame']
      as Map<String, dynamic>,
).payload!;

/// `Showdown` → `Payout` no `payoutAt`, pelo relógio do servidor (`docs/03` §3.6, regra 8).
void _payoutTests() {
  group('payoutAt', () {
    /// Roda [body] com o store ligado a um relógio que só anda por `tick`.
    void run(
      int startMs,
      void Function(
        void Function(EventEnvelope) add,
        void Function(int ms) tick,
        TableState? Function() read,
        FakeAsync async,
        ProviderContainer container,
      )
      body,
    ) {
      fakeAsync((async) {
        var now = startMs;
        final events = StreamController<EventEnvelope>.broadcast(sync: true);
        final container = ProviderContainer(
          overrides: [
            tableEventsProvider.overrideWithValue(events.stream),
            serverClockProvider.overrideWithValue(
              ServerClock(localNow: () => now),
            ),
          ],
        );
        container.listen(tableStoreProvider, (_, __) {});
        void tick(int ms) {
          for (var left = ms; left > 0; left -= 50) {
            final step = left < 50 ? left : 50;
            now += step;
            async.elapse(Duration(milliseconds: step));
          }
        }

        body(
          events.add,
          tick,
          () => container.read(tableStoreProvider),
          async,
          container,
        );
        container.dispose();
        unawaited(events.close());
        async.flushMicrotasks();
      });
    }

    test('reconexão durante o showdown passa a Payout no payoutAt', () {
      final snapshot = _finalSnapshot('03-');
      final view = snapshot.payload as TableSnapshotPayload;
      expect(view.phase, TablePhases.showdown);
      final ending = view.ending!;
      final wait = ending.payoutAt - snapshot.serverTime;
      expect(wait, 3000);

      run(snapshot.serverTime, (add, tick, read, async, _) {
        add(snapshot);
        expect(read()!.view.phase, TablePhases.showdown);
        expect(read()!.nextHandAt, ending.nextHandAt);
        tick(wait - 1);
        expect(read()!.view.phase, TablePhases.showdown);
        tick(1);
        expect(read()!.view.phase, TablePhases.payout);
        expect(read()!.view.ending, ending);
        expect(async.pendingTimers, isEmpty);
      });
    });

    test('ao vivo: o HandEnded agenda a mesma passagem, sem evento novo', () {
      final snapshot = _finalSnapshot('03-');
      final file = fixtureFiles().singleWhere(
        (f) => f.uri.pathSegments.last.startsWith('03-'),
      );
      run(snapshot.serverTime, (add, tick, read, async, _) {
        for (final line in fixtureLines(file)) {
          if (line['kind'] != 'event') continue;
          add(EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>));
        }
        expect(read()!.view.phase, TablePhases.showdown);
        final version = read()!.stateVersion;
        tick(3000);
        expect(read()!.view.phase, TablePhases.payout);
        expect(read()!.stateVersion, version);
      });
    });

    test('payoutAt já passado: Payout na hora, sem timer', () {
      final snapshot = _finalSnapshot('03-');
      // O relógio do aparelho já está além do payoutAt quando o snapshot é aplicado.
      run(snapshot.serverTime + 4000, (add, tick, read, async, _) {
        add(snapshot);
        expect(read()!.view.phase, TablePhases.payout);
        expect(async.pendingTimers, isEmpty);
      });
    });

    test('esquecer a mesa cancela a espera', () {
      final snapshot = _finalSnapshot('03-');
      run(snapshot.serverTime, (add, tick, read, async, container) {
        add(snapshot);
        expect(async.pendingTimers, isNotEmpty);
        container.read(tableStoreProvider.notifier).clear();
        expect(async.pendingTimers, isEmpty);
      });
    });
  });
}

/// Igualdade estrutural com o snapshot do servidor. A escolha da própria carta não sai em evento
/// (`PlayerReady` não diz qual): o app a conhece porque foi ele que mandou o `ChooseReveal`.
void _expectSameAsServer(TableState state, EventEnvelope server, String where) {
  final snap = server.payload as TableSnapshotPayload;
  var s = state;
  final choice = snap.reveal?.yourChoice?.slot;
  if (choice != null) s = recordRevealChoice(s, choice);
  final mine = s.toSnapshotEnvelope();
  final diff = _diff(mine.toJson(), server.toJson(), r'$');
  expect(diff, isEmpty, reason: '$where:\n${diff.join('\n')}');
  expect(mine, server, reason: where);
}

List<String> _diff(Object? a, Object? b, String path) {
  if (a is Map<String, dynamic> && b is Map<String, dynamic>) {
    return <String>[
      for (final k in <String>{...a.keys, ...b.keys})
        ..._diff(a[k], b[k], '$path.$k'),
    ];
  }
  if (a is List<dynamic> && b is List<dynamic>) {
    if (a.length != b.length) {
      return <String>['$path: cliente $a\n   servidor $b'];
    }
    return <String>[
      for (var i = 0; i < a.length; i++) ..._diff(a[i], b[i], '$path[$i]'),
    ];
  }
  return a == b ? const <String>[] : <String>['$path: cliente $a, servidor $b'];
}
