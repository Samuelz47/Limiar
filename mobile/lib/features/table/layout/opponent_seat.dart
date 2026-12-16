/// Assento de oponente no arco do topo (`docs/05` §4): avatar com anel do timer, cartas mini,
/// nome e stack. Só exibe o que o servidor mandou no [SeatDto] (`AGENTS.md` §4, regra 1; MOB-07).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../../core/time/server_clock.dart';
import '../fx/card_choreography.dart';
import '../fx/pop_digits.dart';
import '../fx/seat_prizes.dart';
import '../state/table_store.dart';
import '../widgets/card_widget.dart';
import '../widgets/settings_sheet.dart' show IconSprite;
import 'avatar_sprite.dart';
import 'seat_tags.dart';
import 'table_clock.dart';
import 'table_geometry.dart';
import 'timer_ring.dart';

/// Medidas do assento em ap (a altura total soma a linha do nome, que cresce com a escala de
/// texto: ver [OpponentSeat.heightDp]).
abstract final class SeatMetrics {
  /// Avatar (32) + anel (1 de cada lado).
  static const int ringAp = kAvatarAp + 2;

  /// A mini sobrepõe a base do avatar.
  static const int cardsTopAp = 26;
  static const int cardsHeightAp = 20;
  static const int nameTopAp = cardsTopAp + cardsHeightAp + 1;

  /// Dígitos do stack. `docs/05` §2.3 pede escala 2, mas 5 assentos em 180 ap deixam 34 ap por
  /// coluna e um stack de 3 dígitos em escala 2 já ocupa 34 ap (os vizinhos encostam): escala 1.
  static const int stackScale = 1;
  static const int stackHeightAp = 7 * stackScale;

  /// Linha da aposta da rodada ou do prêmio, abaixo do stack (`docs/05` §4.4).
  static const int tagGapAp = 1;
  static const int tagHeightAp = kSeatTagHeightAp;

  /// Coroa do premiado, no canto superior direito do avatar.
  static const int crownAp = 16;
}

class OpponentSeat extends ConsumerWidget {
  const OpponentSeat({super.key, required this.seat});

  /// Assento do servidor (0..5).
  final int seat;

  /// Altura natural do assento em dp com a escala de texto atual.
  static double heightDp(BuildContext context) {
    final grid = PixelGrid.of(context);
    return grid.toDp(
          SeatMetrics.nameTopAp +
              1 +
              SeatMetrics.stackHeightAp +
              SeatMetrics.tagGapAp +
              SeatMetrics.tagHeightAp,
        ) +
        _nameHeightDp(context);
  }

  static double _nameHeightDp(BuildContext context) =>
      MediaQuery.textScalerOf(context).scale(LimiarText.caption.fontSize!) *
      (LimiarText.caption.height ?? 1.2);

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final dto = ref.watch(seatProvider(seat));
    if (dto == null || dto.status == SeatStatus.empty) {
      return const SizedBox.shrink();
    }
    final turn = ref.watch(seatTurnProvider(seat));
    final clock = ref.watch(serverClockProvider);
    return _SeatView(
      key: ValueKey<String>('opponent-$seat'),
      dto: dto,
      deadline: turn?.deadline,
      clock: clock,
      flipDelay: ref.watch(flipDelayProvider(seat)),
      bestHand: ref.watch(isBestHandProvider(seat)),
      prizes: ref.watch(seatPrizesProvider(seat)),
    );
  }
}

class _SeatView extends StatelessWidget {
  const _SeatView({
    super.key,
    required this.dto,
    required this.deadline,
    required this.clock,
    required this.flipDelay,
    required this.bestHand,
    required this.prizes,
  });

  final SeatDto dto;
  final int? deadline;
  final ServerClock clock;

  /// Escalonamento do flip da revelação e do showdown (`docs/05` §5.1).
  final Duration flipDelay;

  /// Melhor mão do showdown: as cartas sobem 4 ap com borda `gold500`.
  final bool bestHand;

  /// Prêmios do assento no `PotsAwarded` (vazio = não ganhou): moldura, coroa e `+valor`.
  final SeatPrizes prizes;

