import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/foundation.dart';
import 'package:flutter/physics.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/widgets.dart';

import '../../../app/theme/motion.dart';
import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import 'card_sprite.dart';

export 'card_sprite.dart' show CardSize, CardSprites;

/// Uma carta da mesa (`docs/05` §3.1, §3.3 e §5.1): face ou verso em sprite HD, com idle, voo de
/// distribuição (mola), flip, seleção e tilt pseudo-3D. Parâmetros em [CardMotion].
///
/// **Só renderiza** (`AGENTS.md` §4, regra 1): quem monta a mesa decide o que mostrar ([value]
/// `null` = verso), se a carta está [selected] ou [dimmed] e onde ela nasce ([dealFrom]). Trocar
/// [value] entre `null` e um número anima o flip; trocar [selected]/[dimmed] anima a mola.
///
/// Em repouso o desenho fica em múltiplos de 1 ap (`PixelSnap`); em movimento a posição é livre.
/// "Reduzir movimento" (`docs/05` §5.5; padrão = `MediaQuery.disableAnimations`) desliga idle e
/// tilt e troca as molas por transições de 150 ms.
class CardWidget extends StatefulWidget {
  const CardWidget({
    super.key,
    this.value,
    this.backSku = CardSprites.defaultBack,
    this.size = CardSize.normal,
    this.selected = false,
    this.dimmed = false,
    this.idle = false,
    this.idleSeed = 0,
    this.idleClock,
    this.tilt = false,
    this.dealFrom,
    this.dealDelay = Duration.zero,
    this.onTap,
    this.semanticsLabel,
    this.reduceMotion,
  }) : assert(
          size == CardSize.normal || onTap == null,
          'mini não recebe toque (alvo < 48 dp)',
        );

  /// −1 ou 1…7: face. `null`: verso.
  final int? value;

  /// SKU do verso (`card_back`, `docs/02` §4).
  final String backSku;
  final CardSize size;

  /// Escolha da revelada: sobe 6 ap e cresce 6% (mola).
  final bool selected;

  /// As outras cartas durante a seleção: brilho 70%.
  final bool dimmed;

  /// Idle sutil (`docs/05` §5.1: só nas suas cartas e na placa do limite).
  final bool idle;

  /// Seed do período e da fase do idle (= índice da carta).
  final int idleSeed;

  /// Relógio compartilhado do idle (o `Ticker` único da mesa). `null`: a carta usa um próprio.
  final ValueListenable<Duration>? idleClock;

  /// Tilt pseudo-3D ao tocar/arrastar.
  final bool tilt;

  /// Se não for `null`, a carta nasce deslocada [dealFrom] dp (do baralho) e voa até o slot com
  /// a mola de distribuição, girando de −12° a 0°. Só vale na criação do widget.
  final Offset? dealFrom;

  /// Atraso do voo (`índice × CardMotion.dealStagger`).
  final Duration dealDelay;

  final VoidCallback? onTap;

  /// O que o leitor de tela fala. Padrão: "carta 5", "carta −1" ou "carta fechada".
  final String? semanticsLabel;

  /// Força "Reduzir movimento". `null`: `MediaQuery.disableAnimations`.
  final bool? reduceMotion;

  @override
  State<CardWidget> createState() => CardWidgetState();
}

/// Estado do [CardWidget]. Público só para os testes lerem a transformação.
class CardWidgetState extends State<CardWidget> with TickerProviderStateMixin {
  static const double _deg = math.pi / 180;

  late final AnimationController _deal = AnimationController.unbounded(
    vsync: this,
    value: 0,
  );
  late final AnimationController _flip = AnimationController.unbounded(
    vsync: this,
    value: 1,
  );
  late final AnimationController _select = AnimationController.unbounded(
    vsync: this,
    value: widget.selected ? 1 : 0,
  );
  late final AnimationController _dim = AnimationController.unbounded(
    vsync: this,
    value: widget.dimmed ? 1 : 0,
  );
  late final AnimationController _tiltRelease = AnimationController.unbounded(
    vsync: this,
    value: 0,
  );

  /// Posição do dedo normalizada em [−1, 1] (enquanto pressionado).
  final ValueNotifier<Offset> _pointer = ValueNotifier<Offset>(Offset.zero);
  bool _pressed = false;
  Offset _releaseFrom = Offset.zero;

