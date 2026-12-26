import 'dart:async';
import 'dart:io';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/state/sync_probe.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/hub_fakes.dart';

/// M3-T15: a sonda de sincronia do playtest dá `ok` nas 20 fixtures da M2-T11 (cada uma termina em
/// `HandEnded` + `ack:Resync`, o mesmo caminho que a sonda faz no aparelho) e aponta a diferença
/// quando o cache diverge.
void main() {
  /// Reproduz a fixture no store; a sonda pede o snapshot no `HandEnded` e recebe o `ack:Resync`
  /// final. [tamper] mexe no estado local antes de entregar ao probe.
  Future<SyncProbe> replay(
    List<Map<String, dynamic>> lines, {
    TableState? Function(TableState?)? tamper,
    bool ackArrivesEarly = false,
  }) async {
    final ack = ResyncAck.fromJson(lines.last['frame'] as Map<String, dynamic>)
        .payload!;
    final fetched = Completer<EventEnvelope?>();
    if (ackArrivesEarly) fetched.complete(ack);
    final logs = <String>[];
    final probe = SyncProbe(fetch: (_) => fetched.future, log: logs.add);

    TableState? state;
    for (final line in lines) {
      if (line['kind'] != 'event') continue;
      final env = EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>);
      if (env.stateVersion == 0) continue;
      final prev = state;
      state = reduceTable(state, env);
      if (tamper != null && env.payload is HandEndedPayload) {
        state = tamper(state);
      }
      probe.onState(prev, state);
      await Future<void>.delayed(Duration.zero);
    }
    if (!fetched.isCompleted) fetched.complete(ack);
    await Future<void>.delayed(Duration.zero);
    probe.onState(state, state);
    return probe;
  }

  for (final file in fixtureFiles()) {
    final name = file.uri.pathSegments.last;
    test('$name: sonda dá ok no fim da mão', () async {
      final probe = await replay(fixtureLines(file));
      expect(probe.desync, 0, reason: probe.report());
      expect(probe.skipped, 0, reason: probe.report());
      expect(probe.ok, greaterThanOrEqualTo(1), reason: probe.report());
    });
  }

  final sample = File('${framesDir.path}/05-raise.jsonl');

  test('stack local diferente do servidor → DESYNC com o caminho', () async {
    final probe = await replay(
      fixtureLines(sample),
      tamper: (s) => s!.copyWith(
        view: s.view.copyWith(
          seats: [
            for (final seat in s.view.seats)
              seat.seat == s.yourSeat
                  ? seat.copyWith(stack: (seat.stack ?? 0) + 1)
                  : seat,
          ],
        ),
      ),
    );
    expect(probe.desync, 1);
    expect(probe.report(), contains('DESYNC'));
    expect(probe.report(), contains('.stack: cliente'));
    expect(probe.report(), contains('última mão: '));
  });

  test(
    'a resposta chega antes dos eventos que faltam: espera a versão',
    () async {
      final probe = await replay(fixtureLines(sample), ackArrivesEarly: true);
      expect(probe.ok, 1, reason: probe.report());
    },
  );

  test('a mesa passou da versão do snapshot → skipped, não desync', () async {
    final lines = fixtureLines(sample);
    final ack = ResyncAck.fromJson(lines.last['frame'] as Map<String, dynamic>)
        .payload!;
    final probe = SyncProbe(
      fetch: (_) async => EventEnvelope.fromJson(
        cloneJson(ack.toJson())..['stateVersion'] = ack.stateVersion - 1,
      ),
      log: (_) {},
    );
    TableState? state;
    for (final line in lines.where((l) => l['kind'] == 'event')) {
      final env = EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>);
      if (env.stateVersion == 0) continue;
      final prev = state;
      state = reduceTable(state, env);
      probe.onState(prev, state);
      await Future<void>.delayed(Duration.zero);
    }
    await Future<void>.delayed(Duration.zero);
    expect(probe.desync, 0);
    expect(probe.skipped, 1);
  });

  test('Resync falhou → skipped', () async {
    final probe = SyncProbe(
      fetch: (_) async => throw StateError('caiu'),
      log: (_) {},
    );
    TableState? state;
    for (final line in fixtureLines(
      sample,
    ).where((l) => l['kind'] == 'event')) {
      final env = EventEnvelope.fromJson(line['frame'] as Map<String, dynamic>);
      if (env.stateVersion == 0) continue;
      final prev = state;
      state = reduceTable(state, env);
      probe.onState(prev, state);
    }
    await Future<void>.delayed(Duration.zero);
    expect(probe.skipped, 1);
    expect(probe.report(), contains('Resync falhou'));
  });

  test('desligada por padrão (sem SYNC_PROBE=true)', () {
    expect(kSyncProbeEnabled, isFalse);
  });

  testWidgets('selo mostra a contagem e fica vermelho no desync', (t) async {
    final probe = (await t.runAsync(
      () => replay(
        fixtureLines(sample),
        tamper: (s) => s!.copyWith(handId: 'outra'),
      ),
    ))!;
    await t.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: SyncProbeBadge(probe: probe),
      ),
    );
    expect(find.text('SYNC ✓0 ✗1 ~0'), findsOneWidget);
    final box = t.widget<ColoredBox>(find.byType(ColoredBox));
    expect(box.color, const Color(0xCCB0182B));
  });
}
