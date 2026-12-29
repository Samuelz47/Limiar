/// Capturas de tela reais do app em teste: os prints do tutorial (`docs/05` §4.11.3) e, na M4-T53,
/// as capturas da loja. Tela e densidade vêm do [CaptureSpec]; o destino é o caminho do golden
/// (gravado com `--update-goldens`, conferido sem ele).
library;

import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';

import 'table_harness.dart';

/// Tela de [logical] dp a [dpr]: o PNG inteiro sai com `logical × dpr` pixels.
class CaptureSpec {
  const CaptureSpec(this.logical, this.dpr, {this.safe = EdgeInsets.zero});

  /// Prints do tutorial: 720 px de largura.
  static const CaptureSpec tutorial = CaptureSpec(Size(360, 640), 2);

  /// Capturas da loja: 1080 × 1920.
  static const CaptureSpec store = CaptureSpec(Size(360, 640), 3);

  final Size logical;
  final double dpr;
  final EdgeInsets safe;
}

const Key _boundary = Key('capture-boundary');

/// Monta [child] (qualquer tela) na tela de [spec], parada ("Reduzir movimento"), para o print ser
/// sempre o mesmo.
Future<void> mountForCapture(
  WidgetTester tester,
  CaptureSpec spec,
  Widget child,
) async {
  useScreen(tester, logical: spec.logical, dpr: spec.dpr, safe: spec.safe);
  tester.platformDispatcher.accessibilityFeaturesTestValue =
      const FakeAccessibilityFeatures(disableAnimations: true);
  addTearDown(tester.platformDispatcher.clearAccessibilityFeaturesTestValue);
  await tester.pumpWidget(RepaintBoundary(key: _boundary, child: child));
  await settleImages(tester);
  expect(tester.takeException(), isNull);
}

/// Compara (ou grava) em [golden] a tela montada: inteira, ou só [crop] (dp). Com [focus],
/// escurece o resto e põe a moldura dourada em volta de cada retângulo.
Future<void> expectCapture(
  WidgetTester tester,
  CaptureSpec spec,
  String golden, {
  Rect? crop,
  List<Rect> focus = const <Rect>[],
}) async {
  final render = tester.renderObject<RenderRepaintBoundary>(
    find.byKey(_boundary),
  );
  final dpr = spec.dpr;
  Rect px(Rect r) => Rect.fromLTRB(
    (r.left * dpr).roundToDouble(),
    (r.top * dpr).roundToDouble(),
    (r.right * dpr).roundToDouble(),
    (r.bottom * dpr).roundToDouble(),
  );
  final image = (await tester.runAsync(() async {
    final full = await render.toImage(pixelRatio: dpr);
    final source = px(crop ?? Offset.zero & spec.logical);
    final out = Offset.zero & source.size;
    final recorder = ui.PictureRecorder();
    final canvas = Canvas(recorder);
    canvas.drawImageRect(full, source, out, Paint());
    if (focus.isNotEmpty) {
      final holes = <Rect>[
        for (final f in focus) px(f).shift(-source.topLeft).intersect(out),
      ];
      var shade = Path()..addRect(out);
      for (final h in holes) {
        shade = Path.combine(
          PathOperation.difference,
          shade,
          Path()..addRect(h),
        );
      }
      canvas.drawPath(shade, Paint()..color = const Color(0x8C000000));
      for (final h in holes) {
        canvas.drawRect(
          h.deflate(dpr),
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 2 * dpr
            ..color = LimiarColors.gold500,
        );
      }
    }
    final cropped = await recorder.endRecording().toImage(
      source.width.toInt(),
      source.height.toInt(),
    );
    full.dispose();
    return cropped;
  }))!;
  await expectLater(image, matchesGoldenFile(golden));
}
