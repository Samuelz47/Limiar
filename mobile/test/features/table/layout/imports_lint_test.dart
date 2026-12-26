import 'package:flutter_test/flutter_test.dart';

import '../../../support/table_harness.dart';

/// MOB-07 (parte estática): `features/table` não importa nada com nome `rank`, `pot` ou
/// `evaluator` (`docs/04` B5), e o cliente não tem cálculo de vencedor.
void main() {
  final files = dartFilesUnder('lib/features/table');
  final banned = RegExp(r'(rank|pot|evaluator)', caseSensitive: false);
  final importLine = RegExp(r'''^\s*(import|export)\s+['"]([^'"]+)['"]''');

  test('há arquivos para varrer', () => expect(files, isNotEmpty));

  test('nenhum import/export de features/table tem rank, pot ou evaluator', () {
    final offenders = <String>[];
    for (final f in files) {
      for (final line in f.readAsLinesSync()) {
        final m = importLine.firstMatch(line);
        if (m != null && banned.hasMatch(m.group(2)!)) {
          offenders.add('${f.path}: $line');
        }
      }
    }
    expect(offenders, isEmpty);
  });

  test(
    'nenhum arquivo de features/table tem rank, pot ou evaluator no nome',
    () {
      final names = files
          .map((f) => f.uri.pathSegments.last)
          .where(banned.hasMatch)
          .toList();
      expect(names, isEmpty);
    },
  );

  test('o layout não decide vencedor, estouro nem pote', () {
    final layout = files.where((f) => f.path.contains('/layout/'));
    // palavras que só aparecem em quem calcula resultado
    final calc = RegExp(
      r'\b(winner|vencedor|busted|estour|evaluate|ranking)\b',
      caseSensitive: false,
    );
    final hits = <String>[];
    for (final f in layout) {
      var i = 0;
      for (final line in f.readAsLinesSync()) {
        i++;
        final code = line
            .split('//')
            .first; // comentários explicam a regra, não a calculam
        if (calc.hasMatch(code)) hits.add('${f.path}:$i: $line');
      }
    }
    expect(hits, isEmpty);
  });
}
