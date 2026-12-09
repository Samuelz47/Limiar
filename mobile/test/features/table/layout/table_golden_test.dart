import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

import '../../../support/table_harness.dart';

/// MOB-03: a mesa com 4, 5 e 6 jogadores em 360×640 e 430×932 dp, escala de texto 1,0 e 1,3
/// (12 goldens). Telas de referência: 360×640 a 2x com safe area de status bar (24 dp), e 430×932
/// a 3x com notch (47 dp) e barra de gesto (34 dp). Estado real: fixture 04 da M2-T11 (fase de
/// compras, vez de um oponente), com os assentos 4 e 5 acrescentados.
///
/// Cada caso falha com qualquer `RenderFlex overflow` ou exceção (`takeException`).
void main() {
  setUpAll(loadAppFonts);

  const screens = <(String, Size, double, EdgeInsets)>[
    ('360x640', Size(360, 640), 2, EdgeInsets.only(top: 24)),
    ('430x932', Size(430, 932), 3, EdgeInsets.only(top: 47, bottom: 34)),
  ];

  for (final (name, size, dpr, safe) in screens) {
    for (final textScale in <double>[1.0, 1.3]) {
      for (final players in <int>[4, 5, 6]) {
        final scaleName = textScale == 1.0 ? '1_0' : '1_3';
        testWidgets('mesa de $players em $name, texto $textScale', (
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
          await expectLater(
            find.byKey(const Key('table-screen')),
            matchesGoldenFile(
              'goldens/mesa_${players}_${name}_texto$scaleName.png',
            ),
          );
        });
      }
    }
  }
}
