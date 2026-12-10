import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/background/felt_background.dart';

import '../../../support/pixel_harness.dart';

/// M3-T9: fundo `felt_waves` (`docs/05` §3.2). O `flutter test` roda o shader no backend de
/// software, então os goldens dos 4 temas são o pixel real do `.frag` (evidência para o PO).
void main() {
  late ui.FragmentProgram program;

  Future<ui.FragmentProgram> realLoader() async => program;
  Future<ui.FragmentProgram> failingLoader() async =>
      throw Exception('falha forçada de carregamento');

  Future<void> loadProgram(WidgetTester tester) async {
    program = (await tester.runAsync(FeltShaderLoader.asset))!;
  }

  FeltBackgroundState stateOf(WidgetTester tester) =>
      tester.state<FeltBackgroundState>(find.byType(FeltBackground));

  Widget host(Widget child, {bool disableAnimations = false}) {
    return Directionality(
      textDirection: TextDirection.ltr,
      child: Builder(
        builder: (context) => MediaQuery(
          data: MediaQueryData.fromView(View.of(context))
              .copyWith(disableAnimations: disableAnimations),
          child: PixelGrid(child: child),
        ),
      ),
    );
  }

  group('fallback', () {
    testWidgets('falha de carregamento → ColoredBox liso, sem Ticker', (
      tester,
    ) async {
      await tester.pumpWidget(
        host(const FeltBackground(loader: _throwing, child: SizedBox.expand())),
      );
      await tester.pump();
      final s = stateOf(tester);
      expect(s.loadFailed, isTrue);
      expect(s.usingShader, isFalse);
      expect(s.isAnimating, isFalse);
      expect(tester.hasRunningAnimations, isFalse);
      final box = tester.widget<ColoredBox>(
        find.descendant(
          of: find.byType(FeltBackground),
          matching: find.byType(ColoredBox),
        ),
      );
      expect(box.color, LimiarColors.felt900);
      final paint = tester.widget<CustomPaint>(
        find.descendant(
          of: find.byType(FeltBackground),
          matching: find.byType(CustomPaint),
        ),
      );
      expect(paint.painter, isNull);
    });

    testWidgets('fallback do lobby usa abyss', (tester) async {
      await tester.pumpWidget(
        host(
          FeltBackground(
            loader: failingLoader,
            fallbackColor: LimiarColors.abyss,
          ),
        ),
      );
      await tester.pump();
      expect(stateOf(tester).loadFailed, isTrue);
      expect(
        tester
            .widget<ColoredBox>(
              find.descendant(
                of: find.byType(FeltBackground),
                matching: find.byType(ColoredBox),
              ),
            )
            .color,
        LimiarColors.abyss,
      );
    });

    testWidgets('carregador padrão não liga o shader em flutter test', (
      tester,
    ) async {
      await expectLater(
        FeltShaderLoader.platformDefault(),
        throwsA(isA<FeltShaderDisabled>()),
      );
      await tester.pumpWidget(host(const FeltBackground()));
      await tester.pump();
      expect(stateOf(tester).loadFailed, isTrue);
      expect(tester.hasRunningAnimations, isFalse);
    });

    testWidgets('fallback pinta o mesmo pixel que o ColoredBox de antes', (
      tester,
    ) async {
      useArtScale(tester, 3, heightAp: 40);
      await tester.pumpWidget(
        host(
          RepaintBoundary(
            key: const Key('bg'),
            child: FeltBackground(loader: failingLoader),
          ),
        ),
      );
      await tester.pump();
      final bytes = await tester.runAsync(() async {
        final boundary = tester.renderObject<RenderRepaintBoundary>(
          find.byKey(const Key('bg')),
        );
        final img = await boundary.toImage();
        final data = await img.toByteData();
        img.dispose();
        return data!;
      });
      // RGBA do primeiro e do último pixel = felt900 (#0E1B17)
      for (final o in <int>[0, bytes!.lengthInBytes - 4]) {
        expect(
          <int>[
            bytes.getUint8(o),
            bytes.getUint8(o + 1),
            bytes.getUint8(o + 2),
            bytes.getUint8(o + 3),
          ],
          <int>[0x0E, 0x1B, 0x17, 0xFF],
        );
      }
    });
  });

  group('relógio do shader', () {
    testWidgets('carrega, anima e o filho não remonta', (tester) async {
      await loadProgram(tester);
      final key = GlobalKey<_CounterState>();
      await tester.pumpWidget(
        host(FeltBackground(loader: realLoader, child: _Counter(key: key))),
      );
      final before = key.currentState;
      await tester.pump();
      final s = stateOf(tester);
      expect(s.usingShader, isTrue);
      expect(s.isAnimating, isTrue);
      expect(key.currentState, same(before));
      await tester.pump(const Duration(seconds: 2));
      expect(s.time, closeTo(2, 0.05));
      final paint = tester.widget<CustomPaint>(
        find.descendant(
          of: find.byType(FeltBackground),
          matching: find.byType(CustomPaint),
        ),
      );
      expect(paint.painter, isA<FeltPainter>());
      await tester.pumpWidget(const SizedBox());
    });

    testWidgets('Reduzir movimento: quadro estático, nenhum frame pedido', (
      tester,
    ) async {
      await loadProgram(tester);
      await tester.pumpWidget(
        host(
          FeltBackground(loader: realLoader),
          disableAnimations: true,
        ),
      );
      await tester.pump();
      final s = stateOf(tester);
      expect(s.usingShader, isTrue);
      expect(s.isAnimating, isFalse);
      expect(tester.hasRunningAnimations, isFalse);
      await tester.pump(const Duration(seconds: 3));
      expect(s.time, 0);

      // desligar o ajuste retoma; religar congela no tempo atual
      await tester.pumpWidget(host(FeltBackground(loader: realLoader)));
      expect(s.isAnimating, isTrue);
      await tester.pump(const Duration(seconds: 1));
      await tester.pump(const Duration(seconds: 1));
      final frozen = s.time;
      expect(frozen, greaterThan(0.9));
      await tester.pumpWidget(
        host(FeltBackground(loader: realLoader), disableAnimations: true),
      );
      expect(s.isAnimating, isFalse);
      await tester.pump(const Duration(seconds: 2));
      expect(s.time, frozen);
    });

    testWidgets('reduceMotion explícito vence o MediaQuery', (tester) async {
      await loadProgram(tester);
      await tester.pumpWidget(
        host(FeltBackground(loader: realLoader, reduceMotion: true)),
      );
      await tester.pump();
      expect(stateOf(tester).isAnimating, isFalse);
    });

    testWidgets('background para o relógio; resumed continua de onde parou', (
      tester,
    ) async {
      await loadProgram(tester);
      await tester.pumpWidget(host(FeltBackground(loader: realLoader)));
      await tester.pump();
      final s = stateOf(tester);
      await tester.pump(const Duration(seconds: 1));
      await tester.pump(const Duration(seconds: 1));
      expect(s.isAnimating, isTrue);

      for (final state in <AppLifecycleState>[
        AppLifecycleState.inactive,
        AppLifecycleState.hidden,
        AppLifecycleState.paused,
      ]) {
        tester.binding.handleAppLifecycleStateChanged(state);
        expect(s.isAnimating, isFalse, reason: '$state');
      }
      final paused = s.time;
      expect(tester.hasRunningAnimations, isFalse);
      await tester.pump(const Duration(seconds: 8));
      expect(s.time, paused);

      tester.binding.handleAppLifecycleStateChanged(AppLifecycleState.resumed);
      expect(s.isAnimating, isTrue);
      await tester.pump();
      await tester.pump(const Duration(seconds: 1));
      expect(s.time, closeTo(paused + 1, 0.05));
    });

    testWidgets('animate: false (Loja) → estático', (tester) async {
      await loadProgram(tester);
      await tester.pumpWidget(
        host(FeltBackground(loader: realLoader, animate: false)),
      );
      await tester.pump();
      expect(stateOf(tester).usingShader, isTrue);
      expect(stateOf(tester).isAnimating, isFalse);
    });

    testWidgets('raster médio > 12 ms em 120 frames congela uTime', (
      tester,
    ) async {
      await loadProgram(tester);
      await tester.pumpWidget(host(FeltBackground(loader: realLoader)));
      await tester.pump();
      final s = stateOf(tester);
      s.debugReportTimings(List.filled(119, _frame(rasterMs: 20)));
      expect(s.degraded, isFalse);
      s.debugReportTimings(<ui.FrameTiming>[_frame(rasterMs: 20)]);
      expect(s.degraded, isTrue);
      expect(s.isAnimating, isFalse);
    });
  });

  group('RasterBudgetMonitor', () {
    test('janela de 120 frames, média estrita > 12 ms', () {
      final m = RasterBudgetMonitor();
      expect(m.add(List.filled(120, _frame(rasterMs: 12))), isFalse);
      expect(m.add(List.filled(60, _frame(rasterMs: 4))), isFalse);
      expect(m.add(List.filled(60, _frame(rasterMs: 21))), isTrue);
    });
  });

  group('temas (docs/05 §2.2)', () {
    test('os 4 SKUs, na ordem do doc', () {
      expect(
        TableThemeData.all.map((t) => t.sku),
        <String>[
          'theme_graphite',
          'theme_night_neon',
          'theme_copper',
          'theme_aurora',
        ],
      );
    });

    // Prints para o PO aprovar o visual (não são asset do app): 180×320 ap em artScale 3
    // (540×960 px), `uTime` = 20 s, intensidade da mesa. O último usa `uPulse` de estouro.
    for (final theme in TableThemeData.all) {
      testWidgets('golden ${theme.sku}', (tester) async {
        await loadProgram(tester);
        useArtScale(tester, 3, heightAp: 320);
        await tester.pumpWidget(
          host(
            RepaintBoundary(
              key: const Key('felt'),
              child: FeltBackground(loader: realLoader, theme: theme),
            ),
          ),
        );
        await tester.pump();
        await tester.pump(const Duration(seconds: 20));
        await expectLater(
          find.byKey(const Key('felt')),
          matchesGoldenFile('goldens/felt_${theme.sku}.png'),
        );
        await tester.pumpWidget(const SizedBox());
      });
    }

    testWidgets('golden do lobby (intensidade 0,25) com pulso de estouro', (
      tester,
    ) async {
      await loadProgram(tester);
      useArtScale(tester, 3, heightAp: 320);
      await tester.pumpWidget(
        host(
          RepaintBoundary(
            key: const Key('felt'),
            child: FeltBackground(
              loader: realLoader,
              intensity: FeltBackground.lobbyIntensity,
              pulse: 0.5,
              reduceMotion: true,
            ),
          ),
        ),
      );
      await tester.pump();
      await expectLater(
        find.byKey(const Key('felt')),
        matchesGoldenFile('goldens/felt_lobby_pulse.png'),
      );
    });
  });
}

Future<ui.FragmentProgram> _throwing() async =>
    throw StateError('shader indisponível');

ui.FrameTiming _frame({required int rasterMs}) => ui.FrameTiming(
      vsyncStart: 0,
      buildStart: 0,
      buildFinish: 0,
      rasterStart: 0,
      rasterFinish: rasterMs * 1000,
      rasterFinishWallTime: rasterMs * 1000,
    );

class _Counter extends StatefulWidget {
  const _Counter({super.key});

  @override
  State<_Counter> createState() => _CounterState();
}

class _CounterState extends State<_Counter> {
  @override
  Widget build(BuildContext context) => const SizedBox.expand();
}