  bool get _out =>
      dto.status == SeatStatus.folded ||
      dto.status == SeatStatus.sittingOut ||
      dto.status == SeatStatus.waiting;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final width = grid.toDp(TableGeometry.seatWidthAp);
    final height = OpponentSeat.heightDp(context);
    final nameH = OpponentSeat._nameHeightDp(context);
    final name = dto.displayName ?? '';
    final stack = dto.stack ?? 0;
    final chip = _statusChip(dto.status);

    final seatBody = RepaintBoundary(
      child: SizedBox(
        width: width,
        height: height,
        child: Stack(
          clipBehavior: Clip.none,
          children: <Widget>[
            Positioned(
              left: 0,
              top: 0,
              child: TimerRing(
                clock: clock,
                deadline: deadline,
                prize: prizes.isNotEmpty,
                child: AvatarSprite(
                  sku: dto.avatarSku,
                  name: name,
                  brightness: _out ? 0.55 : 1,
                ),
              ),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: grid.toDp(SeatMetrics.cardsTopAp),
              height: grid.toDp(SeatMetrics.cardsHeightAp),
              child: _MiniHand(
                cards: dto.cards ?? const <CardDto>[],
                backSku: dto.cardBackSku ?? CardSprites.defaultBack,
                dimmed: _out,
                flipDelay: flipDelay,
                bestHand: bestHand,
              ),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: grid.toDp(SeatMetrics.nameTopAp),
              height: nameH,
              child: Text(
                name,
                key: Key('opponent-name-${dto.seat}'),
                maxLines: 1,
                softWrap: false,
                overflow: TextOverflow.ellipsis,
                textAlign: TextAlign.center,
                style: LimiarText.caption.copyWith(color: LimiarColors.text100),
              ),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: grid.toDp(SeatMetrics.nameTopAp + 1) + nameH,
              child: Center(child: _StackDigits(stack: stack)),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: grid.toDp(
                    SeatMetrics.nameTopAp +
                        1 +
                        SeatMetrics.stackHeightAp +
                        SeatMetrics.tagGapAp,
                  ) +
                  nameH,
              height: grid.toDp(SeatMetrics.tagHeightAp),
              child: _tag(),
            ),
            if (prizes.isNotEmpty)
              Positioned(
                left: grid
                    .toDp(TableGeometry.seatWidthAp - SeatMetrics.crownAp + 2),
                top: -grid.toDp(2),
                child: IconSprite(
                  'crown',
                  key: Key('prize-crown-${dto.seat}'),
                  sizeAp: SeatMetrics.crownAp,
                ),
              ),
            if (chip != null)
              Positioned(
                left: 0,
                right: 0,
                top: grid.toDp(1),
                child: Center(child: _StatusChip(chip)),
              ),
          ],
        ),
      ),
    );

    return Semantics(
      container: true,
      label: '$name, $stack fichas${chip == null ? '' : ', ${chip.text}'}'
          '${prizes.isEmpty ? '' : ', ganhou ${prizes.amounts.join(' e ')}'}',
      excludeSemantics: true,
      child: seatBody,
    );
  }

  /// Prêmio da mão (se ganhou) ou aposta da rodada (se `roundContrib > 0`), como o servidor
  /// mandou. Zero ou ausente = nada na linha.
  Widget _tag() {
    if (prizes.isNotEmpty) {
      return Center(
        child: PrizeTag(key: prizeTagKey(dto.seat), prizes: prizes),
      );
    }
    final bet = dto.roundContrib ?? 0;
    if (bet <= 0) return const SizedBox.shrink();
    return Center(
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: BetTag(key: betTagKey(dto.seat), amount: bet),
      ),
    );
  }

  static _Chip? _statusChip(SeatStatus s) => switch (s) {
        SeatStatus.folded => const _Chip('DESISTIU', PixelPanelStyle.disabled),
        SeatStatus.allIn => const _Chip('ALL-IN', PixelPanelStyle.danger),
        SeatStatus.stayed => const _Chip('PAROU', PixelPanelStyle.button),
        SeatStatus.sittingOut =>
          const _Chip('AUSENTE', PixelPanelStyle.disabled),
        SeatStatus.waiting => const _Chip('ESPERA', PixelPanelStyle.disabled),
        _ => null,
      };
}

class _Chip {
  const _Chip(this.text, this.style);
  final String text;
  final PixelPanelStyle style;
}

/// Chip de status (sempre texto, nunca só cor: `docs/05` §2.1).
class _StatusChip extends StatelessWidget {
  const _StatusChip(this.chip);

