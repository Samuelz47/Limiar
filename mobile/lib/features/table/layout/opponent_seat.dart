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
import '../widgets/card_sprite.dart' show dimColor;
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

/// Passo máximo entre cartas lado a lado, em ap (15 = sem se tocar).
const int kMiniStepMaxAp = 15;

/// Ficha de valor (`docs/05` §4.4): o mesmo selo do canto da mini, 9 ap de altura, com 2 ap de
/// vão (cabe o contorno da melhor mão) e no máximo duas fileiras.
const int kChipHeightAp = 9;
const int kChipGapAp = 2;

/// Largura em ap do selo do canto da mini (`MiniCornerValue`): glifos e 1 ap de cada lado.
int cornerWidthAp(int value) =>
    PixelGlyphs.measure(CardSprites.valueText(value)) + 2;

/// Sinal estreito da ficha (3 ap): com o glifo de 5 ap, o "−1" mediria 13 ap e a fileira
/// levaria só duas fichas.
const int kChipSignAp = 3;

/// Largura da ficha do valor: 7 ap; o −1, 9 ap (margem, sinal e o glifo, cuja coluna vazia
/// faz o vão e a margem).
int chipWidthAp(int value) => value < 0 ? 1 + kChipSignAp + 5 : 7;

/// Largura da etiqueta `+k`: margem, sinal, vão, dígitos e margem.
int overflowWidthAp(int hidden) =>
    kChipSignAp + 3 + PixelGlyphs.measure('$hidden');

/// O que o plano precisa saber de cada carta: o valor (`null` = fechada) e se é a revelada.
typedef MiniCard = ({int? value, bool revealed});

/// Lugar de uma carta (ou ficha de valor) na faixa de cartas do assento, em ap.
@immutable
final class MiniSlot {
  const MiniSlot(
    this.left,
    this.top,
    this.width,
    this.height, {
    this.chip = false,
  });

  final int left;
  final int top;
  final int width;

  /// Altura visível: a fechada encaixada mostra só o topo do verso.
  final int height;

  /// Ficha só com o valor, no lugar da mini.
  final bool chip;
}

/// Onde cada carta vai, na ordem do snapshot (`docs/05` §4.4): fechadas na linha de cima, à
/// mostra na de baixo. O valor de toda carta à mostra visível aparece inteiro: minis sobrepostas
/// enquanto couber, senão fichas de valor. Pura: o teste confere sem montar widget.
class MiniHandPlan {
  const MiniHandPlan(this.slots, {this.overflow = 0, this.overflowSlot});

  factory MiniHandPlan.of(List<MiniCard> cards) {
    final open = <int>[
      for (var i = 0; i < cards.length; i++)
        if (cards[i].value != null) i,
    ];
    final slots = List<MiniSlot?>.filled(cards.length, null);
    _placeHidden(cards, slots, open.isEmpty);
    if (open.isEmpty || _placeMinis(cards, open, slots)) {
      return MiniHandPlan(slots);
    }
    return _placeChips(cards, open, slots);
  }

  /// Um por carta; `null` = à mostra resumida em `+k`.
  final List<MiniSlot?> slots;

  /// Quantas à mostra ficaram fora (`+k`), e onde vai a etiqueta.
  final int overflow;
  final MiniSlot? overflowSlot;

  static int get _seatW => TableGeometry.seatWidthAp;
  static int get _cardW => CardSize.mini.widthAp;
  static int get _cardH => CardSize.mini.heightAp;

