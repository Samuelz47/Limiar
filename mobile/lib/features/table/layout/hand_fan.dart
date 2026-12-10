/// Suas cartas em leque, soma e stack (`docs/05` §4, zona "Suas cartas"). Só exibe o que o
/// servidor mandou; a soma é o único número derivado e vale **só para a própria mão**, só para
/// mostrar (`docs/05` §4: "soma local só para exibir"; MOB-07 proíbe o total de mão alheia).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../fx/card_choreography.dart';
import '../fx/pop_digits.dart';
import '../fx/saved_glow.dart';
import '../state/table_store.dart';
import '../widgets/card_widget.dart';

/// Elevação da carta selecionada (`docs/05` §5.1: sobe 6 ap), reservada acima do leque.
const int kLiftAp = 6;

/// Marcador sob a carta: estrela = revelada, mais = comprada (`docs/05` §4).
const int kMarkerAp = 5;

/// Alvo de toque mínimo de uma carta (`docs/05` §2.4; fecha a P-23).
const double kCardTouchDp = kMinTouchTargetDp;

/// Chave do alvo de toque da carta na posição [index] do leque (para teste).
Key cardTouchKey(int index) => Key('hand-card-$index');

/// Uma carta sua, como o servidor mandou: as 3 iniciais trazem `slot` (`OwnCardDto`); as compradas
/// já são abertas e chegam sem `slot` (`PublicCardDto`).
@immutable
final class HandCard {
  const HandCard({
    required this.value,
    this.slot,
    this.origin,
    this.faceUp = false,
  });

  /// Converte uma carta do próprio assento; `null` para carta fechada sem valor (não deveria
  /// existir na própria mão).
  static HandCard? from(CardDto c) => switch (c) {
        OwnCardDto() => HandCard(
            value: c.value,
            slot: c.slot,
            origin: c.origin,
            faceUp: c.faceUp,
          ),
        PublicCardDto() => HandCard(
            value: c.value,
            origin: c.origin,
            faceUp: true,
          ),
        _ => null,
      };

  final int value;

  /// Slot da carta inicial (0..2), usado no `ChooseReveal`; `null` nas compradas.
  final int? slot;
  final CardOrigin? origin;
  final bool faceUp;
}

/// Faixa da mão: leque à esquerda, soma e stack à direita.
class HandZone extends ConsumerWidget {
  const HandZone({super.key, this.onCardTap, this.pendingSlot});

  /// Toque numa carta (escolha da revelada: M3-T8). `null` desliga o toque.
  final ValueChanged<int>? onCardTap;

  /// Carta tocada e ainda não enviada (`MOSTRAR`): sobe como selecionada. Sem ela, vale a
  /// escolha que o servidor já registrou (`reveal.yourChoice`).
  final int? pendingSlot;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final you = ref.watch(yourSeatProvider);
    final seat = you == null ? null : ref.watch(seatProvider(you));
    final reveal = ref.watch(revealProvider);
    final limit = ref.watch(limitProvider);
    final folded = seat?.status == SeatStatus.folded;
    final best = you != null && ref.watch(isBestHandProvider(you));
    final cards = <HandCard>[
      for (final c in seat?.cards ?? const <CardDto>[])
        if (HandCard.from(c) case final card?) card,
    ];
    final grid = PixelGrid.of(context);
    return FittedBox(
      fit: BoxFit.scaleDown,
      alignment: Alignment.center,
      child: SizedBox(
        width: grid.toDp(PixelGridData.targetWidthAp - 2 * Spacing.s2),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.end,
          children: <Widget>[
            Expanded(
              child: HandFan(
                cards: cards,
                backSku: seat?.cardBackSku ?? CardSprites.defaultBack,
                // a janela de revelação aberta: as outras escurecem depois da escolha
                selectedSlot: pendingSlot ?? reveal?.yourChoice?.slot,
                choosing: reveal != null,
                folded: folded,
                bestHand: best,
                onCardTap: onCardTap,
              ),
            ),
            SizedBox(width: grid.toDp(Spacing.s2)),
            HandInfo(
              sum: cards.isEmpty ? null : _sum(cards),
              limit: limit,
              stack: seat?.stack,
            ),
          ],
        ),
      ),
    );
  }

  /// Soma das **suas** cartas, só para exibir (o servidor decide estouro e vencedor).
  static int _sum(List<HandCard> cards) =>
      cards.fold<int>(0, (total, c) => total + c.value);
}

