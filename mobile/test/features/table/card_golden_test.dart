import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../support/card_harness.dart';
import '../../support/pixel_harness.dart';

/// Goldens da carta em `artScale` 4, 6 e 8 (DoD da M3-T7). Sprites HD têm 4 px de sprite por ap
/// (D-019): a escala física por px de sprite é 1 (artScale 4), 1,5 (artScale 6) e 2 (artScale 8).
/// O de 6 é o que decide a escala não inteira de `docs/05` §2.4 (D-039).
void main() {
  for (final scale in [4, 6, 8]) {
    testWidgets('cartas em artScale $scale', (tester) async {
      useArtScale(tester, scale, heightAp: 134);
      final grid = PixelGridData(artScale: scale, devicePixelRatio: 1);
      SizedBox gap(int ap) =>
          SizedBox(width: grid.toDp(ap), height: grid.toDp(ap));

      Widget row(List<Widget> cards) => Row(
            mainAxisSize: MainAxisSize.min,
            children: [
              for (var i = 0; i < cards.length; i++) ...[
                if (i > 0) gap(2),
                cards[i],
              ],
            ],
          );

      await pumpCards(
        tester,
        pixelHarness(
          Padding(
            padding: EdgeInsets.all(grid.toDp(4)),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                // faces e versos normais (28×40 ap); back_plain = fallback em código
                row(const [
                  CardWidget(value: -1),
                  CardWidget(value: 7),
                  CardWidget(backSku: 'back_constellation'),
                  CardWidget(),
                ]),
                gap(4),
                // minis (14×20 ap) com PixelDigits escala 1 no canto
                row(const [
                  CardWidget(value: -1, size: CardSize.mini),
                  CardWidget(value: 5, size: CardSize.mini),
                  CardWidget(value: 7, size: CardSize.mini),
                  CardWidget(backSku: 'back_matte_gold', size: CardSize.mini),
                  CardWidget(
                    backSku: 'back_stained_glass',
                    size: CardSize.mini,
                  ),
                  CardWidget(size: CardSize.mini),
                ]),
                gap(10),
                // seleção: a do meio sobe 6 ap e cresce 6%; as outras escurecem para 70%
                row(const [
                  CardWidget(value: 2, dimmed: true),
                  CardWidget(value: 5, selected: true),
                  CardWidget(value: 1, dimmed: true),
                ]),
              ],
            ),
          ),
        ),
      );
      await expectLater(
        find.byType(Directionality).first,
        matchesGoldenFile('goldens/card_artscale$scale.png'),
      );
    });
  }
}