  static void _placeHidden(
    List<MiniCard> cards,
    List<MiniSlot?> slots,
    bool alone,
  ) {
    final hidden = <int>[
      for (var i = 0; i < cards.length; i++)
        if (cards[i].value == null) i,
    ];
    final n = hidden.length;
    final step =
        n < 2 ? 0 : ((_seatW - _cardW) ~/ (n - 1)).clamp(1, kMiniStepMaxAp);
    final start = (_seatW - _cardW - step * (n - 1)) ~/ 2;
    // Sem nenhuma à mostra, as fechadas aparecem inteiras na linha de baixo.
    final top = alone ? SeatMetrics.openTopAp : 0;
    final height = alone ? _cardH : SeatMetrics.stripHeightAp;
    for (var k = 0; k < n; k++) {
      slots[hidden[k]] = MiniSlot(start + step * k, top, _cardW, height);
    }
  }

  /// Minis: cada carta coberta precisa mostrar o selo do canto (1 ap da borda + os glifos).
  static bool _placeMinis(
    List<MiniCard> cards,
    List<int> open,
    List<MiniSlot?> slots,
  ) {
    final need = <int>[
      for (final i in open.take(open.length - 1))
        cornerWidthAp(cards[i].value!),
    ];
    final slack = _seatW - _cardW - need.fold<int>(0, (a, b) => a + b);
    if (slack < 0) return false;
    final extra = need.isEmpty ? 0 : slack ~/ need.length;
    final steps = <int>[
      for (final w in need) math.max(w, math.min(w + extra, kMiniStepMaxAp)),
    ];
    var left = (_seatW - _cardW - steps.fold<int>(0, (a, b) => a + b)) ~/ 2;
    for (var k = 0; k < open.length; k++) {
      slots[open[k]] = MiniSlot(left, SeatMetrics.openTopAp, _cardW, _cardH);
      if (k < steps.length) left += steps[k];
    }
    return true;
  }

  /// Fichas em até duas fileiras. Se não couberem, somem as mais antigas (nunca a revelada) e a
  /// etiqueta `+k` vem primeiro.
  static MiniHandPlan _placeChips(
    List<MiniCard> cards,
    List<int> open,
    List<MiniSlot?> slots,
  ) {
    final shown = List<int>.of(open);
    var hidden = 0;
    while (true) {
      final widths = <int>[
        if (hidden > 0) overflowWidthAp(hidden),
        for (final i in shown) chipWidthAp(cards[i].value!),
      ];
      final rows = <List<int>>[<int>[]];
      var used = 0;
      for (final w in widths) {
        final next = rows.last.isEmpty ? w : used + kChipGapAp + w;
        if (next > _seatW) {
          rows.add(<int>[w]);
          used = w;
        } else {
          rows.last.add(w);
          used = next;
        }
      }
      if (rows.length > 2) {
        final oldest = shown.indexWhere((i) => !cards[i].revealed);
        shown.removeAt(oldest);
        hidden++;
        continue;
      }
      final places = <MiniSlot>[];
      for (var r = 0; r < rows.length; r++) {
        final row = rows[r];
        final width =
            row.fold<int>(0, (a, b) => a + b) + kChipGapAp * (row.length - 1);
        var left = (_seatW - width) ~/ 2;
        final top = SeatMetrics.openTopAp +
            (rows.length == 1
                ? (_cardH - kChipHeightAp) ~/ 2
                : r * (kChipHeightAp + kChipGapAp));
        for (final w in row) {
          places.add(MiniSlot(left, top, w, kChipHeightAp, chip: true));
          left += w + kChipGapAp;
        }
      }
      final first = hidden > 0 ? 1 : 0;
      for (var k = 0; k < shown.length; k++) {
        slots[shown[k]] = places[first + k];
      }
      return MiniHandPlan(
        slots,
        overflow: hidden,
        overflowSlot: hidden > 0 ? places.first : null,
      );
    }
  }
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
    final plan = MiniHandPlan.of(<MiniCard>[
      for (final c in cards) (value: faceValue(c), revealed: _revealed(c)),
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
              child: slot.chip
                  ? _ValueChip(
                      value: faceValue(cards[i])!,
                      widthAp: slot.width,
                      brightness: dimmed ? 0.55 : 1,
                      bestHand: bestHand,
                    )
                  : ClipRect(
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
        if (plan.overflowSlot case final slot?)
          Positioned(
            key: const Key('opponent-overflow'),
            left: grid.toDp(slot.left),
            top: grid.toDp(slot.top),
            child: _SignedTile(
              sign: '+',
              digits: '${plan.overflow}',
              widthAp: slot.width,
              fill: LimiarColors.ink900,
              ink: LimiarColors.text100,
            ),
          ),
      ],
    );
  }