/// Leque das cartas do jogador local. Cada carta tem um alvo de toque de pelo menos
/// [kCardTouchDp] em largura e altura, mesmo quando o desenho é menor (P-23).
class HandFan extends StatelessWidget {
  const HandFan({
    super.key,
    required this.cards,
    this.backSku = CardSprites.defaultBack,
    this.selectedSlot,
    this.choosing = false,
    this.folded = false,
    this.bestHand = false,
    this.onCardTap,
  });

  final List<HandCard> cards;
  final String backSku;

  /// Slot da carta escolhida para mostrar (vem do servidor: `reveal.yourChoice`).
  final int? selectedSlot;

  /// Janela de escolha aberta: depois da escolha, as outras escurecem.
  final bool choosing;

  /// Você desistiu: as cartas deslizam, inclinam e somem (`docs/05` §5.1).
  final bool folded;

  /// Sua mão é a melhor do showdown (o servidor premiou): as cartas sobem 4 ap com borda dourada.
  final bool bestHand;
  final ValueChanged<int>? onCardTap;

  /// Passo entre cartas em ap: 30 (com respiro) até caber em [availableAp].
  static int stepAp(int count, double availableAp) {
    if (count <= 1) return 0;
    final cardW = CardSize.normal.widthAp;
    final fit = ((availableAp - cardW) / (count - 1)).floor();
    return math.max(8, math.min(cardW + Spacing.s1, fit));
  }

  @override
  Widget build(BuildContext context) {
    if (cards.isEmpty) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    return LayoutBuilder(
      builder: (context, box) {
        final availableAp = grid.toAp(box.maxWidth);
        final step = stepAp(cards.length, availableAp);
        final cardW = grid.toDp(CardSize.normal.widthAp);
        final cardH = grid.toDp(CardSize.normal.heightAp);
        final touchW = math.max(cardW, kCardTouchDp);
        final touchH = math.max(cardH, kCardTouchDp);
        final extra = (touchW - cardW) / 2;
        final fanW = grid.toDp(
          CardSize.normal.widthAp + step * (cards.length - 1),
        );
        final pad = (touchH - cardH) / 2;
        final lift = grid.toDp(kLiftAp);
        final markerGap = grid.toDp(1);
        final markerH = grid.toDp(kMarkerAp);
        final top = math.max(0.0, lift - pad);
        final bottom = math.max(0.0, markerGap + markerH - pad);
        return Align(
          alignment: Alignment.bottomCenter,
          child: SizedBox(
            width: fanW + 2 * extra,
            height: top + touchH + bottom,
            child: Stack(
              clipBehavior: Clip.none,
              children: <Widget>[
                for (var i = 0; i < cards.length; i++)
                  Positioned(
                    left: grid.toDp(step * i),
                    top: top,
                    width: touchW,
                    height: touchH,
                    child: _CardSlot(
                      key: cardTouchKey(i),
                      card: cards[i],
                      backSku: backSku,
                      selected: cards[i].slot != null &&
                          selectedSlot == cards[i].slot,
                      dimmed: choosing &&
                          selectedSlot != null &&
                          selectedSlot != cards[i].slot,
                      folded: folded,
                      bestHand: bestHand,
                      // a carta que acabou de entrar é a que pode ter salvado: pisca o "SALVO!"
                      glows: i == cards.length - 1,
                      markerTop: pad + cardH + markerGap,
                      // só as 3 cartas iniciais (com slot) podem ser escolhidas para mostrar
                      onTap: onCardTap == null || cards[i].slot == null
                          ? null
                          : () => onCardTap!(cards[i].slot!),
                    ),
                  ),
              ],
            ),
          ),
        );
      },
    );
  }
}

class _CardSlot extends StatelessWidget {
  const _CardSlot({
    super.key,
    required this.card,
    required this.backSku,
    required this.selected,
    required this.dimmed,
    required this.folded,
    required this.bestHand,
    required this.glows,
    required this.markerTop,
    required this.onTap,
  });

  final HandCard card;
  final String backSku;
  final bool selected;
  final bool dimmed;
  final bool folded;
  final bool bestHand;

  /// Esta carta pode receber o brilho do "SALVO!" (a última da mão).
  final bool glows;

  /// Distância do topo do alvo de toque até o marcador (logo abaixo da carta).
  final double markerTop;
  final VoidCallback? onTap;

