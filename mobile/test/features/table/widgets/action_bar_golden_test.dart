import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';

import '../../../support/action_harness.dart';
import '../../../support/table_harness.dart';

/// Goldens da barra de ações por fase e dos sheets (M3-T8), em 360×640 e 430×932 dp, texto 1,0 e
/// 1,3. Mesmas telas de referência do MOB-03 (`table_golden_test.dart`). Cada caso falha com
/// qualquer overflow ou exceção.
void main() {
  setUpAll(loadAppFonts);

  const screens = <(String, Size, double, EdgeInsets)>[
    ('360x640', Size(360, 640), 2, EdgeInsets.only(top: 24)),
    ('430x932', Size(430, 932), 3, EdgeInsets.only(top: 47, bottom: 34)),
  ];

  // nome, estado, o que fazer antes do print
  final cases = <(String, TableState, Future<void> Function(WidgetTester)?)>[
    (
      'escolha',
      choosingState(),
      (t) async {
        await t.tap(find.byKey(cardTouchKey(1)));
        await t.pump();
      },
    ),
    (
      'aposta_passar',
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
      null,
    ),
    (
      'aposta_pagar',
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
      null,
    ),
    (
      'puxar_parar',
      myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
      null,
    ),
    (
      'sheet_aposta',
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
      (t) async {
        await t.tap(find.byKey(ActionKeysUi.bet));
        await t.pump();
        await t.drag(
          find.byKey(const Key('sheet-slider')),
          const Offset(110, 0),
        );
        await t.pump();
      },
    ),
    (
      'sheet_atalhos',
      myTurn(bettingState(), phase: 'Betting', legal: kLegalShortcuts),
      (t) async {
        await t.tap(find.byKey(ActionKeysUi.bet));
        await t.pump();
        await t.tap(find.byKey(const Key('sheet-half-pot')));
        await t.pump();
      },
    ),
  ];

  for (final (name, size, dpr, safe) in screens) {
    for (final textScale in <double>[1.0, 1.3]) {
      final scaleName = textScale == 1.0 ? '1_0' : '1_3';
      for (final (caseName, state, act) in cases) {
        testWidgets('barra $caseName em $name, texto $textScale', (
          tester,
        ) async {
          useScreen(
            tester,
            logical: size,
            dpr: dpr,
            safe: safe,
            textScale: textScale,
          );
          await tester.pumpWidget(
            actionHarness(state: state, commands: FakeCommands()),
          );
          await settleImages(tester);
          await tester.pump(const Duration(milliseconds: 230)); // o sheet sobe
          if (act != null) await act(tester);
          await settleImages(tester);
          await tester.pump(const Duration(milliseconds: 230)); // o sheet sobe
          expect(tester.takeException(), isNull);
          await expectLater(
            find.byKey(const Key('table-screen')),
            matchesGoldenFile(
              'goldens/barra_${caseName}_${name}_texto$scaleName.png',
            ),
          );
        });
      }
    }
  }

  for (final textScale in <double>[1.0, 1.3]) {
    final scaleName = textScale == 1.0 ? '1_0' : '1_3';
    testWidgets('sheet de recompra em 360x640, texto $textScale', (
      tester,
    ) async {
      useScreen(
        tester,
        logical: const Size(360, 640),
        dpr: 2,
        safe: const EdgeInsets.only(top: 24),
        textScale: textScale,
      );
      final base = bettingState();
      final s = base.copyWith(
        view: base.view.copyWith(phase: 'WaitingForPlayers', turn: null),
        rebuyOffer: const RebuyOfferPayload(
          deadline: 1796320816200,
          min: 200,
          max: 1000,
          walletBalance: 3150,
        ),
      );
      await tester.pumpWidget(
        actionHarness(state: s, commands: FakeCommands()),
      );
      await settleImages(tester);
      await tester.pump(const Duration(milliseconds: 230)); // o sheet sobe
      expect(tester.takeException(), isNull);
      await expectLater(
        find.byKey(const Key('table-screen')),
        matchesGoldenFile('goldens/barra_recompra_360x640_texto$scaleName.png'),
      );
    });
  }
}
