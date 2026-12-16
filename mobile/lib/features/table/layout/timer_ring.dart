/// Contagem regressiva e anel do timer (`AGENTS.md` §2.4, `docs/05` §4; teste MOB-02).
///
/// O tempo restante é sempre `deadline − serverNow` pelo [ServerClock] (`docs/03` §3.2): nenhum
/// contador local começa "ao receber o evento". O widget só reconsulta o relógio de tempos em
/// tempos e repinta quando o valor **quantizado** muda, então com o relógio parado (teste) ele
/// não pede frame nenhum.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../../../core/time/server_clock.dart';

/// Janela de um turno, só para a fração do anel (`docs/01` §7, D-005: 10 s para tudo). Quem decide
/// o fim do turno é o servidor; este valor não vira timeout.
const Duration kTurnWindow = Duration(seconds: 10);

/// Pulso do anel nos 3 s finais (`docs/05` §5.2): a escala sobe a [kRingPulseScale] no tique de
/// cada segundo e volta a 1,0 até o próximo.
const double kRingPulseScale = 1.08;
const Duration kRingPulseWindow = Duration(seconds: 3);

/// Escala do anel com [remaining] de turno: 1,0 fora dos 3 s finais; dentro deles, 1,08 no tique
/// (3 s, 2 s, 1 s) e `easeOut` de volta a 1,0 até o tique seguinte. Pura: o relógio é do servidor
/// (`deadline − serverNow`), o pulso nunca começa "ao receber o evento".
double ringPulseScale(Duration remaining) {
  final ms = remaining.inMilliseconds;
  if (ms <= 0 || ms > kRingPulseWindow.inMilliseconds) return 1;
  // 0 no tique, aproximando-se de 1 até o tique seguinte
  final phase = ((1000 - ms % 1000) % 1000) / 1000;
  return 1 + (kRingPulseScale - 1) * (1 - Curves.easeOut.transform(phase));
}

/// Cor do anel pelos **segundos restantes** (`docs/05` §5.2, D-049), nunca pela fração do turno:
/// acima de [kRingAmberSeconds] `gold300`; até lá `amber500`; até [kRingCrimsonSeconds]
/// `crimson500`. [seconds] é `⌈(deadline − serverNow) / 1000⌉`, o mesmo número que o anel mostra.
const int kRingAmberSeconds = 5;
const int kRingCrimsonSeconds = 3;

Color ringColorForSeconds(int seconds) {
  if (seconds <= kRingCrimsonSeconds) return LimiarColors.crimson500;
  if (seconds <= kRingAmberSeconds) return LimiarColors.amber500;
  return LimiarColors.gold300;
}

/// Cor dos dígitos de segundos dentro do anel: a mesma regra, com `crimson300` no lugar de
/// `crimson500` porque é texto (`docs/05` §2.1, D-037).
Color ringDigitsColorForSeconds(int seconds) {
  if (seconds <= kRingCrimsonSeconds) return LimiarColors.crimson300;
  if (seconds <= kRingAmberSeconds) return LimiarColors.amber500;
  return LimiarColors.text100;
}

/// Passo de reconsulta do relógio.
const Duration kCountdownStep = Duration(milliseconds: 50);

/// Refaz [builder] com a fração restante (1 → 0) e os segundos inteiros restantes (arredondados
/// para cima: 7,2 s mostra 7... 0,3 s mostra 1) de [deadline] (epoch ms UTC do servidor).
class Countdown extends StatefulWidget {
  const Countdown({
    super.key,
    required this.clock,
    required this.deadline,
    required this.builder,
    this.window = kTurnWindow,
    this.steps = 120,
  });

  final ServerClock clock;

  /// Prazo do servidor em epoch ms UTC.
  final int deadline;
  final Duration window;

  /// Resolução da fração (um passo = um pixel do anel): só repinta quando ela muda.
  final int steps;

  final Widget Function(BuildContext context, double fraction, int seconds)
      builder;

  @override
  State<Countdown> createState() => _CountdownState();
}

class _CountdownState extends State<Countdown> {
  Timer? _timer;
  late double _fraction;
  late int _seconds;

  @override
  void initState() {
    super.initState();
    _read();
    _arm();
  }

  @override
  void didUpdateWidget(Countdown old) {
    super.didUpdateWidget(old);
    if (old.deadline != widget.deadline ||
        old.window != widget.window ||
        !identical(old.clock, widget.clock)) {
      _read();
      _arm();
    }
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  void _read() {
    final deadline = widget.deadline;
    final f = widget.clock.fractionRemaining(
      startMs: deadline - widget.window.inMilliseconds,
      deadlineMs: deadline,
    );
    _fraction = (f * widget.steps).ceil() / widget.steps;
    final ms = widget.clock.remaining(deadline).inMilliseconds;
    _seconds = (ms / 1000).ceil();
  }

  void _arm() {
    _timer?.cancel();
    _timer = null;
    if (_seconds <= 0) return;
    _timer = Timer.periodic(kCountdownStep, (_) {
      final before = (_fraction, _seconds);
      _read();
      if ((_fraction, _seconds) != before && mounted) setState(() {});
      if (_seconds <= 0) {
        _timer?.cancel();
        _timer = null;
      }
    });
  }

  @override
  Widget build(BuildContext context) =>
      widget.builder(context, _fraction, _seconds);
}

/// Anel quadrado de pixel art de 1 ap em volta de [child] (o avatar), que se esvazia no sentido
/// horário a partir do meio do lado de cima. Sem [deadline], só desenha a moldura apagada.
///
/// A cor muda (dourado → âmbar → carmesim) pelos segundos restantes ([ringColorForSeconds]), **e**
/// o anel encolhe: nunca só cor (`docs/05` §2.1).
class TimerRing extends StatelessWidget {
  const TimerRing({
    super.key,
    required this.clock,
    required this.deadline,
    required this.child,
    this.window = kTurnWindow,
    this.thicknessAp = 1,
    this.prize = false,
  });

