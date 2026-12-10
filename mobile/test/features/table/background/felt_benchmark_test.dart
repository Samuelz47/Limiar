import 'package:flutter/gestures.dart' show kDoubleTapTimeout;
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/features/table/background/felt_background.dart';
import 'package:limiar/features/table/background/felt_benchmark.dart';

import '../../../support/pixel_harness.dart';

/// O cenário de medição do shader monta, anima e alterna shader ↔ liso sem erro. Os ≤ 3 ms de
/// GPU são medidos pelo PO no aparelho (`flutter run --profile`, roteiro em `felt_background.dart`).
void main() {
  testWidgets('anima 5 s, alterna para o liso e volta', (tester) async {
    final program = (await tester.runAsync(FeltShaderLoader.asset))!;
    useArtScale(tester, 6, dpr: 3, heightAp: 400);
    await tester.pumpWidget(
      FeltBenchmarkApp(showStats: false, loader: () async => program),
    );
    await tester.pump();
    FeltBackgroundState bg() =>
        tester.state<FeltBackgroundState>(find.byType(FeltBackground));
    expect(bg().usingShader, isTrue);
    expect(bg().isAnimating, isTrue);
    for (var i = 0; i < 5 * 60; i++) {
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(bg().time, greaterThan(4.5));

    await tester.tap(find.byType(FeltBackground));
    await tester.pump(kDoubleTapTimeout + const Duration(milliseconds: 50));
    await tester.pump();
    expect(bg().usingShader, isFalse);
    expect(bg().isAnimating, isFalse);

    await tester.tap(find.byType(FeltBackground));
    await tester.pump(kDoubleTapTimeout + const Duration(milliseconds: 50));
    await tester.pump();
    expect(bg().usingShader, isTrue);
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox());
  });
}

