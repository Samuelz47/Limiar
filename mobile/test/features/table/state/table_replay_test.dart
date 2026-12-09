import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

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