  final ServerClock clock;
  final int? deadline;
  final Duration window;
  final int thicknessAp;
  final Widget child;

  /// Assento premiado na mão (`docs/05` §4.4): o anel vira uma moldura sólida `gold500`, sem timer.
  final bool prize;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final pad = grid.toDp(thicknessAp);
    Widget ring(double fraction, Color color) => CustomPaint(
          foregroundPainter: _RingPainter(
            apDp: grid.ap,
            thicknessAp: thicknessAp,
            fraction: fraction,
            active: deadline != null || prize,
            color: color,
          ),
          child: Padding(padding: EdgeInsets.all(pad), child: child),
        );
    final d = deadline;
    if (prize) {
      return RepaintBoundary(child: ring(1, LimiarColors.gold500));
    }
    if (d == null) return RepaintBoundary(child: ring(1, LimiarColors.gold300));
    // "Reduzir movimento" desliga o pulso (`docs/05` §5.5)
    final reduce = MediaQuery.maybeDisableAnimationsOf(context) ?? false;
    return RepaintBoundary(
      child: Countdown(
        clock: clock,
        deadline: d,
        window: window,
        builder: (context, fraction, seconds) {
          final scale = reduce ? 1.0 : ringPulseScale(clock.remaining(d));
          // sempre o mesmo widget (só a escala muda): o avatar não é recriado a cada tique;
          // vizinho mais próximo para o pixel continuar nítido ao crescer
          return Transform.scale(
            scale: scale,
            filterQuality: scale == 1 ? null : FilterQuality.none,
            child: ring(fraction, ringColorForSeconds(seconds)),
          );
        },
      ),
    );
  }
}

class _RingPainter extends CustomPainter {
  const _RingPainter({
    required this.apDp,
    required this.thicknessAp,
    required this.fraction,
    required this.active,
    required this.color,
  });

  final double apDp;
  final int thicknessAp;
  final double fraction;
  final bool active;
  final Color color;

  @override
  void paint(Canvas canvas, Size size) {
    final w = (size.width / apDp).round();
    final h = (size.height / apDp).round();
    final t = thicknessAp;
    final track = Paint()
      ..color = LimiarColors.felt700
      ..isAntiAlias = false;
    // moldura apagada (trilho) por baixo, sempre
    _ring(canvas, track, w, h, t, 1);
    if (!active || fraction <= 0) return;
    _ring(
      canvas,
      Paint()
        ..color = color
        ..isAntiAlias = false,
      w,
      h,
      t,
      fraction,
    );
  }

  /// Preenche [fraction] do perímetro a partir do meio do topo, no sentido horário: no máximo
  /// 5 retângulos alinhados à grade (cada lado em um pedaço).
  void _ring(Canvas canvas, Paint paint, int w, int h, int t, double fraction) {
    // trechos em ap: (comprimento, função que dá o retângulo dado o avanço 0..len)
    final topHalf = (w / 2).floor();
    final topRest = w - topHalf;
    final side = h - 2 * t;
    final segs = <_Seg>[
      _Seg(topRest, (a, b) => Rect.fromLTWH(topHalf + a, 0, b - a, t * 1.0)),
      _Seg(
        side,
        (a, b) => Rect.fromLTWH(w - t * 1.0, t + a, t * 1.0, b - a),
      ),
      _Seg(
        w,
        (a, b) => Rect.fromLTWH(w - b, h - t * 1.0, b - a, t * 1.0),
      ),
      _Seg(side, (a, b) => Rect.fromLTWH(0, h - t - b, t * 1.0, b - a)),
      _Seg(topHalf, (a, b) => Rect.fromLTWH(a, 0, b - a, t * 1.0)),
    ];
    final total = segs.fold<int>(0, (s, e) => s + e.length);
    var left = (total * fraction).round();
    for (final s in segs) {
      if (left <= 0) break;
      final n = left < s.length ? left : s.length;
      final r = s.rect(0, n.toDouble());
      canvas.drawRect(
        Rect.fromLTWH(
          r.left * apDp,
          r.top * apDp,
          r.width * apDp,
          r.height * apDp,
        ),
        paint,
      );
      left -= n;
    }
  }

  @override
  bool shouldRepaint(_RingPainter old) =>
      old.apDp != apDp ||
      old.thicknessAp != thicknessAp ||
      old.fraction != fraction ||
      old.active != active ||
      old.color != color;
}

class _Seg {
  const _Seg(this.length, this.rect);
  final int length;
  final Rect Function(double from, double to) rect;
}
