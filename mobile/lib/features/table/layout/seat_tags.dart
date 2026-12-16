/// Etiquetas do assento (`docs/05` §4.4, D-049): a aposta da rodada (P-60) e o prêmio da mão
/// (P-61). Só exibem o que o servidor mandou; nenhuma delas soma nada (`AGENTS.md` §4, regra 1).
library;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../fx/seat_prizes.dart';
import '../widgets/settings_sheet.dart' show IconSprite;

/// Chave da etiqueta de aposta do assento [seat] (oponentes e você).
Key betTagKey(int seat) => Key('bet-tag-$seat');

/// Chave da etiqueta de prêmio do assento [seat].
Key prizeTagKey(int seat) => Key('prize-tag-$seat');

/// Altura da etiqueta em ap (os 7 ap dos dígitos mais 1 ap de respiro em cima e embaixo).
const int kSeatTagHeightAp = 9;

/// Aposta da rodada: ficha + valor de `Seat.roundContrib`, como o servidor mandou.
class BetTag extends StatelessWidget {
  const BetTag({super.key, required this.amount, this.scale = 1});

  final int amount;
  final int scale;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return Semantics(
      container: true,
      label: 'apostou $amount na rodada',
      excludeSemantics: true,
      child: Row(
        mainAxisSize: MainAxisSize.min,
        children: <Widget>[
          IconSprite('coin', sizeAp: scale == 1 ? 6 : 8),
          SizedBox(width: grid.toDp(1)),
          PixelDigits.chips(
            amount,
            scale: scale,
            color: LimiarColors.text100,
            shadowColor: LimiarColors.ink900,
          ),
        ],
      ),
    );
  }
}

/// Prêmio da mão: `+valor` dourado, um por pote em que o assento ganhou (na ordem do servidor).
class PrizeTag extends StatelessWidget {
  const PrizeTag({super.key, required this.prizes});

  final SeatPrizes prizes;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return Semantics(
      container: true,
      label: 'ganhou ${prizes.amounts.join(' e ')}',
      excludeSemantics: true,
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            for (var i = 0; i < prizes.amounts.length; i++) ...<Widget>[
              if (i > 0) SizedBox(width: grid.toDp(1)),
              ColoredBox(
                color: LimiarColors.gold500,
                child: Padding(
                  padding: EdgeInsets.symmetric(
                    horizontal: grid.toDp(1),
                    vertical: grid.toDp(1),
                  ),
                  child: PixelDigits.chips(
                    prizes.amounts[i],
                    signed: true,
                    color: LimiarColors.ink900,
                  ),
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }
}
