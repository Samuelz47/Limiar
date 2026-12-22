/// Assento de oponente no arco do topo (`docs/05` §4): avatar com anel do timer, cartas mini,
/// nome e stack. Só exibe o que o servidor mandou no [SeatDto] (`AGENTS.md` §4, regra 1; MOB-07).
library;

import 'dart:math' as math;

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

  /// Faixa das cartas (`docs/05` §4.4): a linha das fechadas (só o topo do verso, sobre a base do
  /// avatar), um vão e a linha das à mostra.
  static const int cardsTopAp = 23;
  static const int stripHeightAp = 6;
  static const int rowGapAp = 2;

  /// Topo da linha das à mostra, relativo à faixa.
  static const int openTopAp = stripHeightAp + rowGapAp;
  static const int cardsHeightAp = openTopAp + 20;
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
    final cardsLabel = _cardsLabel(dto.cards ?? const <CardDto>[]);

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
          '${cardsLabel.isEmpty ? '' : ', $cardsLabel'}'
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

  /// "N fechadas, M à mostra"; grupo vazio não é falado.
  static String _cardsLabel(List<CardDto> cards) {
    final open = cards.where((c) => _MiniHand.faceValue(c) != null).length;
    final closed = cards.length - open;
    return <String>[
      if (closed > 0) '$closed ${closed == 1 ? 'fechada' : 'fechadas'}',
      if (open > 0) '$open à mostra',
    ].join(', ');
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

/// Passo máximo entre fechadas e passo mínimo e máximo entre cartas à mostra, em ap (o valor do
/// canto tem 7 ap de largura; abaixo de 5 ap de passo
/// ele some sob a carta seguinte).
const int kHiddenStepMaxAp = 15;
const int kOpenStepMinAp = 5;
const int kOpenStepMaxAp = 10;

/// Cartas à mostra que cabem em `TableGeometry.seatWidthAp` no passo mínimo.
const int kOpenVisibleMax = 5;

/// Lugar de uma carta mini na faixa de cartas do assento, em ap.
@immutable
final class MiniSlot {
  const MiniSlot(this.left, this.top, this.height);

  final int left;
  final int top;

  /// Altura visível: a fechada encaixada mostra só o topo do verso.
  final int height;
}

/// Onde cada carta vai, na ordem do `faceUp` do snapshot (`docs/05` §4.4): fechadas na linha de
/// cima, à mostra na de baixo, cada linha centrada no assento. Pura: o teste confere sem montar
/// widget.
class MiniHandPlan {
  const MiniHandPlan(this.slots, this.overflow);

  factory MiniHandPlan.of(List<bool> faceUp) {
    final open = faceUp.where((f) => f).length;
    final hidden = faceUp.length - open;
    final cardW = CardSize.mini.widthAp;
    final cardH = CardSize.mini.heightAp;
    final overflow = math.max(0, open - kOpenVisibleMax);
    final shown = open - overflow;

    int step(int count, int min, int max) => count < 2
        ? 0
        : ((TableGeometry.seatWidthAp - cardW) ~/ (count - 1)).clamp(min, max);
    int start(int count, int step) => count == 0
        ? 0
        : (TableGeometry.seatWidthAp - cardW - step * (count - 1)) ~/ 2;

    final hStep = step(hidden, 1, kHiddenStepMaxAp);
    final oStep = step(shown, kOpenStepMinAp, kOpenStepMaxAp);
    final hStart = start(hidden, hStep);
    final oStart = start(shown, oStep);
    // Sem nenhuma à mostra, as fechadas aparecem inteiras na linha de baixo.
    final hTop = open == 0 ? SeatMetrics.openTopAp : 0;
    final hHeight = open == 0 ? cardH : SeatMetrics.stripHeightAp;

    final slots = <MiniSlot?>[];
    var h = 0;
    var o = 0;
    for (final f in faceUp) {
      if (f) {
        final i = o++ - overflow;
        slots.add(
          i < 0
              ? null
              : MiniSlot(oStart + oStep * i, SeatMetrics.openTopAp, cardH),
        );
      } else {
        slots.add(MiniSlot(hStart + hStep * h++, hTop, hHeight));
      }
    }
    return MiniHandPlan(slots, overflow);
  }

  /// Um por carta; `null` = à mostra antiga, resumida em `+k`.
  final List<MiniSlot?> slots;

  /// Quantas à mostra ficaram fora (`+k`).
  final int overflow;
}

/// Cartas mini do oponente em dois grupos: fechadas e à mostra.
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
      for (final c in cards) faceValue(c) != null,
    ]);
    return Stack(
      clipBehavior: Clip.none,
      children: <Widget>[
        for (var i = 0; i < cards.length; i++)
          if (plan.slots[i] case final slot?)
            Positioned(
              // a carta que muda de linha no showdown mantém o estado (e o flip)
              key: ValueKey<int>(i),
              left: grid.toDp(slot.left),
              top: grid.toDp(slot.top),
              child: ClipRect(
                clipper: _StripClipper(
                  slot.height < CardSize.mini.heightAp
                      ? grid.toDp(slot.height)
                      : null,
                ),
                child: CardWidget(
                  size: CardSize.mini,
                  value: faceValue(cards[i]),
                  backSku: backSku,
                  dimmed: dimmed,
                  dimmedBrightness: 0.55,
                  flipDelay: flipDelay,
                  bestHand: bestHand,
                ),
              ),
            ),
        if (plan.overflow > 0)
          Positioned(
            left: 0,
            bottom: 0,
            child: PixelPanel(
              key: const Key('opponent-overflow'),
              style: PixelPanelStyle.button,
              paddingAp: 1,
              child: Text(
                '+${plan.overflow}',
                maxLines: 1,
                textScaler: TextScaler.noScaling,
                style: LimiarText.label.copyWith(
                  color: PixelPanelStyle.button.onFill,
                ),
              ),
            ),
          ),
      ],
    );
  }

  /// Valor só se o servidor mandou a face aberta (`faceUp`); fechada = verso.
  static int? faceValue(CardDto c) => switch (c) {
        PublicCardDto(:final value) => value,
        OwnCardDto(:final value, faceUp: true) => value,
        _ => null,
      };
}

/// Corta a carta encaixada na altura [heightDp]; `null` não corta (o contorno da melhor mão e a
/// elevação passam da carta).
class _StripClipper extends CustomClipper<Rect> {
  const _StripClipper(this.heightDp);

  final double? heightDp;

  @override
  Rect getClip(Size size) => heightDp == null
      ? (Offset.zero & size).inflate(size.longestSide)
      : Rect.fromLTWH(0, 0, size.width, heightDp!);

  @override
  bool shouldReclip(_StripClipper old) => old.heightDp != heightDp;
}
