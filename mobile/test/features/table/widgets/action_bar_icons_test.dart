import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/widgets/action_bar.dart';
import 'package:limiar/features/table/widgets/bet_sheet.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';

import '../../../support/action_harness.dart';
import '../../../support/table_harness.dart';

/// P-41 (M3-T10): os ícones da M3-T13 nos botões da barra (`fold`, `check`, `hit`, `stay`,
/// `reveal`, `allin`). O texto continua lá: ícone nunca substitui a palavra.
void main() {
  Future<void> open(WidgetTester tester, TableState state) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    await tester
        .pumpWidget(actionHarness(state: state, commands: FakeCommands()));
    await tester.pump();
  }

  Finder icon(String name) => find.descendant(
        of: find.byType(ActionButton),
        matching: find.byKey(Key('icon-$name')),
      );

  testWidgets('PASSAR (check)', (tester) async {
    await open(
      tester,
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCheck),
    );
    expect(icon('check'), findsOneWidget);
  });

  testWidgets('DESISTIR (fold)', (tester) async {
    await open(
      tester,
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
    );
    expect(icon('fold'), findsOneWidget);
    expect(find.text('DESISTIR'), findsOneWidget);
  });

  testWidgets('PUXAR (hit) e PARAR (stay)', (tester) async {
    await open(
      tester,
      myTurn(hitOrStayState(), phase: 'HitOrStay', legal: kLegalHit),
    );
    expect(icon('hit'), findsOneWidget);
    expect(icon('stay'), findsOneWidget);
    expect(find.text('PUXAR'), findsOneWidget);
  });

  testWidgets('MOSTRAR (reveal)', (tester) async {
    await open(tester, choosingState());
    expect(icon('reveal'), findsOneWidget);
    await tester.tap(find.byKey(cardTouchKey(1)));
    await tester.pump();
    expect(icon('reveal'), findsOneWidget);
  });

  testWidgets('ALL-IN do sheet (allin)', (tester) async {
    await open(
      tester,
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
    );
    await tester.tap(find.byKey(ActionKeysUi.bet));
    await tester.pump();
    expect(find.byKey(SheetKeys.allIn), findsOneWidget);
    expect(icon('allin'), findsOneWidget);
  });

  testWidgets('P-57: PAGAR (call) e APOSTAR/AUMENTAR (bet)', (tester) async {
    await open(
      tester,
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
    );
    expect(icon('call'), findsOneWidget);
    expect(icon('bet'), findsOneWidget);
  });

  testWidgets('P-57: sheet com 1/2 POTE, POTE e CONFIRMAR', (tester) async {
    await open(
      tester,
      myTurn(bettingState(), phase: 'Betting', legal: kLegalCall),
    );
    await tester.tap(find.byKey(ActionKeysUi.bet));
    await tester.pump();
    expect(icon('half_pot'), findsOneWidget);
    expect(icon('pot'), findsOneWidget);
    expect(icon('confirm'), findsOneWidget);
  });

  testWidgets('som e ajustes na barra superior', (tester) async {
    await open(tester, bettingState());
    expect(find.byKey(SettingsKeys.soundToggle), findsOneWidget);
    expect(find.byKey(SettingsKeys.open), findsOneWidget);
    // alvos de toque de 48 dp
    expect(
      tester.getSize(find.byKey(SettingsKeys.open)).height,
      greaterThanOrEqualTo(48),
    );
  });
}
