import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/pixel/pixel_grid.dart';

import '../support/pixel_harness.dart';

void main() {
  group('artScale = clamp(floor(larguraFísica / 180), 3, 8)', () {
    final cases = <double, int>{
      320: 3, // floor 1 → piso 3
      539: 3,
      540: 3,
      719: 3,
      720: 4,
      900: 5,
      1079: 5,
      1080: 6, // 1080 px → 6 (exemplo do doc)
      1260: 7,
      1440: 8,
      2160: 8, // teto 8
    };
    cases.forEach((width, scale) {
      test('$width px → $scale', () {
        expect(PixelGridData.artScaleFor(width), scale);
      });
    });
  });

  group('PixelGridData', () {
    const grid = PixelGridData(artScale: 6, devicePixelRatio: 3);

    test('1 ap em dp = artScale / dpr', () {
      expect(grid.ap, 2.0);
      expect(grid.toDp(4), 8.0);
      expect(grid.toAp(8), 4.0);
    });

    test('snap vai para o múltiplo de 1 ap mais próximo', () {
      expect(grid.snap(0.9), 0);
      expect(grid.snap(1.1), 2);
      expect(grid.snap(2.9), 2);
      expect(grid.snap(3.1), 4);
      expect(grid.snapOffset(const Offset(1.2, 5.1)), const Offset(2, 6));
      expect(grid.snapSize(const Size(9.4, 3.2)), const Size(10, 4));
    });

    test('sprites HD: 112 px com 4 px por ap ocupam 28 ap', () {
      expect(grid.spriteExtentDp(112, pxPerAp: 4), 28 * grid.ap);
      expect(grid.spriteExtentDp(64, pxPerAp: 2), 32 * grid.ap);
      expect(grid.spriteExtentDp(12), 12 * grid.ap);
    });

    test('igualdade por valor', () {
      expect(grid, const PixelGridData(artScale: 6, devicePixelRatio: 3));
      expect(
        grid,
        isNot(const PixelGridData(artScale: 4, devicePixelRatio: 3)),
      );
    });
  });

  group('PixelGrid.of', () {
    testWidgets('deriva do MediaQuery: 360×780 dp a 3× → artScale 6, ap 2 dp', (
      tester,
    ) async {
      tester.view
        ..devicePixelRatio = 3
        ..physicalSize = const Size(1080, 2340);
      addTearDown(tester.view.reset);
      late PixelGridData seen;
      await tester.pumpWidget(
        pixelHarness(
          Builder(
            builder: (context) {
              seen = PixelGrid.of(context);
              return const SizedBox();
            },
          ),
        ),
      );
      expect(seen.artScale, 6);
      expect(seen.ap, 2.0);
    });

    testWidgets(
      'sem o widget PixelGrid, calcula do MediaQuery do mesmo jeito',
      (tester) async {
        useArtScale(tester, 4);
        late PixelGridData seen;
        await tester.pumpWidget(
          Directionality(
            textDirection: TextDirection.ltr,
            child: Builder(
              builder: (context) => MediaQuery.fromView(
                view: View.of(context),
                child: Builder(
                  builder: (context) {
                    seen = PixelGrid.of(context);
                    return const SizedBox();
                  },
                ),
              ),
            ),
          ),
        );
        expect(seen.artScale, 4);
      },
    );

    testWidgets(
      'data fixa vence o MediaQuery e muda a subárvore quando troca',
      (tester) async {
        useArtScale(tester, 3);
        final seen = <int>[];
        Widget build(int scale) => Directionality(
          textDirection: TextDirection.ltr,
          child: Builder(
            builder: (context) => MediaQuery.fromView(
              view: View.of(context),
              child: PixelGrid(
                data: PixelGridData(artScale: scale, devicePixelRatio: 1),
                child: Builder(
                  builder: (context) {
                    seen.add(PixelGrid.of(context).artScale);
                    return const SizedBox();
                  },
                ),
              ),
            ),
          ),
        );
        await tester.pumpWidget(build(5));
        await tester.pumpWidget(build(7));
        expect(seen, [5, 7]);
      },
    );
  });
}
