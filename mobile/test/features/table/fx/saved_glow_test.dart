import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';
import 'package:limiar/features/table/fx/saved_glow.dart';
import 'package:limiar/features/table/fx/table_fx.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../../support/fx_fakes.dart';
import '../../../support/pixel_harness.dart';

/// "Salvo pelo −1" (`docs/05` §5.2): contorno `jade400` pulsando 2× na carta.
void main() {
  FxController controller() => FxController(
        sfx: SfxService(backend: RecordingSfxBackend()),
        haptics: Haptics(RecordingHaptics()),
      );

  Widget host(FxController c, {bool enabled = true, bool reduce = false}) =>
      pixelHarness(
        MediaQuery(
          data: MediaQueryData(disableAnimations: reduce),
          child: FxScope(
            controller: c,
            child: Padding(
              padding: const EdgeInsets.all(20),
              child: SavedGlow(
                enabled: enabled,
                child: const SizedBox(width: 40, height: 60),
              ),
            ),
          ),
        ),
      );

  CardOutlinePainter? outline(WidgetTester tester) => tester
      .widgetList<CustomPaint>(find.byKey(kSavedGlowKey))
      .map((c) => c.painter)
      .whereType<CardOutlinePainter>()
      .firstOrNull;

  testWidgets('sem cue não desenha nada', (tester) async {
    useArtScale(tester, 4);
    final c = controller();
    await tester.pumpWidget(host(c));
    expect(find.byKey(kSavedGlowKey), findsNothing);
    c.dispose();
  });

  testWidgets('o cue acende o contorno jade400: 2 pulsos em 900 ms',
      (tester) async {
    useArtScale(tester, 4);
    final c = controller();
    await tester.pumpWidget(host(c));
    c.emit(const SavedGlowCue());
    await tester.pump();

    final peaks = <double>[];
    var prev = 0.0;
    var rising = true;
    for (var ms = 0; ms < 900; ms += 15) {
      await tester.pump(const Duration(milliseconds: 15));
      final o = outline(tester);
      if (o == null) continue;
      expect(o.color, LimiarColors.jade400);
      expect(o.apDp, 4);
      if (rising && o.opacity < prev) {
        peaks.add(prev);
        rising = false;
      } else if (!rising && o.opacity > prev) {
        rising = true;
      }
      prev = o.opacity;
    }
    expect(peaks, hasLength(2), reason: 'dois pulsos');
    expect(peaks.every((p) => p > 0.95), isTrue);

    await tester.pump(const Duration(milliseconds: 200));
    expect(find.byKey(kSavedGlowKey), findsNothing, reason: 'apagou ao fim');
    await tester.pumpAndSettle();
    c.dispose();
  });

  testWidgets('só a carta habilitada reage', (tester) async {
    useArtScale(tester, 4);
    final c = controller();
    await tester.pumpWidget(host(c, enabled: false));
    c.emit(const SavedGlowCue());
    await tester.pump(const Duration(milliseconds: 100));
    expect(find.byKey(kSavedGlowKey), findsNothing);
    c.dispose();
  });

  testWidgets('"Reduzir movimento": contorno aceso, sem pulsar',
      (tester) async {
    useArtScale(tester, 4);
    final c = controller();
    await tester.pumpWidget(host(c, reduce: true));
    c.emit(const SavedGlowCue());
    await tester.pump();
    for (final ms in <int>[100, 200, 300, 200]) {
      await tester.pump(Duration(milliseconds: ms));
      expect(outline(tester)!.opacity, 1);
    }
    await tester.pumpAndSettle();
    c.dispose();
  });

  testWidgets('flush da fila apaga na hora', (tester) async {
    useArtScale(tester, 4);
    final c = controller();
    await tester.pumpWidget(host(c));
    c.emit(const SavedGlowCue());
    await tester.pump(const Duration(milliseconds: 100));
    expect(find.byKey(kSavedGlowKey), findsOneWidget);
    c.flushes.value++;
    await tester.pump();
    expect(find.byKey(kSavedGlowKey), findsNothing);
    c.dispose();
  });
}