  static bool _revealed(CardDto c) => switch (c) {
        PublicCardDto(origin: CardOrigin.reveal) => true,
        OwnCardDto(origin: CardOrigin.reveal) => true,
        _ => false,
      };

  /// Valor só se o servidor mandou a face aberta (`faceUp`); fechada = verso.
  static int? faceValue(CardDto c) => switch (c) {
        PublicCardDto(:final value) => value,
        OwnCardDto(:final value, faceUp: true) => value,
        _ => null,
      };
}

/// Valor sem a carta: uma plaquinha de papel, para duas fichas vizinhas não se lerem como um
/// número só (`5` e `1` ≠ `51`). Tinta `cardInk`; o −1 em `jade700`, com o sinal.
class _ValueChip extends StatelessWidget {
  const _ValueChip({
    required this.value,
    required this.widthAp,
    required this.brightness,
    required this.bestHand,
  });

  final int value;
  final int widthAp;
  final double brightness;
  final bool bestHand;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return SizedBox(
      width: grid.toDp(widthAp),
      height: grid.toDp(kChipHeightAp),
      child: Stack(
        clipBehavior: Clip.none,
        children: <Widget>[
          _SignedTile(
            sign: value < 0 ? '−' : '',
            digits: '${value.abs()}',
            widthAp: widthAp,
            fill: dimColor(LimiarColors.paper100, brightness),
            ink: dimColor(
              value < 0 ? LimiarColors.jade700 : LimiarColors.cardInk,
              brightness,
            ),
          ),
          if (bestHand)
            Positioned(
              left: -grid.ap,
              top: -grid.ap,
              right: -grid.ap,
              bottom: -grid.ap,
              child: CustomPaint(
                painter: CardOutlinePainter(
                  color: LimiarColors.gold500,
                  apDp: grid.ap,
                ),
              ),
            ),
        ],
      ),
    );
  }
}

/// Plaquinha com um sinal estreito opcional (`−` ou `+`, desenhado) e os dígitos.
class _SignedTile extends StatelessWidget {
  const _SignedTile({
    required this.sign,
    required this.digits,
    required this.widthAp,
    required this.fill,
    required this.ink,
  });

  final String sign;
  final String digits;
  final int widthAp;
  final Color fill;
  final Color ink;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    Widget bar(int left, int top, int width, int height) => Positioned(
          left: grid.toDp(left),
          top: grid.toDp(top),
          width: grid.toDp(width),
          height: grid.toDp(height),
          child: ColoredBox(color: ink),
        );
    // o meio do glifo de 7 ap, depois de 1 ap de margem
    const middle = 4;
    // o "+" tem 1 ap de vão antes dos dígitos; no "−1" a coluna vazia do glifo faz o vão
    final digitsLeft = switch (sign) {
      '+' => kChipSignAp + 2,
      '−' => kChipSignAp + 1,
      _ => 1,
    };
    return SizedBox(
      width: grid.toDp(widthAp),
      height: grid.toDp(kChipHeightAp),
      child: ColoredBox(
        color: fill,
        child: Stack(
          children: <Widget>[
            if (sign.isNotEmpty) bar(1, middle, kChipSignAp, 1),
            if (sign == '+') bar(2, middle - 1, 1, 3),
            Positioned(
              left: grid.toDp(digitsLeft),
              top: grid.toDp(1),
              child: PixelDigits(digits, color: ink),
            ),
          ],
        ),
      ),
    );
  }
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
