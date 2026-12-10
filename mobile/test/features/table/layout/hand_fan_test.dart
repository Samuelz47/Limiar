import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../../support/pixel_harness.dart';

const _cards = <HandCard>[
  HandCard(value: 1, slot: 0, origin: CardOrigin.reveal, faceUp: true),
  HandCard(value: 3, slot: 1),
  HandCard(value: -1, slot: 2),
  HandCard(value: 2, origin: CardOrigin.hit, faceUp: true),
];

Widget _fan({
  ValueChanged<int>? onTap,
  int? selected,
  bool choosing = false,
  bool folded = false,
  bool bestHand = false,
}) =>
    pixelHarness(
      Builder(
        builder: (context) => SizedBox(
          width: MediaQuery.sizeOf(context).width,
          child: HandFan(
            cards: _cards,
            selectedSlot: selected,
            choosing: choosing,
            folded: folded,
            bestHand: bestHand,
            onCardTap: onTap,
          ),
        ),
      ),
    );

void main() {
  // P-23: com 1 ap = 1,5 dp (640 px físicos, dpr 2... artScale 3) a carta de 28 ap tem 42 dp.
  for (final (label, artScale, dpr) in <(String, int, double)>[
    ('1 ap = 1,5 dp (tela estreita)', 3, 2.0),
    ('1 ap = 2 dp', 4, 2.0),
    ('1 ap = 2,33 dp', 7, 3.0),
  ]) {
    testWidgets('alvo de toque de cada carta >= 48 dp: $label', (tester) async {
      useArtScale(tester, artScale, dpr: dpr, heightAp: 140);
      await tester.pumpWidget(_fan(onTap: (_) {}));
      await tester.pump();
      for (var i = 0; i < _cards.length; i++) {
        final box = tester.getSize(find.byKey(cardTouchKey(i)));
        expect(box.width, greaterThanOrEqualTo(48), reason: 'largura carta $i');
        expect(box.height, greaterThanOrEqualTo(48), reason: 'altura carta $i');
      }
    });
  }

  testWidgets(
      'tocar na borda do alvo (fora do desenho da carta) escolhe a carta', (
    tester,
  ) async {
    // carta de 42 dp: o alvo é maior
    useArtScale(tester, 3, dpr: 2, heightAp: 140);
    final taps = <int>[];
    await tester.pumpWidget(_fan(onTap: taps.add));
    await tester.pump();
    final grid = PixelGridData.fromPhysicalWidth(540, 2);
    final target = tester.getRect(find.byKey(cardTouchKey(1)));
    final cardW = grid.toDp(28);
    expect(target.width, greaterThan(cardW));
    // 1 dp para dentro da borda do alvo: fora do desenho, dentro do alvo
    await tester.tapAt(Offset(target.left + 1, target.center.dy));
    expect(taps, <int>[1]);
  });

  testWidgets('só as cartas iniciais (com slot) são tocáveis; compradas não', (
    tester,
  ) async {
    useArtScale(tester, 4, dpr: 2, heightAp: 140);
    final taps = <int>[];
    await tester.pumpWidget(_fan(onTap: taps.add));
    await tester.pump();
    await tester.tap(find.byKey(cardTouchKey(3)));
    expect(taps, isEmpty);
    await tester.tap(find.byKey(cardTouchKey(2)));
    expect(taps, <int>[2]);
  });

  testWidgets('sem onCardTap nada é tocável', (tester) async {
    useArtScale(tester, 4, dpr: 2, heightAp: 140);
    await tester.pumpWidget(_fan());
    await tester.pump();
    await tester.tap(find.byKey(cardTouchKey(0)), warnIfMissed: false);
    expect(tester.takeException(), isNull);
  });

  test('passo do leque: até 30 ap e nunca menos de 8', () {
    expect(HandFan.stepAp(1, 100), 0);
    expect(HandFan.stepAp(3, 200), 30);
    expect(HandFan.stepAp(4, 116), 29);
    expect(HandFan.stepAp(9, 116), 11);
    expect(HandFan.stepAp(12, 116), 8);
  });

  testWidgets('desistir: as 4 cartas somem; já desistida ao montar não anima', (
    tester,
  ) async {
    useArtScale(tester, 4, heightAp: 140);
    await tester.pumpWidget(_fan());
    double opacity(int i) => tester
        .widget<Opacity>(
          find.descendant(
            of: find.byKey(cardTouchKey(i)),
            matching: find.byType(Opacity),
          ),
        )
        .opacity;
    expect([for (var i = 0; i < 4; i++) opacity(i)], everyElement(1));

    await tester.pumpWidget(_fan(folded: true));
    await tester.pumpAndSettle();
    expect([for (var i = 0; i < 4; i++) opacity(i)], everyElement(0));

    await tester.pumpWidget(const SizedBox());
    await tester.pumpWidget(_fan(folded: true));
    expect([for (var i = 0; i < 4; i++) opacity(i)], everyElement(0));
    expect(tester.hasRunningAnimations, isFalse);
  });

  testWidgets('melhor mão: as 4 cartas sobem com a borda dourada', (
    tester,
  ) async {
    useArtScale(tester, 4, heightAp: 140);
    await tester.pumpWidget(_fan(bestHand: true));
    await tester.pumpAndSettle();
    final outlines = tester
        .widgetList<CustomPaint>(find.byType(CustomPaint))
        .where((c) => c.painter is CardOutlinePainter);
    expect(outlines, hasLength(4));
  });
}
