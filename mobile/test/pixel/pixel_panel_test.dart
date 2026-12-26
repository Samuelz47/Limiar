import 'dart:ui';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/pixel/pixel.dart';

import '../support/pixel_harness.dart';

void main() {
  group('desenho (1 ap = 1 px)', () {
    const style = PixelPanelStyle.button;

    Future<Color Function(int, int)> raster(
      int w,
      int h, {
      bool pressed = false,
    }) async {
      final recorder = PictureRecorder();
      paintPixelPanel(
        Canvas(recorder),
        Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()),
        apDp: 1,
        style: style,
        pressed: pressed,
      );
      final image = await recorder.endRecording().toImage(w, h);
      final data = (await image.toByteData())!;
      return (int x, int y) {
        final i = (y * w + x) * 4;
        return Color.fromARGB(
          data.getUint8(i + 3),
          data.getUint8(i),
          data.getUint8(i + 1),
          data.getUint8(i + 2),
        );
      };
    }

    testWidgets(
      'contorno, cantos cortados, miolo e chanfro nos lugares do doc',
      (tester) async {
        final px = (await tester.runAsync(() => raster(10, 8)))!;
        const clear = Color(0x00000000);
        // 4 cantos vazios (cortados em 1 ap)
        expect(px(0, 0), clear);
        expect(px(9, 0), clear);
        expect(px(0, 7), clear);
        expect(px(9, 7), clear);
        // contorno ink900 nos 4 lados
        expect(px(5, 0), style.border);
        expect(px(5, 7), style.border);
        expect(px(0, 4), style.border);
        expect(px(9, 4), style.border);
        // chanfro claro: em cima e à esquerda; escuro: embaixo e à direita
        expect(px(5, 1), style.highlight);
        expect(px(1, 4), style.highlight);
        expect(px(5, 6), style.shadow);
        expect(px(8, 4), style.shadow);
        // quinas do chanfro: topo-direita é claro, base-esquerda é escura
        expect(px(8, 1), style.highlight);
        expect(px(1, 6), style.shadow);
        // miolo
        expect(px(4, 3), style.fill);
        expect(px(2, 2), style.fill);
        expect(px(7, 5), style.fill);
      },
    );

    testWidgets('pressed inverte o chanfro', (tester) async {
      final px = (await tester.runAsync(() => raster(10, 8, pressed: true)))!;
      expect(px(5, 1), style.shadow);
      expect(px(1, 4), style.shadow);
      expect(px(5, 6), style.highlight);
      expect(px(8, 4), style.highlight);
      expect(px(4, 3), style.fill);
    });

    testWidgets('só alfa 0 ou 255 (sem anti-aliasing) e só cores do estilo', (
      tester,
    ) async {
      final px = (await tester.runAsync(() => raster(24, 12)))!;
      final allowed = <Color>{
        const Color(0x00000000),
        style.border,
        style.fill,
        style.highlight,
        style.shadow,
      };
      for (var y = 0; y < 12; y++) {
        for (var x = 0; x < 24; x++) {
          expect(allowed, contains(px(x, y)), reason: '($x,$y)');
        }
      }
    });

    testWidgets('painel pequeno (< 4 ap) só tem contorno e miolo', (
      tester,
    ) async {
      final px = (await tester.runAsync(() => raster(3, 3)))!;
      expect(px(1, 1), style.fill);
      expect(px(1, 0), style.border);
    });
  });

  group('tamanho sempre em ap inteiros', () {
    for (final (scale, dpr) in [(3, 1.0), (4, 1.0), (6, 3.0), (5, 2.0)]) {
      testWidgets(
        'artScale $scale a $dpr×: cresce com o filho, arredondando para cima',
        (tester) async {
          useArtScale(tester, scale, dpr: dpr);
          final ap = scale / dpr;
          await tester.pumpWidget(
            pixelHarness(
              const PixelPanel(child: SizedBox(width: 13.3, height: 7.7)),
            ),
          );
          final size = tester.getSize(find.byType(PixelPanel));
          // 13,3 dp + 2 × (2 + 4) ap de moldura e folga, arredondado para cima ao ap
          expect(
            size.width / ap,
            closeTo((size.width / ap).roundToDouble(), 1e-6),
          );
          expect(
            size.height / ap,
            closeTo((size.height / ap).roundToDouble(), 1e-6),
          );
          expect(size.width, greaterThanOrEqualTo(13.3 + 2 * 6 * ap));
          expect(size.width, lessThan(13.3 + 2 * 6 * ap + ap + 1e-6));
          expect(size.height, lessThan(7.7 + 2 * 6 * ap + ap + 1e-6));
        },
      );
    }

    testWidgets('widthAp/heightAp fixam o tamanho e o filho é centralizado', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        pixelHarness(
          const PixelPanel(
            widthAp: 30,
            heightAp: 14,
            child: SizedBox(width: 8, height: 8),
          ),
        ),
      );
      expect(tester.getSize(find.byType(PixelPanel)), const Size(120, 56));
      final panel = tester.getRect(find.byType(PixelPanel));
      final child = tester.getRect(find.byType(SizedBox));
      expect(child.center, panel.center);
    });

    testWidgets('paddingAp muda a folga em múltiplos de ap', (tester) async {
      useArtScale(tester, 4);
      Future<Size> measure(int padding) async {
        await tester.pumpWidget(
          pixelHarness(
            PixelPanel(
              paddingAp: padding,
              child: const SizedBox(width: 16, height: 16),
            ),
          ),
        );
        return tester.getSize(find.byType(PixelPanel));
      }

      // 16 dp = 4 ap de miolo + 2 × (2 + padding) ap
      expect(await measure(0), const Size(16 + 16, 16 + 16));
      expect(await measure(4), const Size(16 + 48, 16 + 48));
    });

    testWidgets('PixelPanel sem filho tem o tamanho da moldura', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(pixelHarness(const PixelPanel(paddingAp: 0)));
      expect(tester.getSize(find.byType(PixelPanel)), const Size(16, 16));
    });
  });

  testWidgets('combina com PixelDigits dentro, sem estourar', (tester) async {
    useArtScale(tester, 6, dpr: 3);
    await tester.pumpWidget(
      pixelHarness(PixelPanel(child: PixelDigits.chips(12500, scale: 2))),
    );
    expect(tester.takeException(), isNull);
  });

  group('golden', () {
    for (final scale in [3, 4, 6]) {
      testWidgets('PixelPanel em artScale $scale', (tester) async {
        useArtScale(tester, scale, heightAp: 108);
        final grid = PixelGridData(artScale: scale, devicePixelRatio: 1);
        Widget cell(
          PixelPanelStyle style, {
          bool pressed = false,
          String text = '120',
        }) {
          return PixelPanel(
            style: style,
            pressed: pressed,
            paddingAp: 2,
            widthAp: 26,
            heightAp: 14,
            child: PixelDigits(text, scale: 1, color: style.onFill),
          );
        }

        final gap = SizedBox(width: grid.toDp(3), height: grid.toDp(3));
        await tester.pumpWidget(
          pixelHarness(
            Padding(
              padding: EdgeInsets.all(grid.toDp(4)),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      cell(PixelPanelStyle.surface),
                      gap,
                      cell(PixelPanelStyle.sheet),
                      gap,
                      cell(PixelPanelStyle.button),
                    ],
                  ),
                  gap,
                  Row(
                    children: [
                      cell(PixelPanelStyle.primary),
                      gap,
                      cell(PixelPanelStyle.danger),
                      gap,
                      cell(PixelPanelStyle.positive),
                    ],
                  ),
                  gap,
                  Row(
                    children: [
                      cell(PixelPanelStyle.button, pressed: true),
                      gap,
                      cell(PixelPanelStyle.disabled),
                      gap,
                      // indicador de vez: borda gold500
                      cell(
                        PixelPanelStyle.surface.copyWith(
                          border: LimiarColors.gold500,
                        ),
                      ),
                    ],
                  ),
                  gap,
                  const PixelPanel(
                    style: PixelPanelStyle.surface,
                    child: PixelDigits(
                      '1,2M',
                      scale: 4,
                      color: LimiarColors.gold500,
                    ),
                  ),
                ],
              ),
            ),
          ),
        );
        await expectLater(
          find.byType(Directionality).first,
          matchesGoldenFile('goldens/pixel_panel_artscale$scale.png'),
        );
      });
    }
  });
}
