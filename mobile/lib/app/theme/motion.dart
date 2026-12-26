import 'package:flutter/animation.dart';

/// Parâmetros de movimento das cartas. **A tabela de `docs/05` §5.1 é a fonte** (e §5.5 para
/// "Reduzir movimento"): mude lá primeiro e depois aqui; `test/theme/motion_test.dart` lê o doc e
/// falha se divergir.
///
/// Distâncias em ap (pixel de arte, `docs/05` §2.4), ângulos em graus, tempos em [Duration].
abstract final class CardMotion {
  // ── Idle ─────────────────────────────────────────────────────────────────────────────────
  /// Amplitude da translação Y do idle: `sin(2π·t/P + φ) × 1 ap`.
  static const double idleAmplitudeAp = 1;

  /// Amplitude da rotação do idle: `sin(2π·t/(P·1,3) + φ) × 1,0°`.
  static const double idleRotationDeg = 1.0;

  /// A rotação usa o período `P × 1,3`.
  static const double idleRotationPeriodFactor = 1.3;

  /// `P` ∈ [2,4 s; 3,2 s], sorteado por carta (seed = índice).
  static const Duration idlePeriodMin = Duration(milliseconds: 2400);
  static const Duration idlePeriodMax = Duration(milliseconds: 3200);

  // ── Distribuir / comprar ─────────────────────────────────────────────────────────────────
  /// Mola da posição e da rotação no voo do baralho até o slot.
  static const SpringDescription dealSpring = SpringDescription(
    mass: 1,
    stiffness: 260,
    damping: 22,
  );

  /// Rotação inicial do voo (−12° → 0°).
  static const double dealStartRotationDeg = -12;

  /// Intervalo entre cartas distribuídas.
  static const Duration dealStagger = Duration(milliseconds: 70);

  // ── Virar ────────────────────────────────────────────────────────────────────────────────
  /// Cada metade do flip: `scaleX` 1 → 0 (easeIn), troca a face, 0 → 1 (easeOut).
  static const Duration flipHalf = Duration(milliseconds: 90);
  static const Curve flipInCurve = Curves.easeIn;
  static const Curve flipOutCurve = Curves.easeOut;

  /// Overshoot de mola leve no fim do flip.
  static const SpringDescription flipOvershootSpring = SpringDescription(
    mass: 1,
    stiffness: 600,
    damping: 20,
  );

  /// Velocidade inicial (em `scaleX` por segundo) com que a mola do overshoot parte de 1,0 ao fim
  /// da metade easeOut: ≈ 10% de overshoot (D-039).
  static const double flipOvershootVelocity = 4;

  // ── Selecionar (escolha da revelada) ─────────────────────────────────────────────────────
  /// A carta selecionada sobe 6 ap (−6 ap em Y).
  static const double selectLiftAp = -6;
  static const double selectScale = 1.06;
  static const SpringDescription selectSpring = SpringDescription(
    mass: 1,
    stiffness: 520,
    damping: 26,
  );

  /// As outras cartas escurecem para 70% do brilho.
  static const double dimmedBrightness = 0.70;

  // ── Tilt pseudo-3D ───────────────────────────────────────────────────────────────────────
  /// `Matrix4.identity()..setEntry(3, 2, 0.0015)`.
  static const double tiltPerspective = 0.0015;

  /// `θ` máximo, com `dx, dy` ∈ [−1, 1].
  static const double tiltMaxDeg = 14;

  /// Faixa de brilho de 1 ap (`paper100` → branco 30%) que desliza na direção oposta ao dedo.
  static const double glareWidthAp = 1;
  static const double glareWhiteOpacity = 0.30;

  /// Volta ao soltar (1 balanço visível).
  static const SpringDescription tiltReleaseSpring = SpringDescription(
    mass: 1,
    stiffness: 300,
    damping: 16,
  );

  // ── Desistir, revelação simultânea, showdown (orquestração da mesa: M3-T10) ───────────────
  static const double foldSlideAp = 12;
  static const double foldRotationDeg = 8;
  static const Duration foldDuration = Duration(milliseconds: 220);
  static const Curve foldCurve = Curves.easeIn;

  /// Diferença entre cartas na revelação simultânea (ordem horária).
  static const Duration revealStagger = Duration(milliseconds: 40);

  /// Intervalo entre assentos no showdown.
  static const Duration showdownStagger = Duration(milliseconds: 120);

  /// A melhor mão sobe 4 ap (com borda `gold500`).
  static const double showdownLiftAp = 4;

  // ── Reduzir movimento (`docs/05` §5.5) ───────────────────────────────────────────────────
  /// Com "Reduzir movimento", molas viram transições desta duração (idle e tilt desligam).
  static const Duration reducedTransition = Duration(milliseconds: 150);
}