  Ticker? _idleTicker;
  final ValueNotifier<Duration> _ownClock = ValueNotifier<Duration>(
    Duration.zero,
  );

  late Listenable _listenable;

  /// Período e fase do idle, sorteados pela seed.
  late double _idlePeriodS;
  late double _idlePhase;

  /// Lado que está sendo desenhado (muda no meio do flip).
  int? _shownValue;
  int _flipGeneration = 0;
  Timer? _dealTimer;

  @override
  void initState() {
    super.initState();
    _shownValue = widget.value;
    _seedIdle();
    _rebuildListenable();
    final from = widget.dealFrom;
    if (from != null && from != Offset.zero) {
      _deal.value = 1;
      if (widget.dealDelay > Duration.zero) {
        _dealTimer = Timer(widget.dealDelay, _startDeal);
      } else {
        // espera o primeiro frame para conhecer o "Reduzir movimento" do contexto
        WidgetsBinding.instance.addPostFrameCallback((_) => _startDeal());
      }
    }
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    _syncIdleTicker();
  }

  @override
  void didUpdateWidget(CardWidget oldWidget) {
    final old = oldWidget;
    super.didUpdateWidget(oldWidget);
    if (old.idleSeed != widget.idleSeed) _seedIdle();
    if (old.idleClock != widget.idleClock) _rebuildListenable();
    if (old.value != widget.value) {
      if ((old.value == null) != (widget.value == null)) {
        unawaited(_runFlip());
      } else {
        _shownValue = widget.value;
      }
    }
    if (old.selected != widget.selected) {
      _springTo(_select, widget.selected ? 1 : 0, CardMotion.selectSpring);
    }
    if (old.dimmed != widget.dimmed) {
      _springTo(_dim, widget.dimmed ? 1 : 0, CardMotion.selectSpring);
    }
    if (old.tilt && !widget.tilt) _endTilt();
    _syncIdleTicker();
  }

  @override
  void dispose() {
    _dealTimer?.cancel();
    _idleTicker?.dispose();
    _deal.dispose();
    _flip.dispose();
    _select.dispose();
    _dim.dispose();
    _tiltRelease.dispose();
    _pointer.dispose();
    _ownClock.dispose();
    super.dispose();
  }

  bool get _reduceMotion =>
      widget.reduceMotion ??
      MediaQuery.maybeDisableAnimationsOf(context) ??
      false;

  bool get _idleOn => widget.idle && !_reduceMotion;

  bool get _tiltOn => widget.tilt && !_reduceMotion;

  void _seedIdle() {
    final rnd = math.Random(widget.idleSeed);
    final minS = CardMotion.idlePeriodMin.inMicroseconds / 1e6;
    final maxS = CardMotion.idlePeriodMax.inMicroseconds / 1e6;
    _idlePeriodS = minS + rnd.nextDouble() * (maxS - minS);
    _idlePhase = rnd.nextDouble() * 2 * math.pi;
  }

  ValueListenable<Duration> get _clock => widget.idleClock ?? _ownClock;

  void _rebuildListenable() {
    _listenable = Listenable.merge(<Listenable>[
      _deal,
      _flip,
      _select,
      _dim,
      _tiltRelease,
      _pointer,
      _clock,
    ]);
  }

  void _syncIdleTicker() {
    final wantOwn = _idleOn && widget.idleClock == null;
    if (wantOwn) {
      final ticker = _idleTicker ??= createTicker((e) => _ownClock.value = e);
      if (!ticker.isActive) unawaited(ticker.start());
    } else if (_idleTicker?.isActive ?? false) {
      _idleTicker!.stop();
    }
  }

  void _springTo(
    AnimationController controller,
    double target,
    SpringDescription spring,
  ) {
    if (_reduceMotion) {
      unawaited(
        controller.animateTo(
          target,
          duration: CardMotion.reducedTransition,
          curve: Curves.easeInOut,
        ),
      );
    } else {
      unawaited(
        controller
            .animateWith(
              SpringSimulation(
                spring,
                controller.value,
                target,
                controller.velocity,
              ),
            )
            // a mola para dentro da tolerância: crava o alvo para o repouso ser exato
            .then((_) => _settle(controller, target)),
      );
    }
  }

  void _settle(AnimationController controller, double target) {
    if (mounted && !controller.isAnimating) controller.value = target;
  }

