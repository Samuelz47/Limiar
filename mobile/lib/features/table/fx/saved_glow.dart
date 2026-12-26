/// O brilho "SALVO!" da carta −1 (`docs/05` §5.2: contorno `jade400` pulsando 2×).
///
/// Envolve uma carta; quando o [FxController] emite um [SavedGlowCue], desenha o contorno de
/// pixel de 1 ap por fora dela, subindo e descendo 2 vezes em [SavedGlowCue.duration]. Com
/// "Reduzir movimento" o contorno fica aceso, sem pulsar. Um flush da fila (fast-forward,
/// snapshot) apaga na hora.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../widgets/card_widget.dart';
import 'juice_cues.dart';
import 'table_fx.dart';

/// Chave do contorno desenhado, para os testes.
const Key kSavedGlowKey = Key('saved-glow');

class SavedGlow extends StatefulWidget {
  const SavedGlow({super.key, this.enabled = true, required this.child});

  /// Só a carta que pode ter salvado (a última da mão) reage ao cue; as outras só repassam.
  final bool enabled;
  final Widget child;

  @override
  State<SavedGlow> createState() => _SavedGlowState();
}

class _SavedGlowState extends State<SavedGlow>
    with SingleTickerProviderStateMixin {
  late final AnimationController _anim = AnimationController(
    vsync: this,
    duration: SavedGlowCue.duration,
  );
  FxController? _fx;
  StreamSubscription<JuiceCue>? _sub;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final fx = FxScope.maybeOf(context);
    if (identical(fx, _fx)) return;
    _detach();
    _fx = fx;
    _sub = fx?.visuals.listen(_onCue);
    fx?.flushes.addListener(_clear);
  }

  void _detach() {
    unawaited(_sub?.cancel());
    _sub = null;
    _fx?.flushes.removeListener(_clear);
  }

  @override
  void dispose() {
    _detach();
    _anim.dispose();
    super.dispose();
  }

  void _onCue(JuiceCue cue) {
    if (cue is SavedGlowCue && widget.enabled && mounted) {
      unawaited(_anim.forward(from: 0));
    }
  }

  void _clear() => _anim.value = 0;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    return AnimatedBuilder(
      animation: _anim,
      child: widget.child,
      builder: (context, child) {
        final running = _anim.isAnimating;
        // 0 → 1 → 0 → 1 → 0: dois pulsos
        final opacity = reduce
            ? 1.0
            : 0.5 - 0.5 * math.cos(4 * math.pi * _anim.value);
        return Stack(
          clipBehavior: Clip.none,
          children: <Widget>[
            child!,
            if (running)
              Positioned(
                left: -grid.ap,
                top: -grid.ap,
                right: -grid.ap,
                bottom: -grid.ap,
                child: IgnorePointer(
                  child: CustomPaint(
                    key: kSavedGlowKey,
                    painter: CardOutlinePainter(
                      color: LimiarColors.jade400,
                      apDp: grid.ap,
                      opacity: opacity,
                    ),
                  ),
                ),
              ),
          ],
        );
      },
    );
  }
}
