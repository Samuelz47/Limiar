/// Tela de procura de mesa (`docs/05` §4.2): fica no lugar do lobby enquanto o jogador está na
/// fila e por cima da mesa até a primeira mão começar (D-242). Só mostra a entrada que ele pediu e
/// a animação de espera; quem decide quando a mesa começa é o servidor.
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../../core/scenery.dart';
import '../shop/chips_texts.dart' show fullChips;
import '../table/widgets/card_widget.dart';
import 'clareira.dart';

/// Uma volta da onda das cartas.
const Duration kQueueWaveDuration = Duration(milliseconds: 1400);

/// Logo do jogo (96×24 px).
class LimiarLogo extends StatelessWidget {
  const LimiarLogo({super.key, required this.width});

  final double width;

  @override
  Widget build(BuildContext context) => Image.asset(
    'assets/sprites/brand/wordmark_limiar.png',
    width: width,
    height: width / 4,
    fit: BoxFit.fill,
    filterQuality: FilterQuality.none,
    gaplessPlayback: true,
    semanticLabel: 'Limiar',
  );
}

/// [content] em tela cheia, sobre a clareira.
class QueueScreen extends StatelessWidget {
  const QueueScreen({super.key, required this.content});

  final QueueContent content;

  @override
  Widget build(BuildContext context) => Stack(
    fit: StackFit.expand,
    children: <Widget>[
      const ColoredBox(color: LimiarColors.abyss),
      const Scenery(scene: 'forest'),
      SafeArea(child: ContentWidth(child: content)),
    ],
  );
}

class QueueContent extends StatefulWidget {
  const QueueContent({
    super.key,
    required this.buyIn,
    required this.cancel,
    this.backSku = CardSprites.defaultBack,
    this.error,
  });

  final int buyIn;

  /// Verso equipado, o mesmo que a mesa vai ver.
  final String backSku;

  /// Botão de sair da fila, montado pelo lobby.
  final Widget cancel;
  final String? error;

  @override
  State<QueueContent> createState() => _QueueContentState();
}