  void _startDeal() {
    if (!mounted) return;
    _springTo(_deal, 0, CardMotion.dealSpring);
  }

  Future<void> _runFlip() async {
    final generation = ++_flipGeneration;
    final reduce = _reduceMotion;
    final half =
        reduce ? CardMotion.reducedTransition ~/ 2 : CardMotion.flipHalf;
    try {
      await _flip
          .animateTo(0, duration: half, curve: CardMotion.flipInCurve)
          .orCancel;
      if (!mounted || generation != _flipGeneration) return;
      setState(() => _shownValue = widget.value);
      await _flip
          .animateTo(1, duration: half, curve: CardMotion.flipOutCurve)
          .orCancel;
      if (!mounted || generation != _flipGeneration || reduce) return;
      await _flip
          .animateWith(
            SpringSimulation(
              CardMotion.flipOvershootSpring,
              1,
              1,
              CardMotion.flipOvershootVelocity,
            ),
          )
          .orCancel;
      _settle(_flip, 1);
    } on TickerCanceled {
      // outro flip (ou o dispose) interrompeu este
    }
  }

  // ── Tilt ──────────────────────────────────────────────────────────────────────────────────

  void _onPointer(PointerEvent event) {
    if (!_tiltOn) return;
    final box = context.findRenderObject() as RenderBox?;
    if (box == null || !box.hasSize) return;
    final size = box.size;
    final local = event.localPosition;
    _pressed = true;
    _tiltRelease.stop();
    _pointer.value = Offset(
      (local.dx / size.width * 2 - 1).clamp(-1.0, 1.0),
      (local.dy / size.height * 2 - 1).clamp(-1.0, 1.0),
    );
  }

  void _onPointerEnd(PointerEvent event) => _endTilt();

  void _endTilt() {
    if (!_pressed) return;
    _pressed = false;
    _releaseFrom = _pointer.value;
    _pointer.value = Offset.zero;
    _tiltRelease.value = 1;
    _springTo(_tiltRelease, 0, CardMotion.tiltReleaseSpring);
  }

  /// Inclinação atual (`dx, dy` ∈ [−1, 1]).
  Offset get _tilt =>
      _pressed ? _pointer.value : _releaseFrom * _tiltRelease.value;

  // ── Composição ────────────────────────────────────────────────────────────────────────────

  bool get _moving =>
      _idleOn ||
      _pressed ||
      _deal.isAnimating ||
      _flip.isAnimating ||
      _select.isAnimating ||
      _dim.isAnimating ||
      _tiltRelease.isAnimating ||
      _deal.value != 0;

  /// Transformação desenhada agora (em volta do centro da carta).
  @visibleForTesting
  Matrix4 get debugTransform => _transform(PixelGrid.of(context));

  /// Brilho atual (1 = normal; 0,7 = escurecida). A mola pode passar do alvo: limita a [0, 1].
  @visibleForTesting
  double get debugBrightness =>
      (1 - (1 - CardMotion.dimmedBrightness) * _dim.value).clamp(0.0, 1.0);

  /// Lado desenhado agora (muda no meio do flip).
  @visibleForTesting
  int? get debugShownValue => _shownValue;

  @visibleForTesting
  bool get debugMoving => _moving;

  Matrix4 _transform(PixelGridData grid) {
    final ap = grid.ap;
    var tx = 0.0, ty = 0.0, rz = 0.0;

    final deal = _deal.value;
    final from = widget.dealFrom;
    if (from != null && deal != 0) {
      tx += from.dx * deal;
      ty += from.dy * deal;
      rz += CardMotion.dealStartRotationDeg * _deg * deal;
    }

    if (_idleOn) {
      final t = _clock.value.inMicroseconds / 1e6;
      ty += math.sin(2 * math.pi * t / _idlePeriodS + _idlePhase) *
          CardMotion.idleAmplitudeAp *
          ap;
      rz += math.sin(
            2 *
                    math.pi *
                    t /
                    (_idlePeriodS * CardMotion.idleRotationPeriodFactor) +
                _idlePhase,
          ) *
          CardMotion.idleRotationDeg *
          _deg;
    }

    final sel = _select.value;
    ty += CardMotion.selectLiftAp * ap * sel;
    final scale = 1 + (CardMotion.selectScale - 1) * sel;

    final m = Matrix4.identity()
      ..translateByDouble(tx, ty, 0, 1)
      ..rotateZ(rz)
      ..scaleByDouble(scale * _flip.value, scale, 1, 1);

    final tilt = _tilt;
    if (tilt != Offset.zero) {
      const theta = CardMotion.tiltMaxDeg * _deg;
      m.multiply(
        Matrix4.identity()
          ..setEntry(3, 2, CardMotion.tiltPerspective)
          ..rotateX(-tilt.dy * theta)
          ..rotateY(tilt.dx * theta),
      );
    }
    return m;
  }

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final size = widget.size.sizeDp(grid);
    final value = widget.value;

