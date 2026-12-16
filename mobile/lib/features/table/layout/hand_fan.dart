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
import '../fx/seat_prizes.dart';
import '../state/table_store.dart';
import '../widgets/card_widget.dart';
import '../widgets/settings_sheet.dart' show IconSprite;
import 'seat_tags.dart';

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

  /// A mesa inteira vê esta carta: a revelada (já aberta) e as compradas (`docs/05` §4.4). As
  /// outras só você vê ("na mão"). Vem só do `origin` e do `faceUp` que o servidor mandou.
  bool get onDisplay =>
      origin == CardOrigin.hit || (origin == CardOrigin.reveal && faceUp);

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
    final prizes =
        you == null ? SeatPrizes.none : ref.watch(seatPrizesProvider(you));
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
                // escolha aberta e sem carta tocada: a legenda vira a dica (P-55)
                pickHint: reveal?.yourChoice != null &&
                    (pendingSlot ?? reveal?.yourChoice?.slot) == null,
              ),
            ),
            SizedBox(width: grid.toDp(Spacing.s2)),
            HandInfo(
              sum: cards.isEmpty ? null : _sum(cards),
              limit: limit,
              stack: seat?.stack,
              // a aposta da rodada como o servidor mandou: o cliente não soma nada (P-60)
              bet: seat?.roundContrib,
              prizes: prizes,
              youSeat: you,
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
    this.pickHint = false,
  });

  final List<HandCard> cards;
  final String backSku;

  /// Troca a legenda `NA MÃO` pela dica `TOQUE NUMA CARTA` (`docs/05` §4.4, P-55).
  final bool pickHint;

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
    final captionStyle =
        LimiarText.label.copyWith(color: LimiarColors.text300);
    final scaler = MediaQuery.textScalerOf(context);
    double captionDp(String text) {
      final tp = TextPainter(
        text: TextSpan(text: text, style: captionStyle),
        textDirection: TextDirection.ltr,
        textScaler: scaler,
        maxLines: 1,
      )..layout();
      return tp.width;
    }

    final captionH = scaler.scale(LimiarText.label.fontSize!) *
        (LimiarText.label.height ?? 1.2);
    return LayoutBuilder(
      builder: (context, box) {
        final availableAp = grid.toAp(box.maxWidth);
        final plan = HandFanPlan.of(
          <bool>[for (final c in cards) c.onDisplay],
          availableAp: availableAp.floor(),
          // com a janela de escolha aberta, a legenda reserva o espaço da dica (o leque não pula
          // quando a carta é tocada)
          captionHandAp: (math.max(
                    captionDp(kHandCaption),
                    choosing ? captionDp(kPickHint) : 0,
                  ) /
                  grid.ap)
              .ceil(),
          captionDisplayAp: (captionDp(kDisplayCaption) / grid.ap).ceil(),
        );
        final cardW = grid.toDp(CardSize.normal.widthAp);
        final cardH = grid.toDp(CardSize.normal.heightAp);
        final touchW = math.max(cardW, kCardTouchDp);
        final touchH = math.max(cardH, kCardTouchDp);
        final extra = (touchW - cardW) / 2;
        final pad = (touchH - cardH) / 2;
        final lift = grid.toDp(kLiftAp);
        final markerGap = grid.toDp(1);
        final markerH = grid.toDp(kMarkerAp);
        final captionGap = grid.toDp(1);
        final top = math.max(0.0, lift - pad);
        final bottom = math.max(
          0.0,
          markerGap + markerH + captionGap + captionH - pad,
        );
        final captionTop = top + pad + cardH + markerGap + markerH + captionGap;
        Widget caption(Key key, String text, PlanGroup g, {Color? color}) =>
            Positioned(
              left: grid.toDp(g.left),
              width: grid.toDp(g.width) + 2 * extra,
              top: captionTop,
              child: ExcludeSemantics(
                child: Text(
                  text,
                  key: key,
                  maxLines: 1,
                  softWrap: false,
                  overflow: TextOverflow.visible,
                  textAlign: TextAlign.center,
                  style: color == null
                      ? captionStyle
                      : captionStyle.copyWith(color: color),
                ),
              ),
            );
        return Align(
          alignment: Alignment.bottomCenter,
          child: SizedBox(
            width: grid.toDp(plan.width) + 2 * extra,
            height: top + touchH + bottom,
            child: Stack(
              clipBehavior: Clip.none,
              children: <Widget>[
                for (var i = 0; i < cards.length; i++)
                  Positioned(
                    left: grid.toDp(plan.lefts[i]),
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
                if (plan.inHand case final g?)
                  caption(
                    kHandCaptionKey,
                    pickHint ? kPickHint : kHandCaption,
                    g,
                    color: pickHint ? LimiarColors.gold300 : null,
                  ),
                if (plan.onDisplay case final g?)
                  caption(kDisplayCaptionKey, kDisplayCaption, g),
                if (plan.separatorLeft case final x?)
                  Positioned(
                    key: kHandSeparatorKey,
                    left: grid.toDp(x) + extra,
                    top: top + pad,
                    width: grid.toDp(1),
                    height: cardH,
                    child: CustomPaint(painter: _DashPainter(apDp: grid.ap)),
                  ),
              ],
            ),
          ),
        );
      },
    );
  }
}