  final _Chip chip;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return ConstrainedBox(
      constraints:
          BoxConstraints(maxWidth: grid.toDp(TableGeometry.seatWidthAp)),
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: PixelPanel(
          style: chip.style,
          paddingAp: 1,
          child: Text(
            chip.text,
            maxLines: 1,
            style: LimiarText.label.copyWith(color: chip.style.onFill),
          ),
        ),
      ),
    );
  }
}

/// Stack em `PixelDigits` ([SeatMetrics.stackScale]), dourado, centrado.
class _StackDigits extends StatelessWidget {
  const _StackDigits({required this.stack});

  final int stack;

  @override
  Widget build(BuildContext context) {
    return SizedBox(
      height: PixelGrid.of(context).toDp(SeatMetrics.stackHeightAp),
      child: Align(
        alignment: Alignment.topCenter,
        child: PopDigits(
          stack,
          scale: SeatMetrics.stackScale,
          color: LimiarColors.gold300,
          shadowColor: LimiarColors.ink900,
        ),
      ),
    );
  }
}

/// Passo entre cartas fechadas do oponente em ap (só a borda aparece).
const int kHiddenStepAp = 3;

/// Passo mínimo e máximo entre cartas abertas em ap (o valor do canto tem 7 ap de largura).
const int kOpenStepMinAp = 4;
const int kOpenStepMaxAp = 10;

/// Posições em ap de cada carta mini, na ordem de `faceUp` (fechadas primeiro, abertas depois) e
/// a largura total. Pura: o teste confere sem montar widget.
class MiniHandPlan {
  const MiniHandPlan(this.lefts, this.width);

  factory MiniHandPlan.of(List<bool> faceUp) {
    final hidden = faceUp.where((f) => !f).length;
    final open = faceUp.length - hidden;
    final cardW = CardSize.mini.widthAp;
    final openStart = hidden * kHiddenStepAp;
    var step = kOpenStepMaxAp;
    if (open > 1) {
      final room = TableGeometry.seatWidthAp - cardW - openStart;
      step = (room ~/ (open - 1)).clamp(kOpenStepMinAp, kOpenStepMaxAp);
    }
    final lefts = <int>[];
    var h = 0;
    var o = 0;
    for (final f in faceUp) {
      lefts.add(f ? openStart + step * o++ : kHiddenStepAp * h++);
    }
    final end = open == 0
        ? (hidden - 1) * kHiddenStepAp + cardW
        : openStart + step * (open - 1) + cardW;
    return MiniHandPlan(lefts, faceUp.isEmpty ? 0 : end);
  }

  final List<int> lefts;
  final int width;
}

/// Cartas mini do oponente, centradas. As fechadas ficam coladas à esquerda (só mostram a borda)
/// e as abertas vêm depois, espaçadas para o valor do canto aparecer.
class _MiniHand extends StatelessWidget {
  const _MiniHand({
    required this.cards,
    required this.backSku,
    required this.dimmed,
    required this.flipDelay,
    required this.bestHand,
  });

  final List<CardDto> cards;
  final String backSku;
  final bool dimmed;
  final Duration flipDelay;
  final bool bestHand;

  @override
  Widget build(BuildContext context) {
    if (cards.isEmpty) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final plan = MiniHandPlan.of(<bool>[
      for (final c in cards) _faceValue(c) != null,
    ]);
    return Align(
      alignment: Alignment.topCenter,
      child: SizedBox(
        width: grid.toDp(plan.width),
        height: grid.toDp(SeatMetrics.cardsHeightAp),
        child: Stack(
          clipBehavior: Clip.none,
          children: <Widget>[
            for (var i = 0; i < cards.length; i++)
              Positioned(
                left: grid.toDp(plan.lefts[i]),
                top: 0,
                child: CardWidget(
                  size: CardSize.mini,
                  value: _faceValue(cards[i]),
                  backSku: backSku,
                  dimmed: dimmed,
                  dimmedBrightness: 0.55,
                  flipDelay: flipDelay,
                  bestHand: bestHand,
                ),
              ),
          ],
        ),
      ),
    );
  }

  /// Valor só se o servidor mandou a face aberta (`faceUp`); fechada = verso.
  static int? _faceValue(CardDto c) => switch (c) {
        PublicCardDto(:final value) => value,
        OwnCardDto(:final value, faceUp: true) => value,
        _ => null,
      };
}
