/// Voo da carta do baralho até o lugar dela: sai do monte, sobe em arco, vira no meio e pousa com
/// um quique (560 ms). Só enfeita: a carta já está no estado que o servidor mandou, e o alvo de
/// toque fica no lugar final. Um flush da fila ou "Reduzir movimento" termina na hora.
library;

import 'dart:async';
import 'dart:ui' show lerpDouble;

import 'package:flutter/widgets.dart';

import '../../../app/theme/motion.dart';
import 'table_fx.dart';

const Duration kDrawFlight = Duration(milliseconds: 560);

/// Quanto as cartas que já estavam na mão levam para abrir espaço.
const Duration kHandShift = Duration(milliseconds: 285);

/// Diz às cartas onde está o baralho.
class DeckAnchor extends InheritedWidget {
  const DeckAnchor({super.key, required this.deckKey, required super.child});

  final GlobalKey deckKey;

  static GlobalKey? maybeOf(BuildContext context) =>
      context.dependOnInheritedWidgetOfExactType<DeckAnchor>()?.deckKey;

  @override
  bool updateShouldNotify(DeckAnchor old) => old.deckKey != deckKey;
}

class DrawFlight extends StatefulWidget {
  const DrawFlight({
    super.key,
    required this.animate,
    required this.child,
    this.back,
    this.delay = Duration.zero,
  });

  /// Lido só quando o widget nasce.
  final bool animate;

  /// Verso mostrado até a virada; `null` = a carta não vira.
  final Widget? back;
  final Duration delay;
  final Widget child;

  @override
  State<DrawFlight> createState() => DrawFlightState();
}

/// Público só para os testes lerem se a carta está no ar.
class DrawFlightState extends State<DrawFlight>
    with SingleTickerProviderStateMixin {
  late final AnimationController _anim = AnimationController(
    vsync: this,
    duration: kDrawFlight,
    value: 1,
  );
  ValueNotifier<int>? _flushes;
  Timer? _timer;
  bool _waiting = false;
  Offset _from = Offset.zero;
  double _fromScale = 1;
  double _unit = 1;

  bool get flying => _waiting || _anim.isAnimating;

  @override
  void initState() {
    super.initState();
    if (!widget.animate) return;
    _waiting = true;
    // o lugar da carta e o do baralho só existem depois do primeiro layout
    WidgetsBinding.instance.addPostFrameCallback((_) => _measure());
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final f = FxScope.maybeOf(context)?.flushes;
    if (f == _flushes) return;
    _flushes?.removeListener(_finish);
    _flushes = f?..addListener(_finish);
  }

  void _measure() {
    if (!mounted || !_waiting) return;
    final deck = DeckAnchor.maybeOf(context)?.currentContext
        ?.findRenderObject();
    final own = context.findRenderObject();
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    if (reduce ||
        deck is! RenderBox ||
        own is! RenderBox ||
        !deck.hasSize ||
        !own.hasSize ||
        own.size.isEmpty) {
      _finish();
      return;
    }
    final a = own.globalToLocal(deck.localToGlobal(Offset.zero));
    final b = own.globalToLocal(
      deck.localToGlobal(deck.size.bottomRight(Offset.zero)),
    );
    _from = (a + b) / 2 - own.size.center(Offset.zero);
    _fromScale = (b.dx - a.dx) / own.size.width;
    // os desvios do arco foram desenhados numa tela de 400 dp
    _unit = MediaQuery.sizeOf(context).shortestSide.clamp(0, 600) / 400;
    if (widget.delay > Duration.zero) {
      _timer = Timer(widget.delay, _start);
    } else {
      _start();
    }
  }

  void _start() {
    if (!mounted || !_waiting) return;
    setState(() => _waiting = false);
    unawaited(_anim.forward(from: 0));
  }

  void _finish() {
    _timer?.cancel();
    if (!mounted) return;
    _anim.value = 1;
    if (_waiting) setState(() => _waiting = false);
  }

  @override
  void dispose() {
    _timer?.cancel();
    _flushes?.removeListener(_finish);
    _anim.dispose();
    super.dispose();
  }

  /// (instante, x e y como fração do caminho, desvio x e y em px, graus, escala).
  static const double _peak = 1.18;
  List<(double, double, double, double, double, double, double)> get _frames =>
      <(double, double, double, double, double, double, double)>[
        (0, 1, 1, 0, 0, 0, _fromScale),
        (.15, 1, 1, -3, -17, -13, _fromScale * 1.4),
        (.34, .78, 1, 0, -37, -18, (_fromScale * 1.4 + _peak) / 2),
        (.53, .46, 1, 0, -43, 3, _peak),
        (.70, .16, 1, 0, -21, 12, _peak),
        (.87, 0, 0, 0, 4, -3, .96),
        (.95, 0, 0, 0, -3, 1, 1.04),
        (1, 0, 0, 0, 0, 0, 1),
      ];

  Matrix4 _transform(double t) {
    if (t >= 1) return Matrix4.identity();
    final frames = _frames;
    var i = 0;
    while (i < frames.length - 2 && t > frames[i + 1].$1) {
      i++;
    }
    final a = frames[i], b = frames[i + 1];
    final u = (t - a.$1) / (b.$1 - a.$1);
    double mix(double x, double y) => lerpDouble(x, y, u)!;
    // a altura desce junto com o avanço horizontal, sem degrau no fim do arco
    final fall = 1 - Curves.easeInOut.transform(((t - .15) / .72).clamp(0, 1));
    return Matrix4.identity()
      ..translateByDouble(
        _from.dx * mix(a.$2, b.$2) + mix(a.$4, b.$4) * _unit,
        _from.dy * fall + mix(a.$5, b.$5) * _unit,
        0,
        1,
      )
      ..rotateZ(mix(a.$6, b.$6) * 3.141592653589793 / 180)
      ..scaleByDouble(mix(a.$7, b.$7), mix(a.$7, b.$7), 1, 1);
  }

  static double _phase(double t, double from, double to) =>
      ((t - from) / (to - from)).clamp(0.0, 1.0);

  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: _anim,
    child: widget.child,
    builder: (context, child) {
      final t = _anim.value;
      final back = widget.back;
      // antes de medir, nada aparece (senão a carta piscaria já no lugar)
      final face = _waiting
          ? 0.0
          : back == null
          ? 1.0
          : _phase(t, .47, .66);
      final reverse = _waiting || back == null ? 0.0 : 1 - _phase(t, .26, .47);
      return Transform(
        alignment: Alignment.center,
        transform: _transform(t),
        transformHitTests: false,
        child: Stack(
          clipBehavior: Clip.none,
          children: <Widget>[
            Transform(
              alignment: Alignment.center,
              transform: Matrix4.diagonal3Values(face, 1, 1),
              transformHitTests: false,
              child: child,
            ),
            if (reverse > 0)
              Positioned.fill(
                child: Transform(
                  alignment: Alignment.center,
                  transform: Matrix4.diagonal3Values(reverse, 1, 1),
                  child: back,
                ),
              ),
          ],
        ),
      );
    },
  );
}

/// Atraso da carta [index] na distribuição.
Duration dealDelay(int index) => CardMotion.dealStagger * index;