  @override
  Widget build(BuildContext context) {
    final marker = switch (card.origin) {
      CardOrigin.reveal when card.faceUp => _Marker.star,
      CardOrigin.hit => _Marker.plus,
      _ => null,
    };
    final face = CardWidget(
      value: card.value,
      backSku: backSku,
      selected: selected,
      dimmed: dimmed,
      folded: folded,
      bestHand: bestHand,
      tilt: onTap != null,
    );
    final label = StringBuffer('carta ${card.value}');
    if (marker == _Marker.star) label.write(', revelada');
    if (marker == _Marker.plus) label.write(', comprada');
    return Semantics(
      button: onTap != null,
      selected: selected,
      label: label.toString(),
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap,
        child: Stack(
          clipBehavior: Clip.none,
          alignment: Alignment.center,
          children: <Widget>[
            SavedGlow(enabled: glows, child: face),
            if (marker != null)
              Positioned(
                top: markerTop,
                left: 0,
                right: 0,
                child: Center(child: _MarkerView(marker)),
              ),
          ],
        ),
      ),
    );
  }
}

enum _Marker { star, plus }

class _MarkerView extends StatelessWidget {
  const _MarkerView(this.marker);

  final _Marker marker;

  static const List<String> _star = <String>[
    '..X..',
    '.XXX.',
    'XXXXX',
    '.XXX.',
    '.X.X.',
  ];
  static const List<String> _plus = <String>[
    '..X..',
    '..X..',
    'XXXXX',
    '..X..',
    '..X..',
  ];

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final star = marker == _Marker.star;
    return CustomPaint(
      size: Size.square(grid.toDp(kMarkerAp)),
      painter: _BitmapPainter(
        rows: star ? _star : _plus,
        apDp: grid.ap,
        color: star ? LimiarColors.gold300 : LimiarColors.jade400,
      ),
    );
  }
}

class _BitmapPainter extends CustomPainter {
  const _BitmapPainter({
    required this.rows,
    required this.apDp,
    required this.color,
  });

  final List<String> rows;
  final double apDp;
  final Color color;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..color = color
      ..isAntiAlias = false;
    for (var y = 0; y < rows.length; y++) {
      for (var x = 0; x < rows[y].length; x++) {
        if (rows[y][x] == 'X') {
          canvas.drawRect(
            Rect.fromLTWH(x * apDp, y * apDp, apDp, apDp),
            paint,
          );
        }
      }
    }
  }

  @override
  bool shouldRepaint(_BitmapPainter old) =>
      old.rows != rows || old.apDp != apDp || old.color != color;
}

/// Soma e stack, à direita do leque. [sum] e [stack] já vêm prontos (`null` = não mostra).
class HandInfo extends StatelessWidget {
  const HandInfo({super.key, this.sum, this.limit, this.stack});

  final int? sum;
  final int? limit;
  final int? stack;

  /// Largura da coluna em ap.
  static const int widthAp = 52;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final label = LimiarText.label.copyWith(color: LimiarColors.text300);
    final sum = this.sum;
    final stack = this.stack;
    return SizedBox(
      width: grid.toDp(widthAp),
      child: FittedBox(
        fit: BoxFit.scaleDown,
        alignment: Alignment.bottomLeft,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: <Widget>[
            if (sum != null) ...<Widget>[
              Text('SOMA', style: label),
              Row(
                mainAxisSize: MainAxisSize.min,
                children: <Widget>[
                  PixelDigits.chips(
                    sum,
                    key: const Key('hand-sum'),
                    scale: 2,
                    color: LimiarColors.text100,
                    shadowColor: LimiarColors.ink900,
                  ),
                  if (limit != null) ...<Widget>[
                    Text(' / ', style: label),
                    PixelDigits.chips(
                      limit!,
                      key: const Key('hand-limit'),
                      scale: 2,
                      color: LimiarColors.gold300,
                      shadowColor: LimiarColors.ink900,
                    ),
                  ],
                ],
              ),
              SizedBox(height: grid.toDp(Spacing.s1)),
            ],
            if (stack != null) ...<Widget>[
              Text('STACK', style: label),
              PopDigits(
                stack,
                key: const Key('hand-stack'),
                scale: 2,
                color: LimiarColors.gold300,
                shadowColor: LimiarColors.ink900,
              ),
            ],
          ],
        ),
      ),
    );
  }
}