/// Legendas dos dois grupos do leque (`docs/05` §4.4).
const String kHandCaption = 'NA MÃO';

/// No lugar de `NA MÃO`, enquanto você ainda não tocou numa carta na escolha da revelada (P-55).
const String kPickHint = 'TOQUE NUMA CARTA';
const String kDisplayCaption = 'À MOSTRA';
const Key kHandCaptionKey = Key('hand-caption-in-hand');
const Key kDisplayCaptionKey = Key('hand-caption-on-display');
const Key kHandSeparatorKey = Key('hand-separator');

/// Vão entre os grupos (o separador pontilhado fica no meio dele), em ap.
const int kGroupGapAp = 5;

/// Um grupo do leque: posição e largura em ap (a largura já cobre a legenda).
@immutable
final class PlanGroup {
  const PlanGroup(this.left, this.width);

  final int left;
  final int width;

  @override
  bool operator ==(Object other) =>
      other is PlanGroup && other.left == left && other.width == width;

  @override
  int get hashCode => Object.hash(left, width);

  @override
  String toString() => 'PlanGroup($left, $width)';
}

/// Onde cada carta cai no leque de dois grupos (`docs/05` §4.4). Pura: o teste confere sem montar
/// widget. As cartas "na mão" ficam à esquerda e as "à mostra" à direita, **cada grupo na ordem
/// do snapshot**; `lefts[i]` é a posição da carta `i` do snapshot (a chave do alvo de toque segue
/// o índice do snapshot, não a posição na tela).
@immutable
final class HandFanPlan {
  const HandFanPlan({
    required this.lefts,
    required this.step,
    required this.width,
    required this.inHand,
    required this.onDisplay,
    required this.separatorLeft,
  });

