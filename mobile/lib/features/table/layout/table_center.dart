/// Centro da mesa (`docs/05` §4): limite no círculo do cenário, baralho e potes. Só exibe o que o
/// servidor mandou: `limit`, `deckCount`, `pots` e `BetPlaced.potTotal` (MOB-07).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../lobby/clareira.dart' show DigitText;
import '../fx/draw_flight.dart';
import '../fx/limit_roll.dart';
import '../fx/pop_digits.dart';
import '../state/table_store.dart';
import '../widgets/card_sprite.dart';
import '../widgets/clareira.dart';
import 'hand_banners.dart';
import 'table_geometry.dart';

class TableCenter extends ConsumerWidget {
  const TableCenter({super.key, required this.potTop});

  /// Do topo desta região até a faixa do pote e do baralho, em dp.
  final double potTop;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final limit = ref.watch(limitProvider);
    final deck = ref.watch(deckCountProvider);
    final pots = ref.watch(potsProvider);
    final live = ref.watch(potTotalProvider);
    final hasOutcome = ref.watch(localHandResultProvider) != null;
    final grid = PixelGrid.of(context);
    final side = grid.toDp(_deckAp);
    return Builder(
      builder: (context) {
        // o pote fica na faixa logo abaixo do círculo, que é desenhado no cenário
        final limitH = math.min(
          grid.toDp(2 * TableMinimums.limitHalfAp),
          potTop,
        );
        return Stack(
          children: <Widget>[
            Positioned(
              left: 0,
              right: 0,
              top: 0,
              height: limitH,
              child: Center(
                child: FittedBox(
                  fit: BoxFit.scaleDown,
                  child: LimitRoll(
                    limit: limit,
                    builder: (context, shown) => LimitPlate(limit: shown),
                  ),
                ),
              ),
            ),
            if (!hasOutcome)
              Positioned(
                left: grid.toDp(6),
                width: side,
                top: potTop,
                bottom: 0,
                child: Center(
                  child: FittedBox(
                    fit: BoxFit.scaleDown,
                    child: DeckStack(count: deck),
                  ),
                ),
              ),
            // Aviso central de desfecho (Payout) ou anúncio breve de troca de fase (que
            // substitui a pílula de potes enquanto visível para nada vazar por trás):
            // sempre na faixa abaixo do limite e acima das cartas, sem interceptar toques.
            Positioned(
              left: hasOutcome ? 0 : side + grid.toDp(6),
              right: hasOutcome ? 0 : side + grid.toDp(6),
              top: potTop,
              bottom: 0,
              child: hasOutcome
                  ? const HandOutcomeBanner()
                  : PhaseAnnouncementBanner(
                      fallback: Center(
                        child: PotsRow(pots: pots, liveTotal: live),
                      ),
                    ),
            ),
          ],
        );
      },
    );
  }

  /// Largura reservada ao baralho; a mesma sobra à direita mantém o pote no eixo.
  static const int _deckAp = 36;
}

/// Limite da mão, no meio do círculo do cenário.
class LimitPlate extends StatelessWidget {
  const LimitPlate({super.key, required this.limit});

  /// Limite da mão (`null` entre mãos: mostra `−`).
  final int? limit;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return Semantics(
      container: true,
      label: limit == null ? 'limite indefinido' : 'limite $limit',
      excludeSemantics: true,
      child: SizedBox(
        key: const Key('limit-plate'),
        width: grid.toDp(54),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            Text(
              'LIMITE',
              maxLines: 1,
              style: Clareira.text(
                13,
                weight: 600,
                color: Clareira.gold,
              ).copyWith(letterSpacing: 1.0),
            ),
            SizedBox(height: grid.toDp(1)),
            PixelDigits(
              limit == null ? '−' : '$limit',
              scale: 4,
              color: Clareira.cream,
              shadowColor: LimiarColors.ink900,
            ),
          ],
        ),
      ),
    );
  }
}

/// Baralho: verso mini e quantas cartas restam (some quando não há mão).
class DeckStack extends StatelessWidget {
  const DeckStack({super.key, required this.count});

  final int count;

  @override
  Widget build(BuildContext context) {
    if (count <= 0) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    return Semantics(
      label: 'baralho, $count cartas',
      excludeSemantics: true,
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          Stack(
            key: DeckAnchor.maybeOf(context),
            clipBehavior: Clip.none,
            children: <Widget>[
              // o monte: duas bordas de carta aparecendo embaixo
              for (final i in const <int>[2, 1])
                Positioned.fill(
                  top: grid.toDp(i),
                  bottom: -grid.toDp(i),
                  child: ColoredBox(
                    color: i == 1
                        ? const Color(0xFFC1AD77)
                        : const Color(0xFF213332),
                  ),
                ),
              const CardSprite(size: CardSize.mini),
            ],
          ),
          SizedBox(width: grid.toDp(Spacing.s1)),
          PixelDigits.chips(
            count,
            key: const Key('deck-count'),
            color: Clareira.cream,
            shadowColor: LimiarColors.ink900,
          ),
        ],
      ),
    );
  }
}

/// `Pote 250 · Paralelo 120`: um item por pote que o servidor mandou. Na rodada de apostas, antes
/// de o servidor montar os potes, mostra o `potTotal` do último `BetPlaced` como `Pote`.
class PotsRow extends StatelessWidget {
  const PotsRow({super.key, required this.pots, this.liveTotal});

  final List<PotDto> pots;
  final int? liveTotal;

  @override
  Widget build(BuildContext context) {
    final live = liveTotal;
    final items = <(String, int)>[
      if (live != null)
        ('Pote', live)
      else
        for (final p in pots) (p.index == 0 ? 'Pote' : 'Paralelo', p.amount),
    ];
    if (items.isEmpty) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final label = Clareira.text(17, onScene: false);
    return FittedBox(
      fit: BoxFit.scaleDown,
      child: ScenePlate(
        outlined: true,
        child: Padding(
          padding: EdgeInsets.symmetric(
            horizontal: grid.toDp(Spacing.s4),
            vertical: grid.toDp(1),
          ),
          child: Row(
            key: const Key('pots-row'),
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.center,
            children: <Widget>[
              for (var i = 0; i < items.length; i++) ...<Widget>[
                if (i > 0) Text('  ·  ', style: label),
                DigitText(items[i].$1, style: label),
                SizedBox(width: grid.toDp(Spacing.s1)),
                const ClareiraIcon('ficha', sizeAp: 10),
                SizedBox(width: grid.toDp(Spacing.s1)),
                PopDigits(
                  items[i].$2,
                  scale: 1,
                  color: Clareira.cream,
                  shadowColor: LimiarColors.ink900,
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}
