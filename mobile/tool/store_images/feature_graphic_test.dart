/// Recurso gráfico do Google Play: 1024×500 sem alfa, em duas composições da Clareira, montado só
/// com o que já existe no repositório (cenários em `assets/clareira/`, cartas, wordmark, avatares
/// da Clareira, cores do tema e Silkscreen). Nenhuma arte nova (`AGENTS.md` §4, regra 13). Todo
/// sprite pixel art é desenhado em escala inteira e sem filtro (`FilterQuality.none`).
/// Como refazer: ver `screenshots_test.dart`.
library;

import 'dart:ui' as ui;

import 'package:flutter/services.dart' show rootBundle;
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/features/table/widgets/clareira.dart';

import '../../test/support/table_harness.dart' show loadAppFonts;
import 'png.dart';

const Size _size = Size(1024, 500);
const String _out = '../art/loja/play';

Future<ui.Image> _asset(String path) async {
  final data = await rootBundle.load('assets/$path');
  final codec = await ui.instantiateImageCodec(data.buffer.asUint8List());
  return (await codec.getNextFrame()).image;
}

/// Desenha [image] em [scale] inteiro, pixel a pixel, sem filtro.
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

/// Desenha um recorte [src] de [image] em [scale] inteiro, sem filtro.
void _drawSlice(
  Canvas canvas,
  ui.Image image,
  Rect src,
  Offset at,
  int scale, {
  bool flipX = false,
}) {
  final dst = at & (src.size * scale.toDouble());
  if (flipX) {
    canvas
      ..save()
      ..translate(dst.left + dst.right, 0)
      ..scale(-1, 1);
  }
  canvas.drawImageRect(
    image,
    src,
    dst,
    Paint()
      ..filterQuality = FilterQuality.none
      ..isAntiAlias = false,
  );
  if (flipX) canvas.restore();
}

void _rect(Canvas canvas, Rect r, Color color) => canvas.drawRect(
  r,
  Paint()
    ..color = color
    ..isAntiAlias = false,
);

