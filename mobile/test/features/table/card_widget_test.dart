import 'dart:io';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/motion.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/widgets/card_sprite.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../support/card_harness.dart';
import '../../support/pixel_harness.dart';

CardWidgetState _state(WidgetTester tester) =>
    tester.state<CardWidgetState>(find.byType(CardWidget));

/// Translação e escala da transformação atual.
({double tx, double ty, double sx, double sy}) _decompose(Matrix4 m) => (
  tx: m.getTranslation().x,
  ty: m.getTranslation().y,
  sx: math.sqrt(m.entry(0, 0) * m.entry(0, 0) + m.entry(1, 0) * m.entry(1, 0)),
  sy: math.sqrt(m.entry(0, 1) * m.entry(0, 1) + m.entry(1, 1) * m.entry(1, 1)),
);

/// Carta num harness em artScale 4 com dpr 1 (1 ap = 4 dp), afastada da borda.
Widget _card(CardWidget card) =>
    pixelHarness(Padding(padding: const EdgeInsets.all(40), child: card));

bool _isOutline(Element e) =>
    e.widget is CustomPaint &&
    (e.widget as CustomPaint).painter is CardOutlinePainter;

void main() {
  group('sprites', () {
    test('caminhos de face e verso (docs/05 §3.3)', () {
      expect(
        CardSprites.faceAsset(-1, CardSize.normal),
        'assets/sprites/faces/face_m1.png',
      );
      expect(
        CardSprites.faceAsset(7, CardSize.mini),
        'assets/sprites/faces/face_7_mini.png',
      );
      expect(
        CardSprites.backAsset('back_constellation', CardSize.mini),
        'assets/sprites/backs/back_constellation_mini.png',
      );
      expect(
        () => CardSprites.faceAsset(0, CardSize.normal),
        throwsArgumentError,
      );
      expect(
        () => CardSprites.faceAsset(8, CardSize.normal),
        throwsArgumentError,
      );
    });

    test('todo sprite que o widget pede existe, nas dimensões HD de D-019', () {
      for (final size in CardSize.values) {
        final paths = [
          for (final v in CardSprites.values) CardSprites.faceAsset(v, size),
          for (final sku in CardSprites.shippedBacks)
            CardSprites.backAsset(sku, size),
        ];
        for (final path in paths) {
          final bytes = File(path).readAsBytesSync();
          // cabeçalho IHDR do PNG: largura e altura big-endian nos bytes 16–23
          final data = ByteData.sublistView(bytes);
          expect(data.getUint32(16), size.spriteWidthPx, reason: path);
          expect(data.getUint32(20), size.spriteHeightPx, reason: path);
        }
      }
    });

    test('tamanhos em ap: normal 28×40, mini 14×20', () {
      expect([CardSize.normal.widthAp, CardSize.normal.heightAp], [28, 40]);
      expect([CardSize.mini.widthAp, CardSize.mini.heightAp], [14, 20]);
    });

    test('valor no canto: −1 com sinal de menos (nunca só cor)', () {
      expect(CardSprites.valueText(-1), '−1');
      expect(CardSprites.valueText(5), '5');
    });

    testWidgets('verso back_plain (padrão) usa o sprite, sem fallback', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget()));
      expect(find.byType(CardBackFallback), findsNothing);
      expect(find.byType(Image), findsOneWidget);
    });

    testWidgets('SKU de verso desconhecido cai no fallback em código', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        _card(const CardWidget(backSku: 'back_inexistente')),
      );
      expect(find.byType(CardBackFallback), findsOneWidget);
      expect(find.byType(Image), findsNothing);
    });

    testWidgets('mini aberta mostra PixelDigits escala 1 no canto', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        _card(const CardWidget(value: -1, size: CardSize.mini)),
      );
      final digits = tester.widget<PixelDigits>(find.byType(PixelDigits));
      expect(digits.text, '−1');
      expect(digits.scale, 1);
    });

    testWidgets('face normal não usa PixelDigits (valor vem no sprite)', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 3)));
      expect(find.byType(PixelDigits), findsNothing);
      final image = tester.widget<Image>(find.byType(Image));
      expect(image.filterQuality, FilterQuality.none);
      expect(image.isAntiAlias, isFalse);
    });
  });

  group('escala (docs/05 §2.4, D-039)', () {
    for (final scale in [3, 4, 5, 6, 7, 8]) {
      testWidgets(
        'artScale $scale: carta ocupa 28×40 ap e o canto fica na grade',
        (tester) async {
          useArtScale(tester, scale, dpr: 2, heightAp: 60);
          final grid = PixelGridData(artScale: scale, devicePixelRatio: 2);
          await pumpCards(
            tester,
            pixelHarness(
              Padding(
                // deslocamento fracionário de propósito: o PixelSnap acerta o desenho
                padding: EdgeInsets.fromLTRB(
                  grid.toDp(3.4),
                  grid.toDp(2.6),
                  0,
                  0,
                ),
                child: const CardWidget(value: 4),
              ),
            ),
          );
          final box = tester.getSize(find.byType(CardWidget));
          expect(box.width * 2, 28 * scale);
          expect(box.height * 2, 40 * scale);
          final snap = tester.renderObject<RenderPixelSnap>(
            find.descendant(
              of: find.byType(CardWidget),
              matching: find.byType(PixelSnap),
            ),
          );
          final drawn = snap.localToGlobal(Offset.zero) + snap.debugSnapDelta;
          expect(
            drawn.dx / grid.ap,
            closeTo((drawn.dx / grid.ap).roundToDouble(), 1e-9),
          );
          expect(
            drawn.dy / grid.ap,
            closeTo((drawn.dy / grid.ap).roundToDouble(), 1e-9),
          );
        },
      );
    }
  });

  group('movimento (docs/05 §5.1)', () {
    testWidgets('seleção: sobe 6 ap e escala 1,06 com mola; volta ao soltar', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 5)));
      var m = _decompose(_state(tester).debugTransform);
      expect(m.ty, 0);
      expect(m.sx, 1);

      await tester.pumpWidget(
        _card(const CardWidget(value: 5, selected: true)),
      );
      await tester.pump(const Duration(milliseconds: 16));
      expect(_state(tester).debugMoving, isTrue);
      await tester.pumpAndSettle();
      m = _decompose(_state(tester).debugTransform);
      expect(m.ty, closeTo(-6 * 4, 0.05)); // −6 ap × 4 dp
      expect(m.sx, closeTo(1.06, 1e-3));
      expect(m.sy, closeTo(1.06, 1e-3));
      expect(_state(tester).debugMoving, isFalse);

      await tester.pumpWidget(_card(const CardWidget(value: 5)));
      await tester.pumpAndSettle();
      m = _decompose(_state(tester).debugTransform);
      expect(m.ty, closeTo(0, 0.05));
    });

    testWidgets(
      'mola da seleção tem overshoot leve (stiffness 520, damping 26)',
      (tester) async {
        useArtScale(tester, 4);
        await tester.pumpWidget(_card(const CardWidget(value: 5)));
        await tester.pumpWidget(
          _card(const CardWidget(value: 5, selected: true)),
        );
        var minTy = 0.0;
        for (var i = 0; i < 60; i++) {
          await tester.pump(const Duration(milliseconds: 8));
          minTy = math.min(minTy, _decompose(_state(tester).debugTransform).ty);
        }
        // ζ = 26 / (2·√520) ≈ 0,57: passa um pouco do alvo (−24 dp) antes de assentar
        expect(minTy, lessThan(-24));
        expect(minTy, greaterThan(-24 * 1.2));
      },
    );

    testWidgets('escurecer: brilho vai a 70%', (tester) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 2)));
      expect(_state(tester).debugBrightness, 1);
      await tester.pumpWidget(_card(const CardWidget(value: 2, dimmed: true)));
      await tester.pumpAndSettle();
      expect(_state(tester).debugBrightness, closeTo(0.70, 1e-3));
    });

    testWidgets(
      'flip: scaleX 1 → 0 em 90 ms, troca o lado, 0 → 1 e overshoot',
      (tester) async {
        useArtScale(tester, 4);
        await tester.pumpWidget(_card(const CardWidget()));
        expect(_state(tester).debugShownValue, isNull);

        await tester.pumpWidget(_card(const CardWidget(value: 6)));
        await tester.pump(const Duration(milliseconds: 45));
        final half = _decompose(_state(tester).debugTransform).sx;
        expect(half, inExclusiveRange(0, 1));
        expect(_state(tester).debugShownValue, isNull, reason: 'ainda o verso');

        await tester.pump(const Duration(milliseconds: 50)); // passa dos 90 ms
        await tester.pump(const Duration(milliseconds: 1));
        expect(_state(tester).debugShownValue, 6, reason: 'trocou para a face');

        var maxSx = 0.0;
        for (var i = 0; i < 40; i++) {
          await tester.pump(const Duration(milliseconds: 8));
          maxSx = math.max(maxSx, _decompose(_state(tester).debugTransform).sx);
        }
        expect(maxSx, greaterThan(1.02)); // overshoot de mola
        expect(maxSx, lessThan(1.15)); // leve (≈ 10%)
        await tester.pumpAndSettle();
        expect(_decompose(_state(tester).debugTransform).sx, closeTo(1, 1e-3));
      },
    );

    testWidgets('flip escalonado: espera flipDelay e só então vira', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget()));
      await tester.pumpWidget(
        _card(
          const CardWidget(value: 6, flipDelay: Duration(milliseconds: 120)),
        ),
      );
      await tester.pump(const Duration(milliseconds: 100));
      expect(_decompose(_state(tester).debugTransform).sx, 1, reason: 'espera');
      expect(_state(tester).debugShownValue, isNull);

      await tester.pump(
        const Duration(milliseconds: 20),
      ); // o timer dispara (120 ms)
      await tester.pump(const Duration(milliseconds: 1)); // 1º frame do flip
      await tester.pump(const Duration(milliseconds: 45)); // metade do flip
      expect(
        _decompose(_state(tester).debugTransform).sx,
        inExclusiveRange(0, 1),
      );
      await tester.pumpAndSettle();
      expect(_state(tester).debugShownValue, 6);
    });

    testWidgets('flip escalonado: um flip novo cancela o que esperava', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget()));
      await tester.pumpWidget(
        _card(
          const CardWidget(value: 6, flipDelay: Duration(milliseconds: 120)),
        ),
      );
      await tester.pumpWidget(_card(const CardWidget())); // voltou ao verso
      await tester.pump(const Duration(milliseconds: 400));
      expect(_state(tester).debugShownValue, isNull);
      await tester.pumpAndSettle();
    });

    testWidgets('desistir: desliza 12 ap, inclina 8° e some em 220 ms', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 3)));
      await tester.pumpWidget(_card(const CardWidget(value: 3, folded: true)));
      await tester.pump(const Duration(milliseconds: 110));
      final mid = _state(tester).debugTransform;
      expect(mid.getTranslation().y, inExclusiveRange(0, 12 * 4));
      expect(find.byType(Opacity), findsOneWidget);
      expect(
        tester.widget<Opacity>(find.byType(Opacity)).opacity,
        inExclusiveRange(0, 1),
      );

      await tester.pump(const Duration(milliseconds: 120));
      final end = _state(tester).debugTransform;
      expect(end.getTranslation().y, closeTo(12 * 4, 1e-6));
      expect(math.asin(end.entry(1, 0)), closeTo(8 * math.pi / 180, 1e-9));
      expect(tester.widget<Opacity>(find.byType(Opacity)).opacity, 0);
    });

    testWidgets('desistir: já desistida ao nascer não anima (snapshot)', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 3, folded: true)));
      expect(tester.widget<Opacity>(find.byType(Opacity)).opacity, 0);
      expect(tester.hasRunningAnimations, isFalse);
    });

    testWidgets('desistir com "Reduzir movimento": só apaga, em 150 ms', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        _card(const CardWidget(value: 3, reduceMotion: true)),
      );
      await tester.pumpWidget(
        _card(const CardWidget(value: 3, folded: true, reduceMotion: true)),
      );
      await tester.pump(const Duration(milliseconds: 160));
      expect(_state(tester).debugTransform.getTranslation().y, 0);
      expect(tester.widget<Opacity>(find.byType(Opacity)).opacity, 0);
    });

    testWidgets('melhor mão: sobe 4 ap e acende a borda gold500', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 5)));
      expect(find.byType(CustomPaint).evaluate().where(_isOutline), isEmpty);

      await tester.pumpWidget(
        _card(const CardWidget(value: 5, bestHand: true)),
      );
      await tester.pumpAndSettle();
      expect(
        _state(tester).debugTransform.getTranslation().y,
        closeTo(-16, 1e-3),
      );
      final outline = tester
          .widgetList<CustomPaint>(find.byType(CustomPaint))
          .map((c) => c.painter)
          .whereType<CardOutlinePainter>()
          .single;
      expect(outline.color, LimiarColors.gold500);
      expect(outline.apDp, 4);

      await tester.pumpWidget(_card(const CardWidget(value: 5)));
      await tester.pumpAndSettle();
      expect(
        _state(tester).debugTransform.getTranslation().y,
        closeTo(0, 1e-3),
      );
    });

    testWidgets('distribuir: nasce no baralho girada −12° e voa até o slot', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        _card(
          const CardWidget(
            value: 3,
            dealFrom: Offset(100, -200),
            dealDelay: CardMotion.dealStagger,
          ),
        ),
      );
      var m = _state(tester).debugTransform;
      expect(m.getTranslation().x, 100);
      expect(m.getTranslation().y, -200);
      // rotação −12°: entry(1, 0) = sin(rz)
      expect(math.asin(m.entry(1, 0)), closeTo(-12 * math.pi / 180, 1e-9));

      await tester.pump(const Duration(milliseconds: 60)); // ainda no atraso
      expect(_state(tester).debugTransform.getTranslation().x, 100);

      await tester.pumpAndSettle();
      m = _state(tester).debugTransform;
      expect(m.getTranslation().x, closeTo(0, 0.05));
      expect(m.getTranslation().y, closeTo(0, 0.05));
      expect(_state(tester).debugMoving, isFalse);
    });

    testWidgets('tilt: dedo à direita gira em Y; ao soltar volta com mola', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(_card(const CardWidget(value: 4, tilt: true)));
      final rect = tester.getRect(find.byType(CardWidget));
      final gesture = await tester.startGesture(
        rect.centerRight - const Offset(1, 0),
      );
      await tester.pump();
      final m = _state(tester).debugTransform;
      expect(m.entry(3, 2), isNot(0)); // perspectiva
      expect(find.byType(CustomPaint), findsWidgets);
      expect(
        find.byWidgetPredicate(
          (w) => w is CustomPaint && w.painter is CardGlarePainter,
        ),
        findsOneWidget,
      );
      // rotateY(+θ): entry(0, 2) = sin(θ) > 0 ao tocar a borda direita
      expect(m.entry(0, 2), greaterThan(0));

      await gesture.up();
      await tester.pump(const Duration(milliseconds: 16));
      expect(_state(tester).debugMoving, isTrue);
      await tester.pumpAndSettle();
      expect(_state(tester).debugTransform, Matrix4.identity());
      expect(
        find.byWidgetPredicate(
          (w) => w is CustomPaint && w.painter is CardGlarePainter,
        ),
        findsNothing,
      );
    });

    testWidgets('tocar chama onTap (o widget não decide a seleção)', (
      tester,
    ) async {
      useArtScale(tester, 4);
      var taps = 0;
      await tester.pumpWidget(_card(CardWidget(value: 4, onTap: () => taps++)));
      await tester.tap(find.byType(CardWidget));
      expect(taps, 1);
      expect(_state(tester).widget.selected, isFalse);
    });

    testWidgets('idle: oscila ±1 ap e ±1° com relógio compartilhado', (
      tester,
    ) async {
      useArtScale(tester, 4);
      final clock = ValueNotifier<Duration>(Duration.zero);
      addTearDown(clock.dispose);
      await tester.pumpWidget(
        _card(CardWidget(value: 4, idle: true, idleClock: clock, idleSeed: 2)),
      );
      var maxTy = 0.0, maxRz = 0.0;
      for (var ms = 0; ms <= 8000; ms += 20) {
        clock.value = Duration(milliseconds: ms);
        await tester.pump();
        final m = _state(tester).debugTransform;
        maxTy = math.max(maxTy, m.getTranslation().y.abs());
        maxRz = math.max(maxRz, math.asin(m.entry(1, 0)).abs());
      }
      expect(maxTy, closeTo(4, 0.05)); // 1 ap
      expect(maxRz, closeTo(math.pi / 180, 1e-3)); // 1°
      expect(_state(tester).debugMoving, isTrue);
    });

    testWidgets('idle: período em [2,4 s; 3,2 s] e fase diferente por seed', (
      tester,
    ) async {
      useArtScale(tester, 4);
      final clock = ValueNotifier<Duration>(const Duration(seconds: 1));
      addTearDown(clock.dispose);
      final ys = <double>[];
      for (final seed in [0, 1, 2]) {
        await tester.pumpWidget(
          _card(
            CardWidget(
              key: ValueKey(seed),
              value: 4,
              idle: true,
              idleClock: clock,
              idleSeed: seed,
            ),
          ),
        );
        ys.add(_state(tester).debugTransform.getTranslation().y);
      }
      expect(ys.toSet(), hasLength(3));
    });

    testWidgets('reduzir movimento: sem idle, sem tilt e molas em 150 ms', (
      tester,
    ) async {
      useArtScale(tester, 4);
      await tester.pumpWidget(
        _card(
          const CardWidget(
            value: 4,
            idle: true,
            tilt: true,
            reduceMotion: true,
          ),
        ),
      );
      // sem idle: nada se move e pumpAndSettle termina
      await tester.pumpAndSettle();
      expect(_state(tester).debugMoving, isFalse);
      await tester.startGesture(tester.getCenter(find.byType(CardWidget)));
      await tester.pump();
      expect(_state(tester).debugTransform, Matrix4.identity());

      await tester.pumpWidget(
        _card(
          const CardWidget(
            value: 4,
            idle: true,
            tilt: true,
            selected: true,
            reduceMotion: true,
          ),
        ),
      );
      await tester.pump(const Duration(milliseconds: 151));
      expect(_state(tester).debugMoving, isFalse);
      expect(_decompose(_state(tester).debugTransform).ty, closeTo(-24, 1e-9));
    });

    testWidgets('semântica: valor ou "carta fechada"', (tester) async {
      useArtScale(tester, 4);
      final handle = tester.ensureSemantics();
      await tester.pumpWidget(_card(const CardWidget(value: -1)));
      expect(find.bySemanticsLabel('carta −1'), findsOneWidget);
      await tester.pumpWidget(_card(const CardWidget()));
      expect(find.bySemanticsLabel('carta fechada'), findsOneWidget);
      handle.dispose();
    });
  });
}