  /// [onDisplay] diz, para cada carta do snapshot, se ela está à mostra. [availableAp] é a largura
  /// da faixa; as legendas medem [captionHandAp] e [captionDisplayAp] e nunca saem do grupo.
  factory HandFanPlan.of(
    List<bool> onDisplay, {
    required int availableAp,
    int captionHandAp = 0,
    int captionDisplayAp = 0,
  }) {
    final cardW = CardSize.normal.widthAp;
    final nHand = onDisplay.where((d) => !d).length;
    final nShown = onDisplay.length - nHand;
    final groups = (nHand > 0 ? 1 : 0) + (nShown > 0 ? 1 : 0);
    final gap = groups == 2 ? kGroupGapAp : 0;

    int groupWidth(int n, int step, int caption) =>
        n == 0 ? 0 : math.max(cardW + step * (n - 1), caption);
    int total(int step) =>
        groupWidth(nHand, step, captionHandAp) +
        groupWidth(nShown, step, captionDisplayAp) +
        gap;

    // maior passo (30 → 8 ap) em que os dois grupos cabem na faixa
    var step = 8;
    for (var s = cardW + Spacing.s1; s >= 8; s--) {
      if (total(s) <= availableAp) {
        step = s;
        break;
      }
    }

    final handW = groupWidth(nHand, step, captionHandAp);
    final shownW = groupWidth(nShown, step, captionDisplayAp);
    const handLeft = 0;
    final shownLeft = handW + gap;
    // cartas centradas dentro do grupo quando a legenda é mais larga que elas
    int cardsLeft(int groupLeft, int groupW, int n) =>
        groupLeft + (groupW - (cardW + step * (n - 1))) ~/ 2;
    final lefts = <int>[];
    var h = 0;
    var d = 0;
    for (final shown in onDisplay) {
      if (shown) {
        lefts.add(cardsLeft(shownLeft, shownW, nShown) + step * d++);
      } else {
        lefts.add(cardsLeft(handLeft, handW, nHand) + step * h++);
      }
    }
    return HandFanPlan(
      lefts: lefts,
      step: step,
      width: handW + shownW + gap,
      inHand: nHand == 0 ? null : PlanGroup(handLeft, handW),
      onDisplay: nShown == 0 ? null : PlanGroup(shownLeft, shownW),
      separatorLeft: groups == 2 ? handW + gap ~/ 2 : null,
    );
  }

  final List<int> lefts;
  final int step;

  /// Largura total do leque em ap.
  final int width;
  final PlanGroup? inHand;
  final PlanGroup? onDisplay;

  /// Posição (ap) do separador pontilhado; `null` com um grupo só.
  final int? separatorLeft;
}

/// Linha vertical pontilhada de 1 ap entre os grupos: 2 ap cheios, 2 ap vazios.
class _DashPainter extends CustomPainter {
  const _DashPainter({required this.apDp});

  final double apDp;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..color = LimiarColors.graphite400
      ..isAntiAlias = false;
    final dash = 2 * apDp;
    for (var y = 0.0; y < size.height; y += 2 * dash) {
      canvas.drawRect(
        Rect.fromLTWH(0, y, apDp, math.min(dash, size.height - y)),
        paint,
      );
    }
  }

  @override
  bool shouldRepaint(_DashPainter old) => old.apDp != apDp;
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
  const HandInfo({
    super.key,
    this.sum,
    this.limit,
    this.stack,
    this.bet,
    this.prizes = SeatPrizes.none,
    this.youSeat,
  });

  final int? sum;
  final int? limit;
  final int? stack;

  /// `Seat.roundContrib` do seu assento, como o servidor mandou (só exibe; `null`/0 = nada).
  final int? bet;

  /// Seu prêmio da mão (`PotsAwarded`), um por pote; no lugar da aposta (`docs/05` §4.4).
  final SeatPrizes prizes;

  /// Seu assento, só para as chaves de teste das etiquetas.
  final int? youSeat;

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
            if (prizes.isNotEmpty) ...<Widget>[
              SizedBox(height: grid.toDp(Spacing.s1)),
              Row(
                mainAxisSize: MainAxisSize.min,
                children: <Widget>[
                  const IconSprite(
                    'crown',
                    key: Key('prize-crown-you'),
                    sizeAp: 14,
                  ),
                  SizedBox(width: grid.toDp(1)),
                  PrizeTag(
                    key: prizeTagKey(youSeat ?? -1),
                    prizes: prizes,
                  ),
                ],
              ),
            ] else if ((bet ?? 0) > 0) ...<Widget>[
              SizedBox(height: grid.toDp(Spacing.s1)),
              Text('APOSTA', style: label),
              BetTag(key: betTagKey(youSeat ?? -1), amount: bet!, scale: 2),
            ],
          ],
        ),
      ),
    );
  }
}
