/// Centro da mesa (`docs/05` §4): placa do limite em dourado, baralho e potes. Só exibe o que o
/// servidor mandou: `limit`, `deckCount`, `pots` e `BetPlaced.potTotal` (MOB-07).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../fx/limit_roll.dart';
import '../fx/pop_digits.dart';
import '../state/table_store.dart';
import '../widgets/card_sprite.dart';

class TableCenter extends ConsumerWidget {
  const TableCenter({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final limit = ref.watch(limitProvider);
    final deck = ref.watch(deckCountProvider);
    final pots = ref.watch(potsProvider);
    final live = ref.watch(potTotalProvider);
    final grid = PixelGrid.of(context);
    return FittedBox(
      fit: BoxFit.scaleDown,
      child: SizedBox(
        width: grid.toDp(PixelGridData.targetWidthAp),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            SizedBox(
              width: grid.toDp(PixelGridData.targetWidthAp),
              child: Stack(
                alignment: Alignment.center,
                children: <Widget>[
                  LimitRoll(
                    limit: limit,
                    builder: (context, shown) => LimitPlate(limit: shown),
                  ),
                  Positioned(
                    left: grid.toDp(Spacing.s2),
                    top: 0,
                    bottom: 0,
                    child: Center(child: DeckStack(count: deck)),
                  ),
                ],
              ),
            ),
            SizedBox(height: grid.toDp(Spacing.s1)),
            PotsRow(pots: pots, liveTotal: live),
          ],
        ),
      ),
    );
  }
}

/// Placa do limite: dourada, número grande (`PixelDigits` escala 4).
class LimitPlate extends StatelessWidget {
  const LimitPlate({super.key, required this.limit});

  /// Limite da mão (`null` entre mãos: mostra `−`).
  final int? limit;

  @override
  Widget build(BuildContext context) {
    const style = PixelPanelStyle.primary;
    return Semantics(
      container: true,
      label: limit == null ? 'limite indefinido' : 'limite $limit',
      excludeSemantics: true,
      child: PixelPanel(
        key: const Key('limit-plate'),
        style: style,
        paddingAp: Spacing.s1,
        widthAp: 56,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            Text(
              'LIMITE',
              maxLines: 1,
              style: LimiarText.label.copyWith(color: style.onFill),
            ),
            PixelDigits(
              limit == null ? '−' : '$limit',
              scale: 4,
              color: style.onFill,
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
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          const CardSprite(size: CardSize.mini),
          SizedBox(height: grid.toDp(1)),
          PixelDigits.chips(
            count,
            key: const Key('deck-count'),
            scale: 2,
            color: LimiarColors.text100,
            shadowColor: LimiarColors.ink900,
          ),
        ],
      ),
    );
  }
}

/// `POTE 250 · PARALELO 120`: um item por pote que o servidor mandou. Na rodada de apostas, antes
/// de o servidor montar os potes, mostra o `potTotal` do último `BetPlaced` como `POTE`.
class PotsRow extends StatelessWidget {
  const PotsRow({super.key, required this.pots, this.liveTotal});

  final List<PotDto> pots;
  final int? liveTotal;

  @override
  Widget build(BuildContext context) {
    final live = liveTotal;
    final items = <(String, int)>[
      if (live != null)
        ('POTE', live)
      else
        for (final p in pots) (p.index == 0 ? 'POTE' : 'PARALELO', p.amount),
    ];
    if (items.isEmpty) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final label = LimiarText.label.copyWith(color: LimiarColors.text300);
    return FittedBox(
      fit: BoxFit.scaleDown,
      child: Row(
        key: const Key('pots-row'),
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.center,
        children: <Widget>[
          for (var i = 0; i < items.length; i++) ...<Widget>[
            if (i > 0) Text('  ·  ', style: label),
            Text(items[i].$1, style: label),
            SizedBox(width: grid.toDp(Spacing.s1)),
            PopDigits(
              items[i].$2,
              scale: 2,
              color: LimiarColors.gold300,
              shadowColor: LimiarColors.ink900,
            ),
          ],
        ],
      ),
    );
  }
}
