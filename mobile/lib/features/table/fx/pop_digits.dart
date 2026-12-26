/// Pop numérico (`docs/05` §5.2): quando o número que o servidor mandou muda (pote, stack, saldo),
/// os dígitos contam do valor antigo ao novo em 450 ms (`easeOutCubic`), crescem 1 → 1,18 → 1
/// com mola (`stiffness 700, damping 18`) e piscam em `gold300` por 120 ms.
///
/// O número final é sempre o do servidor: a contagem só enfeita a transição e termina na hora num
/// flush da fila (fast-forward ou snapshot). "Reduzir movimento": sem escala, contagem de 150 ms.
/// Na primeira construção não anima (o snapshot aparece pronto).
library;

import 'dart:math' as math;

import 'package:flutter/physics.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/motion.dart';
import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import 'table_fx.dart';

/// Parâmetros do pop (`docs/05` §5.2).
abstract final class PopMotion {
  static const Duration countUp = Duration(milliseconds: 450);
  static const Curve countCurve = Curves.easeOutCubic;
  static const double peakScale = 1.18;
  static const SpringDescription spring = SpringDescription(
    mass: 1,
    stiffness: 700,
    damping: 18,
  );
  static const Duration flash = Duration(milliseconds: 120);
  static const Color flashColor = LimiarColors.gold300;

  /// Velocidade inicial da mola (escala/s) para o pico chegar a [peakScale] partindo de 1.
  static double get kickVelocity {
    final w0 = math.sqrt(spring.stiffness / spring.mass);
    final zeta =
        spring.damping / (2 * math.sqrt(spring.stiffness * spring.mass));
    final wd = w0 * math.sqrt(1 - zeta * zeta);
    final tPeak = math.atan2(wd, zeta * w0) / wd;
    final unit = math.exp(-zeta * w0 * tPeak) * math.sin(wd * tPeak) / wd;
    return (peakScale - 1) / unit;
  }
}

/// `PixelDigits.chips` com pop.
class PopDigits extends StatefulWidget {
  const PopDigits(
    this.value, {
    super.key,
    this.scale = 2,
    required this.color,
    this.shadowColor,
  });

  final int value;
  final int scale;
  final Color color;
  final Color? shadowColor;

  @override
  State<PopDigits> createState() => PopDigitsState();
}

/// Estado do [PopDigits]. Público só para os testes lerem o número mostrado.
class PopDigitsState extends State<PopDigits> with TickerProviderStateMixin {
  late final AnimationController _count = AnimationController(vsync: this)
    ..addListener(_changed);
  late final AnimationController _bump = AnimationController.unbounded(
    vsync: this,
  )..addListener(_changed);
  late final AnimationController _flash = AnimationController(
    vsync: this,
    duration: PopMotion.flash,
  )..addListener(_changed);

  int _from = 0;
  ValueNotifier<int>? _flushes;

  /// Número desenhado agora.
  int get shown {
    if (!_count.isAnimating) return widget.value;
    final t = PopMotion.countCurve.transform(_count.value);
    return (_from + (widget.value - _from) * t).round();
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final f = FxScope.maybeOf(context)?.flushes;
    if (f != _flushes) {
      _flushes?.removeListener(_finish);
      _flushes = f?..addListener(_finish);
    }
  }

  @override
  void didUpdateWidget(PopDigits oldWidget) {
    final old = oldWidget;
    super.didUpdateWidget(old);
    if (old.value == widget.value) return;
    _from = _count.isAnimating ? _shownFor(old.value) : old.value;
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    _count
      ..duration = reduce ? CardMotion.reducedTransition : PopMotion.countUp
      ..forward(from: 0);
    _flash.forward(from: 0);
    if (!reduce) {
      _bump.animateWith(
        SpringSimulation(PopMotion.spring, 0, 0, PopMotion.kickVelocity),
      );
    }
  }

  int _shownFor(int target) {
    final t = PopMotion.countCurve.transform(_count.value);
    return (_from + (target - _from) * t).round();
  }

  void _finish() {
    _count.stop();
    _bump
      ..stop()
      ..value = 0;
    _flash.stop();
    _flash.value = 0;
  }

  void _changed() => setState(() {});

  @override
  void dispose() {
    _flushes?.removeListener(_finish);
    _count.dispose();
    _bump.dispose();
    _flash.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final flashing = _flash.isAnimating;
    final digits = PixelDigits.chips(
      shown,
      scale: widget.scale,
      color: flashing ? PopMotion.flashColor : widget.color,
      shadowColor: widget.shadowColor,
    );
    // em repouso o número fica sem `Transform` (desenho em múltiplos de 1 ap)
    if (!_bump.isAnimating) return digits;
    return Transform.scale(scale: 1 + _bump.value, child: digits);
  }
}
