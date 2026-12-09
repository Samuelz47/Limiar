import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/pixel/pixel_grid.dart';

/// Tela de teste com [artScale] pixels físicos por ap: largura física = `180 × artScale`
/// (a fórmula de `docs/05` §2.4 devolve exatamente [artScale]) e `devicePixelRatio` [dpr].
void useArtScale(
  WidgetTester tester,
  int artScale, {
  double dpr = 1,
  double heightAp = 100,
}) {
  tester.view
    ..devicePixelRatio = dpr
    ..physicalSize = Size(180.0 * artScale, heightAp * artScale);
  addTearDown(tester.view.reset);
}

/// Raiz mínima com `MediaQuery` da tela de teste e a [PixelGrid].
Widget pixelHarness(Widget child, {Color background = LimiarColors.abyss}) {
  return Directionality(
    textDirection: TextDirection.ltr,
    child: Builder(
      builder: (context) => MediaQuery.fromView(
        view: View.of(context),
        child: PixelGrid(
          child: ColoredBox(
            color: background,
            child: Align(alignment: Alignment.topLeft, child: child),
          ),
        ),
      ),
    ),
  );
}
