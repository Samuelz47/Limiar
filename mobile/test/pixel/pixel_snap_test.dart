import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/pixel_snap.dart';

import '../support/pixel_harness.dart';

void main() {
  // artScale 6 a 3× → 1 ap = 2 dp
  Future<RenderPixelSnap> pump(
    WidgetTester tester,
    Offset at, {
    bool snapped = true,
  }) async {
    useArtScale(tester, 6, dpr: 3);
    await tester.pumpWidget(
      pixelHarness(
        Padding(
          padding: EdgeInsets.only(left: at.dx, top: at.dy),
          child: PixelSnap(
            snapped: snapped,
            child: const SizedBox(width: 10, height: 10),
          ),
        ),
      ),
    );
    return tester.renderObject<RenderPixelSnap>(find.byType(PixelSnap));
  }

  testWidgets('em repouso, o desenho vai para o múltiplo de 1 ap da tela',
      (tester) async {
    final r = await pump(tester, const Offset(0.7, 5.1));
    expect(r.debugSnapDelta.dx, closeTo(-0.7, 1e-9)); // 0,7 dp → 0
    expect(r.debugSnapDelta.dy, closeTo(0.9, 1e-9)); // 5,1 dp → 6 (3 ap)
  });

  testWidgets('arredonda para o mais próximo, para cima ou para baixo',
      (tester) async {
    final r = await pump(tester, const Offset(1.2, 2.9));
    expect(r.debugSnapDelta.dx, closeTo(0.8, 1e-9)); // 1,2 → 2
    expect(r.debugSnapDelta.dy, closeTo(-0.9, 1e-9)); // 2,9 → 2
  });

  testWidgets('já alinhado: sem deslocamento', (tester) async {
    final r = await pump(tester, const Offset(4, 8));
    expect(r.debugSnapDelta, Offset.zero);
  });

  testWidgets('em movimento (snapped: false) a posição é livre',
      (tester) async {
    final r = await pump(tester, const Offset(0.7, 5.1), snapped: false);
    expect(r.debugSnapDelta, Offset.zero);
  });

  testWidgets('o layout não muda; o hit-test segue o desenho', (tester) async {
    await pump(tester, const Offset(0.7, 5.1));
    final snap = tester.renderObject<RenderPixelSnap>(find.byType(PixelSnap));
    // layout: continua em 0,7 / 5,1 dp dentro do Padding
    final offset = (snap.parentData! as BoxParentData).offset;
    expect(offset.dx, closeTo(0.7, 1e-9));
    expect(offset.dy, closeTo(5.1, 1e-9));
    // transformação de pintura (toque, localToGlobal): onde o pixel realmente aparece
    final topLeft = tester.getTopLeft(
      find.descendant(
        of: find.byType(PixelSnap),
        matching: find.byType(SizedBox),
      ),
    );
    expect(topLeft.dx, closeTo(0, 1e-9));
    expect(topLeft.dy, closeTo(6, 1e-9));
  });

  testWidgets('volta a alinhar quando a animação acaba', (tester) async {
    useArtScale(tester, 6, dpr: 3);
    Widget build(bool snapped) => pixelHarness(
          Padding(
            padding: const EdgeInsets.only(left: 0.7),
            child: PixelSnap(
              snapped: snapped,
              child: const SizedBox(width: 4, height: 4),
            ),
          ),
        );
    await tester.pumpWidget(build(false));
    final r = tester.renderObject<RenderPixelSnap>(find.byType(PixelSnap));
    expect(r.debugSnapDelta, Offset.zero);
    await tester.pumpWidget(build(true));
    expect(r.debugSnapDelta.dx, closeTo(-0.7, 1e-9));
  });
}
