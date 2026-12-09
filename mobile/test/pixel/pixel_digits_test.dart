import 'dart:ui';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/pixel/pixel.dart';

import '../support/pixel_harness.dart';

void main() {
  group('glifos 5×7', () {
    test('todos têm 7 linhas, só "X" e ".", e largura uniforme por glifo', () {
      for (final c in PixelGlyphs.supported) {
        final rows = PixelGlyphs.bitmap(c)!;
        expect(rows, hasLength(PixelGlyphs.glyphHeight), reason: c);
        expect(rows.map((r) => r.length).toSet(), hasLength(1), reason: c);
        expect(
          rows.every((r) => RegExp(r'^[X.]+$').hasMatch(r)),
          isTrue,
          reason: c,
        );
      }
    });

    test('0–9, −, +, k, M têm 5 px de largura; só a vírgula é mais estreita',
        () {
      for (final c in '0123456789−+kM'.split('')) {
        expect(PixelGlyphs.widthOf(c), PixelGlyphs.glyphWidth, reason: c);
      }
      expect(PixelGlyphs.widthOf(','), 2);
    });

    test('cada glifo tem pelo menos um pixel e nenhum é igual a outro', () {
      final seen = <String>{};
      for (final c in PixelGlyphs.supported) {
        final key = PixelGlyphs.bitmap(c)!.join('/');
        expect(key.contains('X'), isTrue, reason: c);
        expect(seen.add(key), isTrue, reason: '$c repete outro glifo');
      }
    });

    test('hífen ASCII vale o sinal de menos', () {
      expect(PixelGlyphs.bitmap('-'), PixelGlyphs.bitmap('−'));
      expect(PixelGlyphs.supports('-'), isTrue);
      expect(PixelGlyphs.supports('x'), isFalse);
    });
  });

  group('largura fixa (o count-up não "pula")', () {
    test('measure só depende de quantos e quais tipos de caractere', () {
      expect(PixelGlyphs.measure('0000'), PixelGlyphs.measure('8888'));
      expect(PixelGlyphs.measure('1111'), PixelGlyphs.measure('7777'));
      // 4 glifos de 5 + 3 espaços de 1
      expect(PixelGlyphs.measure('1234'), 4 * 5 + 3);
      expect(PixelGlyphs.measure('12,5k'), 5 + 5 + 2 + 5 + 5 + 4);
      expect(PixelGlyphs.measure(''), 0);
    });

    test('para todo dígito, a largura é a mesma', () {
      final widths = '0123456789'.split('').map(PixelGlyphs.widthOf).toSet();
      expect(widths, {5});
    });

    for (final scale in [1, 2, 3, 4]) {
      testWidgets('widget mede o mesmo com qualquer dígito (escala $scale)',
          (tester) async {
        useArtScale(tester, 4);
        const texts = ['0000', '1111', '8888', '7071'];
        final sizes = <Size>[];
        for (final t in texts) {
          await tester.pumpWidget(pixelHarness(PixelDigits(t, scale: scale)));
          sizes.add(tester.getSize(find.byType(PixelDigits)));
        }
        expect(sizes.toSet(), hasLength(1));
        // 4 glifos: (4×5 + 3) px de glifo × scale ap × 4 px por ap (artScale 4, dpr 1)
        expect(sizes.first.width, (4 * 5 + 3) * scale * 4);
        expect(sizes.first.height, 7 * scale * 4);
      });
    }

    testWidgets('com sombra, o tamanho cresce pelo deslocamento da sombra',
        (tester) async {
      useArtScale(tester, 3);
      await tester.pumpWidget(
        pixelHarness(
          const PixelDigits(
            '12',
            scale: 4,
            shadowColor: LimiarColors.ink900,
          ),
        ),
      );
      // 2 glifos: (5 + 5 + 1) × 4 ap + 2 ap de sombra
      expect(tester.getSize(find.byType(PixelDigits)).width, (11 * 4 + 2) * 3);
      expect(tester.getSize(find.byType(PixelDigits)).height, (7 * 4 + 2) * 3);
    });
  });

  testWidgets('PixelDigits.chips formata e anuncia o valor', (tester) async {
    useArtScale(tester, 4);
    final handle = tester.ensureSemantics();
    await tester.pumpWidget(pixelHarness(PixelDigits.chips(12500, scale: 3)));
    expect(find.bySemanticsLabel('12,5k'), findsOneWidget);
    handle.dispose();
  });

  group('pixels desenhados', () {
    // 1 ap = 1 px: lê os pixels do que o painter desenha
    Future<List<List<bool>>> raster(
      WidgetTester tester,
      String text,
      int scale,
    ) async {
      final w = PixelGlyphs.measure(text) * scale;
      final h = PixelGlyphs.glyphHeight * scale;
      final recorder = PictureRecorder();
      PixelDigitsPainter(
        text: text,
        apDp: 1,
        scale: scale,
        color: const Color(0xFFFFFFFF),
      ).paint(Canvas(recorder), Size(w.toDouble(), h.toDouble()));
      final image = await recorder.endRecording().toImage(w, h);
      final data = (await image.toByteData())!;
      return [
        for (var y = 0; y < h; y++)
          [for (var x = 0; x < w; x++) data.getUint8((y * w + x) * 4 + 3) > 0],
      ];
    }

    testWidgets('o "1" na escala 1 reproduz o bitmap pixel a pixel',
        (tester) async {
      final rows = (await tester.runAsync(() => raster(tester, '1', 1)))!;
      final expected = PixelGlyphs.bitmap('1')!;
      for (var y = 0; y < 7; y++) {
        expect(rows[y].map((b) => b ? 'X' : '.').join(), expected[y]);
      }
    });

    testWidgets('na escala 3 cada pixel do glifo vira um bloco de 3×3 ap',
        (tester) async {
      final rows = (await tester.runAsync(() => raster(tester, '−', 3)))!;
      final bar = PixelGlyphs.bitmap('−')!;
      for (var y = 0; y < 21; y++) {
        for (var x = 0; x < 15; x++) {
          expect(rows[y][x], bar[y ~/ 3][x ~/ 3] == 'X', reason: '($x,$y)');
        }
      }
    });

    testWidgets('sem anti-aliasing: só alfa 0 ou 255', (tester) async {
      final result = await tester.runAsync(() async {
        const text = '8M,k+';
        final w = PixelGlyphs.measure(text) * 2;
        const h = 7 * 2;
        final recorder = PictureRecorder();
        const PixelDigitsPainter(
          text: text,
          apDp: 1,
          scale: 2,
          color: Color(0xFFFFFFFF),
        ).paint(Canvas(recorder), Size(w.toDouble(), h.toDouble()));
        final image = await recorder.endRecording().toImage(w, h);
        final data = (await image.toByteData())!;
        return {
          for (var i = 3; i < data.lengthInBytes; i += 4) data.getUint8(i),
        };
      });
      expect(result, everyElement(anyOf(0, 255)));
    });
  });

  group('golden', () {
    for (final scale in [3, 4, 6]) {
      testWidgets('PixelDigits em artScale $scale', (tester) async {
        useArtScale(tester, scale, heightAp: 112);
        final grid = PixelGridData(artScale: scale, devicePixelRatio: 1);
        final gap = SizedBox(height: grid.toDp(3));
        await tester.pumpWidget(
          pixelHarness(
            Padding(
              padding: EdgeInsets.all(grid.toDp(4)),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  const PixelDigits('0123456789', scale: 2),
                  gap,
                  const PixelDigits(
                    '−1+450',
                    scale: 2,
                    color: LimiarColors.jade400,
                  ),
                  gap,
                  const PixelDigits(
                    '12,5k',
                    scale: 3,
                    color: LimiarColors.gold500,
                    shadowColor: LimiarColors.ink900,
                  ),
                  gap,
                  const PixelDigits(
                    '1,2M',
                    scale: 4,
                    color: LimiarColors.gold300,
                    shadowColor: LimiarColors.ink900,
                  ),
                  gap,
                  const PixelDigits('7', color: LimiarColors.crimson300),
                ],
              ),
            ),
          ),
        );
        await expectLater(
          find.byType(Directionality).first,
          matchesGoldenFile('goldens/pixel_digits_artscale$scale.png'),
        );
      });
    }
  });
}
