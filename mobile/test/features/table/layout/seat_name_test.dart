import 'dart:io';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/layout/seat_name.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/table_harness.dart';

/// Palavras do gerador de nomes do servidor (`DisplayNames`), lidas do código dele: se a lista
/// mudar e dois começos colidirem, este teste falha.
List<String> serverWords(String array) {
  final source = File(
    '../backend/src/Limiar.Server/Auth/GuestAuthService.cs',
  ).readAsStringSync();
  final body = RegExp('string\\[\\] $array =\\s*\\[(.*?)\\];', dotAll: true)
      .firstMatch(source)![1]!;
  return RegExp('"(.*?)"').allMatches(body).map((m) => m[1]!).toList();
}

TableState named(List<String> names) {
  final base = withPlayers(hitOrStayState(), 6);
  final seats = List<SeatDto>.of(base.view.seats);
  var next = 0;
  for (var i = 0; i < seats.length; i++) {
    if (i == base.yourSeat) continue;
    seats[i] = SeatDto.fromJson(<String, dynamic>{
      ...seats[i].toJson(),
      'displayName': names[next++],
    });
  }
  return base.copyWith(view: base.view.copyWith(seats: seats));
}

void main() {
  setUpAll(loadAppFonts);

  group('seatNameLabel (P-544)', () {
    bool never(String _) => false;

    test('o que cabe fica inteiro', () {
      expect(seatNameLabel('Veloz_Lince_318', (_) => true), 'Veloz_Lince_318');
    });

    test('nome gerado: três letras de cada palavra e o número inteiro', () {
      expect(seatNameLabel('Valente_Morcego_999', never), 'Val_Mor_999');
    });

    test('nenhum par de nomes do gerador vira o mesmo rótulo', () {
      final adjectives = serverWords('Adjectives');
      final animals = serverWords('Animals');
      expect(adjectives, hasLength(20));
      expect(animals, hasLength(20));
      final labels = <String>{
        for (final a in adjectives)
          for (final b in animals) seatNameLabel('${a}_${b}_318', never),
      };
      expect(labels, hasLength(adjectives.length * animals.length));
    });

    test('outro formato: o fim do nome fica', () {
      bool short(String s) => s.length <= 10;
      expect(seatNameLabel('Intermediária_999', short), 'Inter…_999');
      expect(
        seatNameLabel('testador_alfa_01', short),
        isNot(seatNameLabel('testador_alfa_02', short)),
      );
    });
  });

  /// Rótulos desenhados nos assentos, na ordem do arco.
  List<String> shownNames(WidgetTester tester) => <String>[
        for (var slot = 1; slot <= 5; slot++)
          tester
              .widget<Text>(
                find.descendant(
                  of: find.byKey(TableKeys.opponentSlot(slot)),
                  matching: find.byWidgetPredicate(
                    (w) =>
                        w is Text &&
                        w.key.toString().contains('opponent-name-'),
                  ),
                ),
              )
              .data!,
      ];

  const similar = <String>[
    'Valente_Morcego_221',
    'Valente_Morcego_227',
    'Valente_Mico_221',
    'Veloz_Morcego_221',
    'Valente_Pombo_221',
  ];

  for (final (name, size, dpr) in <(String, Size, double)>[
    ('360x640', const Size(360, 640), 2),
    ('430x932', const Size(430, 932), 3),
    ('iPad mini', const Size(744, 1133), 2),
    ('iPad 13', const Size(1032, 1376), 2),
  ]) {
    for (final textScale in <double>[1.0, 1.3]) {
      testWidgets(
          'nomes parecidos continuam distintos em $name, texto '
          '$textScale', (tester) async {
        useScreen(tester, logical: size, dpr: dpr, textScale: textScale);
        final s = named(similar);
        await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
        await settleImages(tester);
        expect(tester.takeException(), isNull);
        final shown = shownNames(tester);
        expect(shown.toSet(), hasLength(similar.length));
        for (final label in shown) {
          expect(label, matches(RegExp(r'^Va?e?l.*_22[17]$')), reason: label);
        }
        // no iPad 13" há largura para o nome inteiro
        if (name == 'iPad 13' && textScale == 1.0) expect(shown.toSet(), similar.toSet());
      });
    }
  }

  testWidgets('o nome reduzido não fica menor que 10 dp em 360x640',
      (tester) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    final s = named(const <String>[
      'Valente_Morcego_888',
      'Gentil_Tucano_888',
      'Alegre_Jabuti_888',
      'Capaz_Quati_888',
      'Sagaz_Corvo_888',
    ]);
    await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
    await settleImages(tester);
    for (var slot = 1; slot <= 5; slot++) {
      final text = find.descendant(
        of: find.byKey(TableKeys.opponentSlot(slot)),
        matching: find.byWidgetPredicate(
          (w) => w is Text && w.key.toString().contains('opponent-name-'),
        ),
      );
      final drawn = tester.getRect(text);
      final natural = tester.getSize(text);
      // fonte de 12 dp vezes a redução do FittedBox (e do assento, se houver)
      expect(12 * drawn.width / natural.width, greaterThanOrEqualTo(10));
    }
  });
}
