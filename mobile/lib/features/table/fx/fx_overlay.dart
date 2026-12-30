/// Camada de efeitos por cima da mesa (`docs/05` §5.2): fichas voando em arco, faíscas da vitória
/// e o toast "SALVO!". Só desenha o que o [FxController] emitiu; nunca toca o estado.
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/scheduler.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/motion.dart';
import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../core/pixel/pixel.dart';
import '../widgets/clareira.dart';
import 'juice_cues.dart';
import 'table_fx.dart';

/// Ponto de um assento (ou do pote, com `seat == null`) na tela da mesa de tamanho [size].
/// `null`: o assento não está visível (a ficha não voa).
typedef FxAnchorResolver = Offset? Function(int? seat, Size size);

/// Chaves dos sprites, para os testes.
abstract final class FxKeys {
  static const Key chip = Key('fx-chip');
  static const Key spark = Key('fx-spark');
  static const Key toast = Key('fx-toast');
}

/// Ficha que voa (12×12 ap): a mesma da interface.
const String kFlyingChipSprite = 'assets/clareira/ficha.png';
const int kFlyingChipAp = 12;

/// Faísca da vitória (5×5 ap), desenhada em código.
const int kSparkAp = 5;

/// Vida das faíscas e do toast.
const Duration kSparkLife = Duration(milliseconds: 600);
const Duration kToastLife = Duration(milliseconds: 900);

class FxOverlay extends StatefulWidget {
  const FxOverlay({super.key, required this.anchorFor});

  final FxAnchorResolver anchorFor;

  @override
  State<FxOverlay> createState() => FxOverlayState();
}

final class _Flight {
  _Flight(this.cue, this.index, this.start);

  final ChipFlightCue cue;
  final int index;
  final Duration start;
}

final class _Spark {
  _Spark(this.angle, this.speedAp, this.start);

  final double angle;
  final double speedAp;
  final Duration start;
}

