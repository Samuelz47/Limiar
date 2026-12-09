import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/table/widgets/card_benchmark.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../support/pixel_harness.dart';

/// O cenário de benchmark (6 jogadores × 5 cartas) monta e anima sem erro. Os 60 fps em si são
/// medidos pelo PO no aparelho de referência (`flutter run --profile`, roteiro no arquivo).
void main() {
  testWidgets('6 × 5 cartas animando por 8 s sem exceção', (tester) async {
    // 1080 × 2400 físicos com dpr 3 (artScale 6), como o aparelho de referência
    useArtScale(tester, 6, dpr: 3, heightAp: 400);
    await tester.pumpWidget(const CardBenchmarkApp(showStats: false));

    expect(find.byType(CardWidget), findsNWidgets(30));
    expect(
      find.byWidgetPredicate((w) => w is CardWidget && w.size == CardSize.mini),
      findsNWidgets(25),
    );

    for (var i = 0; i < 8 * 60; i++) {
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(tester.takeException(), isNull);
    expect(find.byType(CardWidget), findsNWidgets(30));

    await tester.pumpWidget(const SizedBox());
  });
}
