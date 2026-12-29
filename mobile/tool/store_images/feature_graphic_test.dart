/// Recurso gráfico do Google Play (M4-T53): 1024×500 sem alfa, em duas composições, montado só com
/// o que já existe no jogo (wordmark, cartas, avatares, shader do feltro, cores de `palette.gpl` e
/// Silkscreen). Nenhuma arte nova (`AGENTS.md` §4, regra 13). Sprites em escala inteira, sem filtro.
/// Como refazer: ver `screenshots_test.dart`.
library;

import 'dart:ui' as ui;

import 'package:flutter/services.dart' show rootBundle;
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/table_themes.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/features/table/background/felt_background.dart';

import '../../test/support/table_harness.dart' show loadAppFonts;
import 'png.dart';

const Size _size = Size(1024, 500);
const String _out = '../art/loja/play';

/// Feltro mais claro que o da mesa: fundo escuro some na vitrine do Play.
const TableThemeData _felt = TableThemeData(
  sku: 'theme_graphite',
  deep: LimiarColors.felt800,
  mid: LimiarColors.felt700,
  hi: LimiarColors.felt500,
  borderTint: LimiarColors.felt500,
);

Future<ui.Image> _sprite(String path) async {
  final data = await rootBundle.load('assets/sprites/$path.png');
  final codec = await ui.instantiateImageCodec(data.buffer.asUint8List());
  return (await codec.getNextFrame()).image;
}

/// Sprite em [scale] inteiro, pixel a pixel.
void _draw(Canvas canvas, ui.Image image, Offset at, int scale) {
  final src = Rect.fromLTWH(
    0,
    0,
    image.width.toDouble(),
    image.height.toDouble(),
  );
  canvas.drawImageRect(
    image,
    src,
    at & (src.size * scale.toDouble()),
    Paint()
      ..filterQuality = FilterQuality.none
      ..isAntiAlias = false,
  );
}

void _rect(Canvas canvas, Rect r, Color color) => canvas.drawRect(
  r,
  Paint()
    ..color = color
    ..isAntiAlias = false,
);

/// Texto em Silkscreen Bold, centrado em [center], com sombra chapada de 1 "ap".
void _text(
  Canvas canvas,
  String text,
  Offset center,
  double fontSize,
  Color color, {
  Color? shadow = LimiarColors.ink900,
}) {
  final painter = TextPainter(
    textDirection: TextDirection.ltr,
    text: TextSpan(
      text: text,
      style: TextStyle(
        fontFamily: 'Silkscreen',
        fontWeight: FontWeight.w700,
        fontSize: fontSize,
        height: 1,
        color: color,
        shadows: <Shadow>[
          if (shadow != null)
            Shadow(color: shadow, offset: Offset(fontSize / 8, fontSize / 8)),
        ],
      ),
    ),
  )..layout();
  painter.paint(
    canvas,
    Offset(
      (center.dx - painter.width / 2).roundToDouble(),
      (center.dy - painter.height / 2).roundToDouble(),
    ),
  );
}

/// A placa dourada do limite, como no centro da mesa.
void _limitPlate(Canvas canvas, Rect r, String limit) {
  const b = 8.0;
  _rect(canvas, r.shift(const Offset(b, b)), const Color(0x80000000));
  _rect(canvas, r.inflate(b), LimiarColors.ink900);
  _rect(canvas, r, LimiarColors.gold700);
  _rect(
    canvas,
    Rect.fromLTRB(r.left, r.top, r.right - b, r.bottom - b),
    LimiarColors.gold300,
  );
  _rect(canvas, r.deflate(b), LimiarColors.gold500);
  _text(
    canvas,
    'LIMITE',
    Offset(r.center.dx, r.top + 36),
    24,
    LimiarColors.ink900,
    shadow: null,
  );
  _text(
    canvas,
    limit,
    Offset(r.center.dx, r.center.dy + 18),
    r.height * 0.5,
    LimiarColors.ink900,
    shadow: null,
  );
}

Future<void> _render(
  WidgetTester tester,
  String name,
  Future<void> Function(Canvas) paint,
) async {
  await tester.runAsync(() async {
    final program = await FeltShaderLoader.asset();
    final recorder = ui.PictureRecorder();
    final canvas = Canvas(recorder);
    FeltPainter(
      shader: program.fragmentShader(),
      time: ValueNotifier<double>(7),
      apDp: 4,
      theme: _felt,
      intensity: 0.7,
      vignette: 0.75,
      pulse: 0,
      pulseColor: LimiarColors.gold700,
    ).paint(canvas, _size);
    await paint(canvas);
    final image = await recorder.endRecording().toImage(
      _size.width.toInt(),
      _size.height.toInt(),
    );
    final data = await image.toByteData(format: ui.ImageByteFormat.rawRgba);
    writeRgbPng(
      '$_out/$name.png',
      data!.buffer.asUint8List(),
      image.width,
      image.height,
    );
    image.dispose();
  });
}

void main() {
  setUpAll(loadAppFonts);

  // A: a regra do jogo numa olhada. Três cartas somam o limite (3 + 4 + 2 = 9).
  testWidgets('destaque A: chegar ao limite', (tester) async {
    await _render(tester, 'destaque_a', (canvas) async {
      final wordmark = await _sprite('brand/wordmark_limiar');
      _draw(canvas, wordmark, const Offset(72, 72), 5); // 480×120
      _text(
        canvas,
        'PARE NO LIMITE.',
        const Offset(312, 224),
        32,
        LimiarColors.paper100,
      );
      _limitPlate(canvas, const Rect.fromLTWH(222, 272, 180, 164), '9');
      final cards = <ui.Image>[
        for (final v in <int>[3, 4, 2]) await _sprite('faces/face_$v'),
      ];
      for (var i = 0; i < cards.length; i++) {
        final at = Offset(544 + 100.0 * i, 112 - 24.0 * i);
        _rect(
          canvas,
          (at + const Offset(12, 12)) & const Size(224, 320),
          const Color(0x80000000),
        );
        _rect(
          canvas,
          (at & const Size(224, 320)).inflate(4),
          LimiarColors.ink900,
        );
        _draw(canvas, cards[i], at, 2);
      }
    });
  });

  // B: a mesa. Os personagens em volta do limite da mão.
  testWidgets('destaque B: a mesa', (tester) async {
    await _render(tester, 'destaque_b', (canvas) async {
      final wordmark = await _sprite('brand/wordmark_limiar');
      _draw(canvas, wordmark, const Offset(224, 48), 6); // 576×144
      _limitPlate(canvas, const Rect.fromLTWH(428, 244, 168, 192), '10');
      // avatares de 64 px: os de dentro a ×3, os de fora a ×2, todos na mesma base
      for (final (sku, x, scale) in <(String, double, int)>[
        ('avatar_owl', 72, 2),
        ('avatar_fox', 208, 3),
        ('avatar_cat', 624, 3),
        ('avatar_wolf', 824, 2),
      ]) {
        _draw(
          canvas,
          await _sprite('avatars/$sku'),
          Offset(x, 440 - 64.0 * scale),
          scale,
        );
      }
    });
  });
}
