import 'dart:math' as math;

import 'package:flutter/widgets.dart';

/// Pilha de fichas desenhada em código, uma por pacote ([level] 0…3, a maior é a última).
class CoinPile extends StatelessWidget {
  const CoinPile(this.level, {super.key, required this.width});

  final int level;
  final double width;

  @override
  Widget build(BuildContext context) => CustomPaint(
    size: Size(width, width * 40 / 56),
    painter: _PilePainter(level.clamp(0, 3)),
  );
}

class _PilePainter extends CustomPainter {
  const _PilePainter(this.level);

  final int level;

  @override
  void paint(Canvas canvas, Size size) {
    canvas.scale(size.width / 56, size.height / 40);
    final paint = Paint()..isAntiAlias = false;
    void rect(int x, int y, int w, int h, int color) {
      paint.color = Color(color);
      canvas.drawRect(
        Rect.fromLTWH(x.toDouble(), y.toDouble(), w.toDouble(), h.toDouble()),
        paint,
      );
    }

    void disc(int x, int y, int a, int b, int color) {
      for (var i = -b; i <= b; i++) {
        final half = (a * math.sqrt(1 - i * i / b / b)).round();
        rect(x - half, y + i, 2 * half + 1, 1, color);
      }
    }

    void column(int x, int y, int coins) {
      for (var j = 0; j < coins; j++) {
        final v = y - j * 3;
        disc(x, v, 9, 5, 0xFF392012);
        disc(x, v - 1, 8, 4, 0xFFBD6C23);
        rect(x - 5, v, 2, 3, 0xFFF4BC4B);
        disc(x, v - 3, 9, 4, 0xFFFFE091);
        disc(x, v - 3, 7, 3, 0xFFB5671B);
        disc(x, v - 3, 5, 2, 0xFFFFCA52);
        rect(x - 2, v - 4, 4, 2, 0xFFFFF4BE);
      }
    }

    if (level > 0) column(38, 27, level * 2 + 1);
    if (level == 3) column(14, 26, 5);
    column(level == 0 ? 28 : 22, 31, 3 + level * 2);
    if (level > 1) column(36, 34, level);
  }

  @override
  bool shouldRepaint(_PilePainter old) => old.level != level;
}