/// Estado do [FxOverlay]. Público só para os testes contarem o que está no ar.
class FxOverlayState extends State<FxOverlay>
    with SingleTickerProviderStateMixin {
  late final Ticker _ticker = createTicker(_onTick);
  final math.Random _random = math.Random(7);
  Duration _now = Duration.zero;

  final List<_Flight> _flights = <_Flight>[];
  final List<_Spark> _sparks = <_Spark>[];
  String? _toast;
  Duration _toastStart = Duration.zero;

  FxController? _controller;
  StreamSubscription<JuiceCue>? _sub;

  /// Fichas e faíscas no ar agora.
  int get flyingChips => _flights.length;
  int get sparks => _sparks.length;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final c = FxScope.maybeOf(context);
    if (c == _controller) return;
    _controller?.flushes.removeListener(_clear);
    unawaited(_sub?.cancel());
    _controller = c;
    _sub = c?.visuals.listen(_onCue);
    c?.flushes.addListener(_clear);
  }

  @override
  void dispose() {
    _controller?.flushes.removeListener(_clear);
    unawaited(_sub?.cancel());
    _ticker.dispose();
    super.dispose();
  }

  Duration get _flightTime => (_controller?.reduceMotion ?? false)
      ? CardMotion.reducedTransition
      : kChipFlight;

  void _onCue(JuiceCue cue) {
    if (!mounted) return;
    final t = _ticker.isActive ? _now : Duration.zero;
    setState(() {
      switch (cue) {
        case ChipFlightCue():
          for (var i = 0; i < cue.count; i++) {
            _flights.add(_Flight(cue, i, t));
          }
        case SparksCue(:final count):
          for (var i = 0; i < count; i++) {
            _sparks.add(
              _Spark(
                _random.nextDouble() * 2 * math.pi,
                18 + _random.nextDouble() * 22,
                t,
              ),
            );
          }
        case ToastCue(:final text):
          _toast = text;
          _toastStart = t;
        default:
          return;
      }
    });
    if (!_ticker.isActive) {
      _now = Duration.zero;
      unawaited(_ticker.start());
    }
  }

  void _onTick(Duration elapsed) {
    _now = elapsed;
    final flight = _flightTime;
    _flights.removeWhere(
      (f) => elapsed - f.start > flight + kChipStagger * f.index,
    );
    _sparks.removeWhere((s) => elapsed - s.start > kSparkLife);
    if (_toast != null && elapsed - _toastStart > kToastLife) _toast = null;
    if (_flights.isEmpty && _sparks.isEmpty && _toast == null) _ticker.stop();
    setState(() {});
  }

  void _clear() {
    if (!mounted) return;
    _ticker.stop();
    setState(() {
      _flights.clear();
      _sparks.clear();
      _toast = null;
    });
  }

  @override
  Widget build(BuildContext context) {
    if (_flights.isEmpty && _sparks.isEmpty && _toast == null) {
      return const SizedBox.expand();
    }
    final grid = PixelGrid.of(context);
    return LayoutBuilder(
      builder: (context, box) {
        final size = box.biggest;
        final pot = widget.anchorFor(null, size);
        final chip = grid.toDp(kFlyingChipAp);
        final spark = grid.toDp(kSparkAp);
        final children = <Widget>[];
        final flight = _flightTime.inMicroseconds;
        for (final f in _flights) {
          final from = f.cue.fromSeat == null
              ? pot
              : widget.anchorFor(f.cue.fromSeat, size);
          final to = f.cue.toSeat == null
              ? pot
              : widget.anchorFor(f.cue.toSeat, size);
          if (from == null || to == null) continue;
          final t =
              ((_now - f.start - kChipStagger * f.index).inMicroseconds /
                      flight)
                  .clamp(0.0, 1.0);
          if (t <= 0) continue;
          final p = _arc(from, to, Curves.easeInOut.transform(t), grid.ap);
          children.add(
            _centered(
              p,
              chip,
              grid.ap,
              Image.asset(
                kFlyingChipSprite,
                key: FxKeys.chip,
                fit: BoxFit.contain,
                // 64 px que encolhem: `none` comeria linhas do desenho
                filterQuality: FilterQuality.medium,
                gaplessPlayback: true,
                excludeFromSemantics: true,
              ),
            ),
          );
        }
        if (pot != null) {
          for (final s in _sparks) {
            final t =
                ((_now - s.start).inMicroseconds / kSparkLife.inMicroseconds)
                    .clamp(0.0, 1.0);
            final d = grid.toDp(s.speedAp) * Curves.easeOut.transform(t);
            final p = pot + Offset(math.cos(s.angle), math.sin(s.angle)) * d;
            children.add(
              _centered(
                p,
                spark,
                grid.ap,
                Opacity(
                  opacity: 1 - t,
                  child: CustomPaint(
                    key: FxKeys.spark,
                    painter: _SparkPainter(grid.ap),
                  ),
                ),
              ),
            );
          }
        }
        final toast = _toast;
        return Stack(
          clipBehavior: Clip.none,
          children: <Widget>[
            ...children,
            if (toast != null)
              Positioned.fill(
                child: Center(
                  child: PixelPanel(
                    key: FxKeys.toast,
                    style: PixelPanelStyle.positive,
                    paddingAp: Spacing.s2,
                    child: Text(
                      toast,
                      style: LimiarText.buttonLg.copyWith(
                        color: PixelPanelStyle.positive.onFill,
                      ),
                    ),
                  ),
                ),
              ),
          ],
        );
      },
    );
  }

  /// Arco de Bézier quadrática (o controle sobe acima do meio do caminho).
  static Offset _arc(Offset a, Offset b, double t, double ap) {
    final mid = Offset.lerp(a, b, 0.5)!;
    final lift = math.min(40 * ap, (b - a).distance * 0.35);
    final c = mid - Offset(0, lift);
    final u = 1 - t;
    return a * (u * u) + c * (2 * u * t) + b * (t * t);
  }

  /// [child] centrado em [p], com o canto em múltiplo de 1 ap.
  static Widget _centered(Offset p, double side, double ap, Widget child) =>
      Positioned(
        left: ((p.dx - side / 2) / ap).roundToDouble() * ap,
        top: ((p.dy - side / 2) / ap).roundToDouble() * ap,
        width: side,
        height: side,
        child: child,
      );
}

/// Estrela de quatro pontas: braços dourados de 1 ap e miolo claro.
class _SparkPainter extends CustomPainter {
  const _SparkPainter(this.ap);

  final double ap;

  @override
  void paint(Canvas canvas, Size size) {
    final gold = Paint()
      ..color = Clareira.gold
      ..isAntiAlias = false;
    final mid = (size.width / ap ~/ 2) * ap;
    canvas
      ..drawRect(Rect.fromLTWH(mid, 0, ap, size.height), gold)
      ..drawRect(Rect.fromLTWH(0, mid, size.width, ap), gold)
      ..drawRect(
        Rect.fromLTWH(mid, mid, ap, ap),
        Paint()
          ..color = Clareira.cream
          ..isAntiAlias = false,
      );
  }

  @override
  bool shouldRepaint(_SparkPainter old) => ap != old.ap;
}
