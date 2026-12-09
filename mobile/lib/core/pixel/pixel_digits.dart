import 'package:flutter/widgets.dart';

import '../../app/theme/tokens.dart';
import 'format_chips.dart';
import 'pixel_glyphs.dart';
import 'pixel_grid.dart';

/// Números do jogo em glifos bitmap de 5×7 px de arte (`docs/05` §2.3): limite, pote, stacks,
/// timer e o canto das cartas mini. Sem fonte: largura fixa (o count-up não "pula"), nitidez em
/// escala inteira e identidade própria.
///
/// [scale] = px de arte por pixel do glifo: limite 4, pote 3, stack do oponente e timer 2, canto
/// das cartas mini 1. O widget mede exatamente `PixelGlyphs.measure(text) × scale` ap de largura
/// e `7 × scale` ap de altura (mais a sombra, se houver).
class PixelDigits extends StatelessWidget {
  const PixelDigits(
    this.text, {
    super.key,
    this.scale = 1,
    this.color = LimiarColors.text100,
    this.shadowColor,
    this.semanticsLabel,
  }) : assert(scale >= 1);

  /// Fichas já formatadas por [formatChips].
  PixelDigits.chips(
    int value, {
    Key? key,
    int scale = 1,
    Color color = LimiarColors.text100,
    Color? shadowColor,
    bool signed = false,
  }) : this(
          formatChips(value, signed: signed),
          key: key,
          scale: scale,
          color: color,
          shadowColor: shadowColor,
          semanticsLabel: formatChips(value, signed: signed),
        );

  /// Só caracteres de `PixelGlyphs` (`0–9 − + k M ,`; `-` vale `−`).
  final String text;

  /// Pixels de arte por pixel do glifo (≥ 1).
  final int scale;

  final Color color;

  /// Sombra de legibilidade sobre o feltro: cópia deslocada (1 ap; 2 ap a partir da escala 3).
  final Color? shadowColor;

  /// O que o leitor de tela fala. Padrão: o próprio [text].
  final String? semanticsLabel;

  /// Deslocamento da sombra em ap.
  int get shadowOffsetAp => shadowColor == null ? 0 : (scale >= 3 ? 2 : 1);

  /// Tamanho em ap, sombra incluída.
  Size get sizeAp => Size(
        (PixelGlyphs.measure(text) * scale + shadowOffsetAp).toDouble(),
        (PixelGlyphs.glyphHeight * scale + shadowOffsetAp).toDouble(),
      );

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final size = sizeAp;
    return Semantics(
      label: semanticsLabel ?? text,
      excludeSemantics: true,
      child: RepaintBoundary(
        child: CustomPaint(
          size: Size(grid.toDp(size.width), grid.toDp(size.height)),
          painter: PixelDigitsPainter(
            text: text,
            apDp: grid.ap,
            scale: scale,
            color: color,
            shadowColor: shadowColor,
            shadowOffsetAp: shadowOffsetAp,
          ),
        ),
      ),
    );
  }
}

/// Desenha só retângulos alinhados à grade, sem anti-aliasing (`docs/05` §2.4).
class PixelDigitsPainter extends CustomPainter {
  const PixelDigitsPainter({
    required this.text,
    required this.apDp,
    required this.scale,
    required this.color,
    this.shadowColor,
    this.shadowOffsetAp = 0,
  });

  final String text;

  /// 1 ap em dp.
  final double apDp;
  final int scale;
  final Color color;
  final Color? shadowColor;
  final int shadowOffsetAp;

  @override
  void paint(Canvas canvas, Size size) {
    final shadow = shadowColor;
    if (shadow != null) {
      _paintText(canvas, shadow, shadowOffsetAp.toDouble());
    }
    _paintText(canvas, color, 0);
  }

  void _paintText(Canvas canvas, Color paintColor, double offsetAp) {
    final paint = Paint()
      ..color = paintColor
      ..isAntiAlias = false
      ..style = PaintingStyle.fill;
    final path = Path();
    final px = scale * apDp; // 1 pixel do glifo em dp
    var x = 0; // em px de glifo
    for (final rune in text.runes) {
      final char = String.fromCharCode(rune);
      final bitmap = PixelGlyphs.bitmap(char);
      if (bitmap != null) {
        for (var row = 0; row < bitmap.length; row++) {
          final line = bitmap[row];
          var col = 0;
          while (col < line.length) {
            if (line[col] != 'X') {
              col++;
              continue;
            }
            var end = col;
            while (end < line.length && line[end] == 'X') {
              end++;
            }
            // um retângulo por sequência de pixels acesos na linha
            path.addRect(
              Rect.fromLTRB(
                offsetAp * apDp + (x + col) * px,
                offsetAp * apDp + row * px,
                offsetAp * apDp + (x + end) * px,
                offsetAp * apDp + (row + 1) * px,
              ),
            );
            col = end;
          }
        }
      }
      x += PixelGlyphs.widthOf(char) + PixelGlyphs.gap;
    }
    canvas.drawPath(path, paint);
  }

  @override
  bool shouldRepaint(PixelDigitsPainter old) =>
      old.text != text ||
      old.apDp != apDp ||
      old.scale != scale ||
      old.color != color ||
      old.shadowColor != shadowColor ||
      old.shadowOffsetAp != shadowOffsetAp;
}
