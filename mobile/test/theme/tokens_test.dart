import 'dart:ui' show Color;

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/theme.dart';
import 'package:limiar/core/pixel/pixel_panel.dart';

import '../support/contrast.dart';
import '../support/docs.dart';

Color _hex(String h) => Color(0xFF000000 | int.parse(h, radix: 16));

void main() {
  final doc = readDoc05();

  group('tokens batem com a tabela de docs/05 §2.1 (a tabela é a fonte)', () {
    final section = docSection(doc, '### 2.1 Cores', '### 2.2');
    final rows =
        RegExp(r'^\| `(\w+)` \| `#([0-9A-Fa-f]{6})` \|', multiLine: true)
            .allMatches(section)
            .map((m) => MapEntry(m.group(1)!, _hex(m.group(2)!)))
            .toList();

    test('o doc tem 24 tokens e o código tem os mesmos 24', () {
      expect(rows, hasLength(24));
      expect(LimiarColors.byName.keys.toSet(), rows.map((e) => e.key).toSet());
    });

    for (final row in rows) {
      test(row.key, () {
        expect(LimiarColors.byName[row.key], row.value);
      });
    }

    test('todas as cores são opacas', () {
      for (final c in LimiarColors.byName.values) {
        expect(c.a, 1.0);
      }
    });
  });

  group('temas de mesa batem com docs/05 §2.2', () {
    final section = docSection(doc, '### 2.2 Temas', '### 2.3');
    final rows = RegExp(
      r'^\| `(theme_\w+)`[^|]*\| `#(\w{6})` \| `#(\w{6})` \| `#(\w{6})` \| `#(\w{6})` \|',
      multiLine: true,
    ).allMatches(section).toList();

    test('os 4 temas existem, na ordem do doc', () {
      expect(rows.map((m) => m.group(1)), [
        'theme_graphite',
        'theme_night_neon',
        'theme_copper',
        'theme_aurora',
      ]);
      expect(TableThemeData.all.map((t) => t.sku), rows.map((m) => m.group(1)));
    });

    test('cores de cada tema', () {
      for (final m in rows) {
        final t = TableThemeData.bySku(m.group(1)!);
        expect(t.sku, m.group(1));
        expect(t.deep, _hex(m.group(2)!), reason: '${t.sku} deep');
        expect(t.mid, _hex(m.group(3)!), reason: '${t.sku} mid');
        expect(t.hi, _hex(m.group(4)!), reason: '${t.sku} hi');
        expect(t.borderTint, _hex(m.group(5)!), reason: '${t.sku} borda');
      }
    });

    test('o tema padrão usa os tokens felt900/800/700/500', () {
      expect(TableThemeData.graphite.deep, LimiarColors.felt900);
      expect(TableThemeData.graphite.mid, LimiarColors.felt800);
      expect(TableThemeData.graphite.hi, LimiarColors.felt700);
      expect(TableThemeData.graphite.borderTint, LimiarColors.felt500);
    });

    test('SKU desconhecido cai no padrão', () {
      expect(TableThemeData.bySku('theme_nao_existe'), TableThemeData.graphite);
    });
  });

  group('contraste (docs/05 §2.1, "Regras")', () {
    // (texto, fundo, mínimo). 7:1 e 4,5:1 são as regras escritas no doc.
    final pairs = <(String, Color, Color, double)>[
      ('text100 / felt900', LimiarColors.text100, LimiarColors.felt900, 7),
      (
        'text100 / graphite800',
        LimiarColors.text100,
        LimiarColors.graphite800,
        7,
      ),
      (
        'gold500 / graphite800',
        LimiarColors.gold500,
        LimiarColors.graphite800,
        4.5,
      ),
      // pares dos usos listados na tabela que o doc não cobre em regra, mas AA vale (§1)
      ('text100 / felt800', LimiarColors.text100, LimiarColors.felt800, 7),
      ('text100 / felt700', LimiarColors.text100, LimiarColors.felt700, 7),
      ('text300 / felt900', LimiarColors.text300, LimiarColors.felt900, 4.5),
      (
        'text300 / graphite800',
        LimiarColors.text300,
        LimiarColors.graphite800,
        4.5,
      ),
      ('gold500 / felt900', LimiarColors.gold500, LimiarColors.felt900, 4.5),
      ('amber500 / felt900', LimiarColors.amber500, LimiarColors.felt900, 4.5),
      (
        'amber500 / graphite800',
        LimiarColors.amber500,
        LimiarColors.graphite800,
        4.5,
      ),
      ('jade400 / felt900', LimiarColors.jade400, LimiarColors.felt900, 4.5),
      ('cardInk / paper100', LimiarColors.cardInk, LimiarColors.paper100, 7),
      (
        'text100 / crimson500',
        LimiarColors.text100,
        LimiarColors.crimson500,
        4.5,
      ),
    ];
    for (final (name, fg, bg, min) in pairs) {
      test('$name ≥ $min:1', () {
        expect(contrastRatio(fg, bg), greaterThanOrEqualTo(min));
      });
    }

    // Usos do doc que NÃO chegam a AA para texto normal e foram aprovados pelo PO (D-037, docs/05
    // §2.1). O piso é 3:1 e vale "nunca só cor" (ícone e texto junto).
    final largeTextOnly = <(String, Color, Color)>[
      (
        'crimson300 / felt900 ("texto de perigo")',
        LimiarColors.crimson300,
        LimiarColors.felt900,
      ),
      (
        'crimson300 / graphite800',
        LimiarColors.crimson300,
        LimiarColors.graphite800,
      ),
      (
        'paper300 / crimson500 ("texto sobre carmesim")',
        LimiarColors.paper300,
        LimiarColors.crimson500,
      ),
    ];
    for (final (name, fg, bg) in largeTextOnly) {
      test('$name ≥ 3:1 (só texto grande)', () {
        final r = contrastRatio(fg, bg);
        expect(r, greaterThanOrEqualTo(3.0));
        expect(
          r,
          lessThan(4.5),
          reason: 'se passou de 4,5, tire o par da exceção D-037',
        );
      });
    }

    test(
      'PixelPanelStyle.onFill passa AA sobre o miolo (exceto desabilitado)',
      () {
        const styles = <String, PixelPanelStyle>{
          'surface': PixelPanelStyle.surface,
          'sheet': PixelPanelStyle.sheet,
          'button': PixelPanelStyle.button,
          'primary': PixelPanelStyle.primary,
          'danger': PixelPanelStyle.danger,
          'positive': PixelPanelStyle.positive,
        };
        styles.forEach((name, s) {
          expect(
            contrastRatio(s.onFill, s.fill),
            greaterThanOrEqualTo(4.5),
            reason: name,
          );
        });
      },
    );
  });

  test('espaçamento em múltiplos de 2 ap (docs/05 §2.4)', () {
    expect(
      [Spacing.s1, Spacing.s2, Spacing.s3, Spacing.s4, Spacing.s6],
      [2, 4, 6, 8, 12],
    );
    expect(kMinTouchTargetDp, 48);
  });
}