class _QueueContentState extends State<QueueContent>
    with SingleTickerProviderStateMixin {
  late final AnimationController _wave = AnimationController(
    vsync: this,
    duration: kQueueWaveDuration,
  );

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    // "Reduzir movimento" (`docs/05` §5.5): cartas paradas.
    if (MediaQuery.disableAnimationsOf(context)) {
      _wave
        ..stop()
        ..value = 0;
    } else if (!_wave.isAnimating) {
      _wave.repeat();
    }
  }

  @override
  void dispose() {
    _wave.dispose();
    super.dispose();
  }

  /// Quanto a carta [index] está levantada agora, de 0 a 1.
  double _lift(int index) =>
      math.max(0, math.sin(2 * math.pi * (_wave.value - index * 0.15)));

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final rise = 8 * grid.ap;
    final media = MediaQuery.of(context);
    return LayoutBuilder(
      builder: (context, box) {
        final screen = media.size.height;
        final logo = box.maxWidth * 0.54;
        final cards = CardSize.normal.sizeDp(grid);
        // cartas logo abaixo do portal, que o cenário põe a 1/3 da altura da tela
        final top = math.max(0.0, screen * 0.06 - media.padding.top);
        final gap = math.max(
          8.0,
          screen * 0.39 - media.padding.top - top - logo / 4 - rise,
        );
        return Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            Expanded(
              child: SingleChildScrollView(
                child: Column(
                  children: <Widget>[
                    SizedBox(height: top),
                    LimiarLogo(width: logo),
                    SizedBox(height: gap),
                    ExcludeSemantics(
                      child: AnimatedBuilder(
                        animation: _wave,
                        builder: (context, _) => Row(
                          mainAxisSize: MainAxisSize.min,
                          children: <Widget>[
                            for (var i = 0; i < 3; i++)
                              Padding(
                                padding: EdgeInsets.fromLTRB(6, rise, 6, 0),
                                child: Column(
                                  children: <Widget>[
                                    Transform.translate(
                                      offset: Offset(0, -rise * _lift(i)),
                                      child: CardWidget(
                                        backSku: widget.backSku,
                                      ),
                                    ),
                                    const SizedBox(height: 6),
                                    _Shadow(
                                      width:
                                          cards.width * (0.9 - 0.2 * _lift(i)),
                                    ),
                                  ],
                                ),
                              ),
                          ],
                        ),
                      ),
                    ),
                    const SizedBox(height: 16),
                    CustomPaint(
                      size: Size(box.maxWidth * 0.6, 12),
                      painter: const _OrnamentPainter(),
                    ),
                    const SizedBox(height: 16),
                    Padding(
                      padding: const EdgeInsets.symmetric(horizontal: 16),
                      child: Semantics(
                        liveRegion: true,
                        child: Text(
                          'Procurando mesa...',
                          textAlign: TextAlign.center,
                          style: LimiarText.title.copyWith(
                            color: LimiarColors.gold300,
                          ),
                        ),
                      ),
                    ),
                    const SizedBox(height: 12),
                    Semantics(
                      label: 'Entrada de ${fullChips(widget.buyIn)} fichas',
                      excludeSemantics: true,
                      child: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: <Widget>[
                          Text(
                            'Entrada',
                            style: LimiarText.body.copyWith(
                              fontSize: 18,
                              color: LimiarColors.text300,
                            ),
                          ),
                          const SizedBox(width: 8),
                          const ClareiraIcon('ficha', size: 20),
                          const SizedBox(width: 4),
                          DigitText(
                            fullChips(widget.buyIn),
                            style: LimiarText.body.copyWith(
                              fontSize: 18,
                              color: LimiarColors.gold300,
                            ),
                          ),
                        ],
                      ),
                    ),
                    const SizedBox(height: 12),
                  ],
                ),
              ),
            ),
            if (widget.error != null)
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 0, 16, 12),
                child: Semantics(
                  liveRegion: true,
                  child: Text(
                    widget.error!,
                    textAlign: TextAlign.center,
                    style: LimiarText.body,
                  ),
                ),
              ),
            Padding(
              padding: EdgeInsets.fromLTRB(
                box.maxWidth * 0.17,
                0,
                box.maxWidth * 0.17,
                math.max(16, screen * 0.11 - media.padding.bottom),
              ),
              child: widget.cancel,
            ),
          ],
        );
      },
    );
  }
}

class _Shadow extends StatelessWidget {
  const _Shadow({required this.width});

  final double width;

  @override
  Widget build(BuildContext context) => Container(
    width: width,
    height: 6,
    decoration: BoxDecoration(
      color: LimiarColors.abyss.withAlpha(0xAA),
      borderRadius: BorderRadius.all(Radius.elliptical(width / 2, 3)),
    ),
  );
}

/// Linha pontilhada que some para os lados, com um losango no meio.
class _OrnamentPainter extends CustomPainter {
  const _OrnamentPainter();

  static const double _unit = 2;

  @override
  void paint(Canvas canvas, Size size) {
    final center = size.center(Offset.zero);
    final paint = Paint()..isAntiAlias = false;
    final count = ((size.width / 2 - 16) / _unit).floor();
    for (var i = 0; i < count; i++) {
      paint.color = LimiarColors.gold300.withAlpha(
        (190 * (1 - i / count)).round(),
      );
      for (final side in const <int>[-1, 1]) {
        canvas.drawRect(
          Rect.fromCenter(
            center: center + Offset(side * (16 + i * _unit), 0),
            width: _unit,
            height: _unit,
          ),
          paint,
        );
      }
    }
    paintPixelDiamond(canvas, center, _unit);
  }

  @override
  bool shouldRepaint(_OrnamentPainter old) => false;
}
