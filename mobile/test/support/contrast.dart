import 'dart:math' as math;
import 'dart:ui' show Color;

/// Razão de contraste WCAG 2.x entre duas cores opacas (1:1 a 21:1).
double contrastRatio(Color a, Color b) {
  final la = a.computeLuminance();
  final lb = b.computeLuminance();
  return (math.max(la, lb) + 0.05) / (math.min(la, lb) + 0.05);
}
