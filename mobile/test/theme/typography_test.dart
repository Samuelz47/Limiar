import 'dart:io';

import 'package:flutter/painting.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/theme.dart';

import '../support/docs.dart';

void main() {
  group('estilos batem com docs/05 §2.3', () {
    final section = docSection(
      readDoc05(),
      '### 2.3 Tipografia',
      '**Números do jogo**',
    );
    final rows = RegExp(
      r'^\| `(\w+)` \| (Pixelify Sans|Silkscreen) \| (\d+) \| (\d+) \|',
      multiLine: true,
    ).allMatches(section).toList();

    test('os 7 estilos do doc existem no código', () {
      expect(rows, hasLength(7));
      expect(
        LimiarText.byName.keys.toSet(),
        rows.map((m) => m.group(1)).toSet(),
      );
    });

    for (final m in rows) {
      test(m.group(1)!, () {
        final style = LimiarText.byName[m.group(1)]!;
        final family = m.group(2) == 'Pixelify Sans'
            ? LimiarFonts.pixelify
            : LimiarFonts.silkscreen;
        expect(style.fontFamily, family);
        expect(style.fontSize, double.parse(m.group(3)!));
        expect(
          style.fontWeight,
          FontWeight.values[int.parse(m.group(4)!) ~/ 100 - 1],
        );
        if (family == LimiarFonts.pixelify) {
          expect(style.fontVariations, [
            FontVariation('wght', double.parse(m.group(4)!)),
          ]);
        }
      });
    }

    test('nenhum texto abaixo de 12 dp (mínimo absoluto)', () {
      for (final s in LimiarText.byName.values) {
        expect(s.fontSize, greaterThanOrEqualTo(12));
      }
    });
  });

  group('sem ligadura fi (P-212)', () {
    test('todo estilo desliga `liga`', () {
      for (final e in LimiarText.byName.entries) {
        expect(
          e.value.fontFeatures,
          contains(const FontFeature.disable('liga')),
          reason: e.key,
        );
      }
    });

    test('todo estilo declarado entra em byName (e no teste acima)', () {
      final source = File('lib/app/theme/typography.dart').readAsStringSync();
      final declared = RegExp(
        r'static\s+(?:final\s+|const\s+)?TextStyle\s+(?:get\s+)?([a-z]\w*)\s*(?:=|;)',
      ).allMatches(source).map((m) => m.group(1)!).toSet();
      expect(declared, LimiarText.byName.keys.toSet());
    });

    test('só typography.dart escolhe a família das fontes', () {
      final others = Directory('lib')
          .listSync(recursive: true)
          .whereType<File>()
          .where((f) => f.path.endsWith('.dart'))
          .where((f) => !f.path.endsWith('typography.dart'))
          .where(
            (f) =>
                f.readAsStringSync().contains(RegExp('fontFamily|LimiarFonts')),
          )
          .map((f) => f.path);
      expect(others, isEmpty);
    });
  });

  group('fontes empacotadas', () {
    final pubspec = File('pubspec.yaml').readAsStringSync();

    test('as 3 famílias estão no pubspec e os arquivos existem', () {
      expect(pubspec, contains('family: ${LimiarFonts.pixelify}'));
      expect(pubspec, contains('family: ${LimiarFonts.silkscreen}'));
      final assets = RegExp(r'asset: (assets/fonts/\S+\.ttf)')
          .allMatches(pubspec)
          .map((m) => m.group(1)!)
          .toList();
      expect(assets, hasLength(3));
      for (final a in assets) {
        expect(File(a).existsSync(), isTrue, reason: a);
      }
    });

    test('licença OFL de cada fonte acompanha os arquivos', () {
      expect(File('assets/fonts/OFL-PixelifySans.txt').existsSync(), isTrue);
      expect(File('assets/fonts/OFL-Silkscreen.txt').existsSync(), isTrue);
    });

    test('sem download em runtime: nenhuma dependência google_fonts', () {
      expect(pubspec, isNot(contains('google_fonts')));
    });
  });
}