    // o sprite só reconstrói quando o lado ou o brilho mudam; o resto do movimento é só a
    // transformação por cima da camada dele
    final sprite = AnimatedBuilder(
      animation: _dim,
      builder: (context, _) => RepaintBoundary(
        child: CardSprite(
          size: widget.size,
          value: _shownValue,
          backSku: widget.backSku,
          brightness: debugBrightness,
        ),
      ),
    );

    Widget card = AnimatedBuilder(
      animation: _listenable,
      child: sprite,
      builder: (context, sprite) {
        final tilt = _tilt;
        return PixelSnap(
          snapped: !_moving,
          child: Transform(
            alignment: Alignment.center,
            transform: _transform(grid),
            child: Stack(
              children: [
                sprite!,
                if (tilt != Offset.zero)
                  Positioned.fill(
                    child: CustomPaint(
                      painter: CardGlarePainter(tilt: tilt, apDp: grid.ap),
                    ),
                  ),
              ],
            ),
          ),
        );
      },
    );

    if (_tiltOn) {
      card = Listener(
        onPointerDown: _onPointer,
        onPointerMove: _onPointer,
        onPointerUp: _onPointerEnd,
        onPointerCancel: _onPointerEnd,
        child: card,
      );
    }
    if (widget.onTap != null) {
      card = GestureDetector(
        onTap: widget.onTap,
        behavior: HitTestBehavior.opaque,
        child: card,
      );
    }

    return Semantics(
      label: widget.semanticsLabel ??
          (value == null
              ? 'carta fechada'
              : 'carta ${CardSprites.valueText(value)}'),
      selected: widget.selected,
      button: widget.onTap != null,
      excludeSemantics: true,
      child: RepaintBoundary(
        child: SizedBox.fromSize(size: size, child: card),
      ),
    );
  }
}

/// Faixa de brilho do tilt (`docs/05` §5.1): 1 ap de largura, perpendicular à direção do dedo,
/// deslizando para o lado oposto; cor de `paper100` a branco, com 30% de opacidade escalada pela
/// intensidade do tilt. Fica 1 ap para dentro da borda (não pinta os cantos transparentes).
class CardGlarePainter extends CustomPainter {
  const CardGlarePainter({required this.tilt, required this.apDp});

  final Offset tilt;
  final double apDp;

  @override
  void paint(Canvas canvas, Size size) {
    final strength = math.min(tilt.distance, 1.0);
    if (strength == 0) return;
    final center = size.center(Offset.zero);
    final anchor =
        center - Offset(tilt.dx * size.width / 2, tilt.dy * size.height / 2);
    final reach = size.longestSide;
    final width = CardMotion.glareWidthAp * apDp;
    final alpha = CardMotion.glareWhiteOpacity * strength;
    final band = Rect.fromLTRB(-width / 2, -reach, width / 2, reach);
    canvas
      ..save()
      ..clipRect(
        Rect.fromLTRB(apDp, apDp, size.width - apDp, size.height - apDp),
      )
      ..translate(anchor.dx, anchor.dy)
      ..rotate(math.atan2(tilt.dy, tilt.dx))
      ..drawRect(
        band,
        Paint()
          ..isAntiAlias = false
          ..shader = LinearGradient(
            begin: Alignment.topCenter,
            end: Alignment.bottomCenter,
            colors: <Color>[
              LimiarColors.paper100.withValues(alpha: alpha),
              const Color(0xFFFFFFFF).withValues(alpha: alpha),
              LimiarColors.paper100.withValues(alpha: alpha),
            ],
          ).createShader(band),
      )
      ..restore();
  }

  @override
  bool shouldRepaint(CardGlarePainter old) =>
      old.tilt != tilt || old.apDp != apDp;
}
