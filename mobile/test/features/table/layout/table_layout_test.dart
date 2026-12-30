import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/layout/table_center.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/layout/turn_strip.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/table_harness.dart';

/// MOB-03 (parte widget): onde cada coisa cai na tela, sem golden.
void main() {
  setUpAll(loadAppFonts);

  const screens = <(String, Size, double, EdgeInsets)>[
    ('360x640', Size(360, 640), 2, EdgeInsets.only(top: 24)),
    ('430x932', Size(430, 932), 3, EdgeInsets.only(top: 47, bottom: 34)),
  ];
  const expectedSlots = <int, List<int>>{
    4: <int>[1, 3, 5],
    5: <int>[1, 2, 4, 5],
    6: <int>[1, 2, 3, 4, 5],
  };

  for (final (name, size, dpr, safe) in screens) {
    for (final textScale in <double>[1.0, 1.3]) {
      for (final players in <int>[4, 5, 6]) {
        testWidgets('$players jogadores, $name, texto $textScale', (
          tester,
        ) async {
          useScreen(
            tester,
            logical: size,
            dpr: dpr,
            safe: safe,
            textScale: textScale,
          );
          final s = withPlayers(hitOrStayState(), players);
          await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
          await settleImages(tester);
          expect(tester.takeException(), isNull);

          // oponentes nas posições certas da tabela de docs/05 §4
          final present = <int>[
            for (var slot = 1; slot <= 5; slot++)
              if (find
                  .byKey(TableKeys.opponentSlot(slot))
                  .evaluate()
                  .isNotEmpty)
                slot,
          ];
          expect(present, expectedSlots[players]);
          // nenhum assento encosta em outro
          final rects = <int, Rect>{
            for (final slot in present)
              slot: tester.getRect(find.byKey(TableKeys.opponentSlot(slot))),
          };
          for (final a in present) {
            for (final b in present.where((s) => s > a)) {
              expect(rects[a]!.overlaps(rects[b]!), isFalse, reason: '$a/$b');
            }
          }

          final usable = Rect.fromLTRB(
            0,
            safe.top,
            size.width,
            size.height - safe.bottom,
          );
          final thumbTop = usable.bottom - usable.height * 0.35;

          // slot da barra de ações e texto do turno: nos 35% inferiores da altura útil
          final slot = tester.getRect(find.byKey(TableKeys.actionSlot));
          final turnText = tester.getRect(find.byKey(kTurnTextKey));
          expect(slot.top, greaterThanOrEqualTo(thumbTop));
          expect(turnText.top, greaterThanOrEqualTo(thumbTop));
          expect(slot.bottom, lessThanOrEqualTo(usable.bottom));
          // o slot comporta um botão de 48 dp
          expect(slot.height, greaterThanOrEqualTo(48));

          // nada dos controles de ação invade a safe area
          expect(
            tester.getRect(find.byKey(TableKeys.topBar)).top,
            greaterThanOrEqualTo(safe.top),
          );
          for (final r in rects.values) {
            expect(r.bottom, lessThanOrEqualTo(usable.bottom));
          }

          // o jogador local fica embaixo: a mão está abaixo do centro e acima da zona de ações
          final hand = tester.getRect(find.byKey(TableKeys.hand));
          final center = tester.getRect(find.byKey(TableKeys.center));
          final actions = tester.getRect(find.byKey(TableKeys.actions));
          expect(hand.top, greaterThanOrEqualTo(center.bottom - 1e-6));
          expect(actions.top, greaterThanOrEqualTo(hand.bottom - 1e-6));
          for (final r in rects.values) {
            expect(r.bottom, lessThanOrEqualTo(hand.top));
          }
          // os assentos cercam o limite, o pote e o baralho sem cobrir nenhum deles
          for (final f in <Finder>[
            find.byKey(const Key('limit-plate')),
            find.byKey(const Key('pots-row')),
            find.byType(DeckStack),
          ]) {
            final box = tester.getRect(f);
            for (final r in rects.values) {
              expect(r.deflate(0.01).overlaps(box), isFalse, reason: '$f');
            }
          }

          // 4 cartas suas visíveis no leque (3 iniciais + 1 comprada)
          for (var i = 0; i < 4; i++) {
            final c = tester.getRect(find.byKey(cardTouchKey(i)));
            expect(c.left, greaterThanOrEqualTo(0));
            expect(c.right, lessThanOrEqualTo(size.width));
          }
        });
      }
    }
  }

  testWidgets('sem snapshot: tela de sincronização com o botão voltar', (
    tester,
  ) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester.pumpWidget(
      tableHarness(state: null, clock: clockFor(hitOrStayState())),
    );
    await tester.pump();
    expect(find.byKey(const Key('table-loading')), findsOneWidget);
    expect(find.byKey(const Key('table-back')), findsOneWidget);
  });

  testWidgets('a mão em apostas mostra suas 3 cartas e o stack do servidor', (
    tester,
  ) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    final TableState s = bettingState();
    await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
    await settleImages(tester);
    expect(find.byKey(cardTouchKey(2)), findsOneWidget);
    expect(find.byKey(cardTouchKey(3)), findsNothing);
    expect(find.byKey(const Key('hand-stack')), findsOneWidget);
    // "SUA VEZ": a vez é do assento local
    expect(tester.widget<Text>(find.byKey(kTurnTextKey)).data, 'Sua vez');
  });
}
