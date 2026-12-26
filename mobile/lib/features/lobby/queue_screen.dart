/// Tela de procura de mesa (`docs/05` §4.2): fica no lugar do lobby enquanto o jogador está na
/// fila e por cima da mesa até a primeira mão começar (D-242). Só mostra o que ele pediu (sala e buy-in) e a animação de espera; quem decide quando a mesa
/// começa é o servidor.
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';

import '../../app/content_width.dart';
import '../../app/theme/theme.dart';
import '../../core/pixel/pixel.dart';
import '../table/background/felt_background.dart';
import '../table/widgets/card_widget.dart';

/// Uma volta da onda das cartas.
const Duration kQueueWaveDuration = Duration(milliseconds: 1400);

/// [content] em tela cheia, com o feltro do lobby.
class QueueScreen extends StatelessWidget {
  const QueueScreen({super.key, required this.content});

  final QueueContent content;

  @override
  Widget build(BuildContext context) => FeltBackground(
    intensity: FeltBackground.lobbyIntensity,
    fallbackColor: LimiarColors.abyss,
    child: SafeArea(
      child: ContentWidth(
        child: Padding(padding: const EdgeInsets.all(16), child: content),
      ),
    ),
  );
}

class QueueContent extends StatefulWidget {
  const QueueContent({
    super.key,
    required this.roomName,
    required this.buyIn,
    required this.cancel,
    this.backSku = CardSprites.defaultBack,
    this.error,
  });

  final String roomName;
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
    final rise = 8 * PixelGrid.of(context).ap;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        Expanded(
          child: Center(
            child: SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: <Widget>[
                  ExcludeSemantics(
                    child: AnimatedBuilder(
                      animation: _wave,
                      builder: (context, _) => Row(
                        mainAxisSize: MainAxisSize.min,
                        children: <Widget>[
                          for (var i = 0; i < 3; i++)
                            Padding(
                              padding: EdgeInsets.fromLTRB(4, rise, 4, 0),
                              child: Transform.translate(
                                offset: Offset(0, -rise * _lift(i)),
                                child: CardWidget(backSku: widget.backSku),
                              ),
                            ),
                        ],
                      ),
                    ),
                  ),
                  const SizedBox(height: 24),
                  Semantics(
                    liveRegion: true,
                    child: Text(
                      'Procurando mesa...',
                      textAlign: TextAlign.center,
                      style: LimiarText.title,
                    ),
                  ),
                  const SizedBox(height: 8),
                  Text(
                    '${widget.roomName} · buy-in ${formatChips(widget.buyIn)}',
                    textAlign: TextAlign.center,
                    style: LimiarText.caption,
                  ),
                ],
              ),
            ),
          ),
        ),
        if (widget.error != null) ...<Widget>[
          Text(
            widget.error!,
            textAlign: TextAlign.center,
            style: LimiarText.body,
          ),
          const SizedBox(height: 8),
        ],
        widget.cancel,
      ],
    );
  }
}