/// Texto em Silkscreen Bold, centrado em [center], com contorno/sombra forte para leitura em
/// miniatura.
void _text(
  Canvas canvas,
  String text,
  Offset center,
  double fontSize,
  Color color, {
  Color? shadow = LimiarColors.ink900,
  double shadowOffset = 4,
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
          if (shadow != null) ...<Shadow>[
            Shadow(color: shadow, offset: Offset(shadowOffset, shadowOffset)),
            Shadow(color: shadow, offset: const Offset(-2, 0)),
            Shadow(color: shadow, offset: const Offset(2, 0)),
            Shadow(color: shadow, offset: const Offset(0, -2)),
            Shadow(color: shadow, offset: const Offset(0, 2)),
          ],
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

/// Placa do limite com a moldura tripla da Clareira (bronze, casca, ouro) e miolo verde escuro.
void _limitPlate(Canvas canvas, Rect r, String limit) {
  const b = 4.0;
  _rect(canvas, r.shift(const Offset(0, 6)), const Color(0xBB061610));
  _rect(canvas, r, Clareira.bronze);
  _rect(canvas, r.deflate(b), Clareira.bark);
  _rect(canvas, r.deflate(b * 2), Clareira.goldEdge);
  final inner = r.deflate(b * 3);
  canvas.drawRect(
    inner,
    Paint()
      ..isAntiAlias = false
      ..shader = const LinearGradient(
        begin: Alignment.topCenter,
        end: Alignment.bottomCenter,
        colors: <Color>[Color(0xFF1F4B36), Color(0xFF0A241C)],
      ).createShader(inner),
  );
  _text(
    canvas,
    'LIMITE',
    Offset(r.center.dx, r.top + 36),
    20,
    Clareira.gold,
    shadowOffset: 3,
  );
  _text(
    canvas,
    limit,
    Offset(r.center.dx, r.center.dy + 16),
    r.height * 0.48,
    Clareira.cream,
    shadowOffset: 4,
  );
}

/// Desenha o wordmark com sombra escura de pixel atrás, em escala inteira.
void _drawWordmark(Canvas canvas, ui.Image wordmark, Offset at, int scale) {
  final src = Rect.fromLTWH(
    0,
    0,
    wordmark.width.toDouble(),
    wordmark.height.toDouble(),
  );
  final dst = at & (src.size * scale.toDouble());
  canvas.drawImageRect(
    wordmark,
    src,
    dst.shift(Offset(scale.toDouble(), scale.toDouble())),
    Paint()
      ..filterQuality = FilterQuality.none
      ..isAntiAlias = false
      ..colorFilter = const ColorFilter.mode(
        Color(0xCC061610),
        BlendMode.srcIn,
      ),
  );
  _draw(canvas, wordmark, at, scale);
}

/// Desenha [avatar] (64×64) com leve sombra escura atrás em [scale] inteiro.
void _drawAvatar(Canvas canvas, ui.Image avatar, Offset at, int scale) {
  final src = Rect.fromLTWH(
    0,
    0,
    avatar.width.toDouble(),
    avatar.height.toDouble(),
  );
  final dst = at & (src.size * scale.toDouble());
  canvas.drawImageRect(
    avatar,
    src,
    dst.shift(Offset(0, scale * 2.0)),
    Paint()
      ..filterQuality = FilterQuality.none
      ..isAntiAlias = false
      ..colorFilter = const ColorFilter.mode(
        Color(0xB0061610),
        BlendMode.srcIn,
      ),
  );
  _draw(canvas, avatar, at, scale);
}

Future<void> _render(
  WidgetTester tester,
  String name,
  Future<void> Function(Canvas) paint,
) async {
  await tester.runAsync(() async {
    final recorder = ui.PictureRecorder();
    final canvas = Canvas(recorder);
    // base opaca da noite da Clareira (nenhum pixel transparente pode escapar)
    _rect(canvas, Offset.zero & _size, Clareira.night);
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

  // A: a floresta com o portal no centro, logo LIMIAR grande + "Pare no limite." + placa do limite
  // à esquerda e três cartas que somam o limite (3 + 4 + 2 = 9) à direita.
  testWidgets('destaque A: floresta com portal e limite', (tester) async {
    await _render(tester, 'destaque_a', (canvas) async {
      final forest = await _asset('clareira/forest.png'); // 200×400
      // escala inteira 5×: 200×5 = 1000 px; espelha 3 px de folhagem escura em cada extremidade
      const scale = 5;
      const srcY = 60.0; // lua (66..98), portal (98..130), cachoeira, rio
      const srcH = 100.0; // 100 × 5 = 500 px exatos
      _drawSlice(
        canvas,
        forest,
        const Rect.fromLTWH(0, srcY, 3, srcH),
        const Offset(-3, 0),
        scale,
        flipX: true,
      );
      _drawSlice(
        canvas,
        forest,
        const Rect.fromLTWH(197, srcY, 3, srcH),
        const Offset(1012, 0),
        scale,
        flipX: true,
      );
      _drawSlice(
        canvas,
        forest,
        const Rect.fromLTWH(0, srcY, 200, srcH),
        const Offset(12, 0),
        scale,
      );

      // vinheta lateral para contraste forte sob texto (esquerda) e cartas (direita), deixando o
      // portal e a lua respirando no centro
      canvas.drawRect(
        Offset.zero & _size,
        Paint()
          ..shader = const LinearGradient(
            begin: Alignment.centerLeft,
            end: Alignment.centerRight,
            stops: <double>[0.0, 0.36, 0.50, 0.64, 1.0],
            colors: <Color>[
              Color(0xE8041410),
              Color(0x74041410),
              Color(0x00041410),
              Color(0x64041410),
              Color(0xE0041410),
            ],
          ).createShader(Offset.zero & _size),
      );

      // bloco esquerdo (margem ≥ 48 px)
      final wordmark = await _asset('sprites/brand/wordmark_limiar.png');
      _drawWordmark(canvas, wordmark, const Offset(52, 62), 4); // 384×96
      _text(
        canvas,
        'PARE NO LIMITE.',
        const Offset(244, 196),
        28,
        Clareira.cream,
        shadowOffset: 4,
      );
      _limitPlate(canvas, const Rect.fromLTWH(156, 248, 176, 176), '9');

      // três cartas que somam 9 (3 + 4 + 2), escala inteira 2× (224×320), margem ≥ 48 px
      final cards = <ui.Image>[
        for (final v in <int>[3, 4, 2])
          await _asset('sprites/faces/face_$v.png'),
      ];
      for (var i = 0; i < cards.length; i++) {
        final at = Offset(584 + 82.0 * i, 122 - 32.0 * i);
        _rect(
          canvas,
          (at + const Offset(10, 10)) & const Size(224, 320),
          const Color(0x99041410),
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

  // B: os guardiões em volta da mesa de pedra da Clareira e do limite, com o logo no topo.
  testWidgets('destaque B: guardiões em volta da mesa', (tester) async {
    await _render(tester, 'destaque_b', (canvas) async {
      final table = await _asset('clareira/classic.png'); // 200×400
      final forest = await _asset('clareira/forest.png'); // 200×400
      const scale = 3;

      // fundo de folhagem escura da mata (sem repetir pedra da mesa) em escala inteira 3×:
      // copas laterais de `forest.png` (faixas de pura mata x=0..34 e x=166..200)
      for (var x = 0; x < 240; x += 102) {
        _drawSlice(
          canvas,
          forest,
          const Rect.fromLTWH(0, 20, 34, 167),
          Offset(x.toDouble(), 0),
          scale,
          flipX: (x ~/ 102).isOdd,
        );
      }
      for (var x = 784; x < 1024; x += 102) {
        _drawSlice(
          canvas,
          forest,
          const Rect.fromLTWH(166, 20, 34, 167),
          Offset(x.toDouble(), 0),
          scale,
          flipX: ((x - 784) ~/ 102).isOdd,
        );
      }

      // mesa de pedra da Clareira desenhada uma única vez no centro (escala 3× = 600 px)
      // srcY=64 → anel dourado (128..219) fica em y=192..465, deixando o centro (y=250) bem livre
      _drawSlice(
        canvas,
        table,
        const Rect.fromLTWH(0, 64, 200, 167),
        const Offset(212, 0),
        scale,
      );

      // sombra vertical suave exatamente nas junções da mesa (x=212 e x=812) + vinheta nas bordas
      // para integrar a floresta escura e destacar os guardiões e o logo
      canvas.drawRect(
        Offset.zero & _size,
        Paint()
          ..shader = const LinearGradient(
            begin: Alignment.centerLeft,
            end: Alignment.centerRight,
            stops: <double>[0.0, 0.16, 0.21, 0.27, 0.73, 0.79, 0.84, 1.0],
            colors: <Color>[
              Color(0xD804120E),
              Color(0x9004120E),
              Color(0xB804120E),
              Color(0x0004120E),
              Color(0x0004120E),
              Color(0xB804120E),
              Color(0x9004120E),
              Color(0xD804120E),
            ],
          ).createShader(Offset.zero & _size),
      );
      canvas.drawRect(
        Offset.zero & _size,
        Paint()
          ..shader = const LinearGradient(
            begin: Alignment.topCenter,
            end: Alignment.bottomCenter,
            stops: <double>[0.0, 0.28, 0.78, 1.0],
            colors: <Color>[
              Color(0xA004120E),
              Color(0x0004120E),
              Color(0x0004120E),
              Color(0x9004120E),
            ],
          ).createShader(Offset.zero & _size),
      );

      // logo grande no alto, fora da margem de 40 px
      final wordmark = await _asset('sprites/brand/wordmark_limiar.png');
      _drawWordmark(canvas, wordmark, const Offset(320, 44), 4); // 384×96

      // limite da mão dentro do anel dourado da mesa (abaixo do centro exato para respiro do play)
      _text(
        canvas,
        'LIMITE',
        const Offset(512, 286),
        24,
        Clareira.gold,
        shadowOffset: 3,
      );
      _text(
        canvas,
        '10',
        const Offset(512, 360),
        92,
        Clareira.cream,
        shadowOffset: 5,
      );

      // os guardiões (64×64) em arco ao redor da mesa: externos em ×2 (128 px) e internos em ×3
      // (192 px), todos na mesma linha de base (y = 448, 52 px acima da borda inferior)
      for (final (sku, x, s) in <(String, double, int)>[
        ('avatar_owl', 52, 2),
        ('avatar_fox', 176, 3),
        ('avatar_cat', 656, 3),
        ('avatar_wolf', 844, 2),
      ]) {
        _drawAvatar(
          canvas,
          await _asset('clareira/$sku.png'),
          Offset(x, 448 - 64.0 * s),
          s,
        );
      }
    });
  });
}
