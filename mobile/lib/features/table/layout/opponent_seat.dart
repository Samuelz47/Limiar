/// Assento de oponente em volta da mesa (`docs/05` §4): avatar com anel do timer, nome, stack e
/// cartas. Só exibe o que o servidor mandou no [SeatDto] (`AGENTS.md` §4, regra 1; MOB-07).
library;

import 'dart:async';
import 'dart:math' as math;

import 'package:flutter/foundation.dart' show setEquals;
import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/motion.dart';
import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../../core/time/server_clock.dart';
import '../fx/card_choreography.dart';
import '../fx/draw_flight.dart';
import '../fx/pop_digits.dart';
import '../fx/seat_prizes.dart';
import '../fx/table_fx.dart';
import '../state/table_store.dart';
import '../widgets/card_sprite.dart'
    show CardBackFallback, CardSize, CardSprites, dimColor;
import '../widgets/clareira.dart';
import 'avatar_sprite.dart';
import 'seat_cards_panel.dart' show openSeatCardsProvider;
import 'seat_name.dart';
import 'seat_tags.dart';
import 'table_clock.dart';
import 'table_geometry.dart';
import 'timer_ring.dart';

/// Medidas do assento em ap: avatar com anel à esquerda, nome e stack à direita, as cartas embaixo
/// e a última linha com o estado e a aposta (ou o prêmio).
abstract final class SeatMetrics {
  static const int avatarAp = 18;

  /// Avatar + anel (1 de cada lado).
  static const int ringAp = avatarAp + 2;

  /// Início da coluna do nome e do stack.
  static const int textLeftAp = ringAp + 1;

  /// Dígitos do stack, em escala 1 (`docs/05` §2.3, D-249).
  static const int stackScale = 1;
  static const int stackHeightAp = 8;

  /// Faixa das cartas (`docs/05` §4.4): uma fileira grande ou até duas de cartinhas.
  static const int cardsGapAp = 1;
  static const int cardsHeightAp = 2 * kSeatCardRowAp;

  /// Linha do estado e da aposta da rodada (ou do prêmio), abaixo das cartas.
  static const int tagHeightAp = kSeatTagHeightAp;
}

class OpponentSeat extends ConsumerWidget {
  const OpponentSeat({super.key, required this.seat});

  /// Assento do servidor (0..5).
  final int seat;

  /// Altura natural do assento em dp com a escala de texto atual.
  static double heightDp(BuildContext context) {
    final grid = PixelGrid.of(context);
    return _headHeightDp(context) +
        grid.toDp(
          SeatMetrics.cardsGapAp +
              SeatMetrics.cardsHeightAp +
              SeatMetrics.tagHeightAp,
        );
  }

  /// Bloco do avatar, nome e stack: cresce com a escala de texto.
  static double _headHeightDp(BuildContext context) {
    final grid = PixelGrid.of(context);
    return math.max(
      grid.toDp(SeatMetrics.ringAp),
      _nameHeightDp(context) + grid.toDp(1 + SeatMetrics.stackHeightAp),
    );
  }

  static final TextStyle _nameStyle = Clareira.text(12);

  static double _nameHeightDp(BuildContext context) =>
      MediaQuery.textScalerOf(context).scale(_nameStyle.fontSize!) *
      (_nameStyle.height ?? 1.2);

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final dto = ref.watch(seatProvider(seat));
    if (dto == null || dto.status == SeatStatus.empty) {
      return const SizedBox.shrink();
    }
    final turn = ref.watch(seatTurnProvider(seat));
    final clock = ref.watch(serverClockProvider);
    final stack = ref.watch(displayStackProvider(seat)) ?? 0;
    return _SeatView(
      key: ValueKey<String>('opponent-$seat'),
      dto: dto,
      displayStack: stack,
      deadline: turn?.deadline,
      clock: clock,
      flipDelay: ref.watch(flipDelayProvider(seat)),
      bestHand: ref.watch(isBestHandProvider(seat)),
      prizes: ref.watch(seatPrizesProvider(seat)),
      // Só com compradas resumidas em `+k` o assento vira botão (`docs/05` §4.4, D-252).
      onOpenCards: seatCardsOverflow(dto.cards ?? const <CardDto>[])
          ? () {
              FxScope.maybeOf(context)?.selection(); // `docs/05` §5.4
              ref.read(openSeatCardsProvider.notifier).open(seat);
            }
          : null,
    );
  }
}

class _SeatView extends StatelessWidget {
  const _SeatView({
    super.key,
    required this.dto,
    required this.displayStack,
    required this.deadline,
    required this.clock,
    required this.flipDelay,
    required this.bestHand,
    required this.prizes,
    required this.onOpenCards,
  });

  final SeatDto dto;
  final int displayStack;
  final int? deadline;
  final ServerClock clock;

  /// Escalonamento do flip da revelação e do showdown (`docs/05` §5.1).
  final Duration flipDelay;

  /// Melhor mão do showdown: contorno `gold500` nas cartinhas.
  final bool bestHand;

  /// Prêmios do assento no `PotsAwarded` (vazio = não ganhou): moldura, coroa e `+valor`.
  final SeatPrizes prizes;

  /// Abre o painel com todas as cartas; `null` = nada escondido, o assento não recebe toque.
  final VoidCallback? onOpenCards;

  bool get _out => seatCardsDimmed(dto.status);

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final width = grid.toDp(TableGeometry.seatWidthAp);
    final height = OpponentSeat.heightDp(context);
    final headH = OpponentSeat._headHeightDp(context);
    final name = dto.displayName ?? '';
    final stack = displayStack;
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
                child: ColoredBox(
                  color: const Color(0xFF142921),
                  child: AvatarSprite(
                    sku: dto.avatarSku,
                    sizeAp: SeatMetrics.avatarAp,
                    brightness: _out ? 0.55 : 1,
                  ),
                ),
              ),
            ),
            Positioned(
              left: grid.toDp(SeatMetrics.textLeftAp),
              // 1 ap além do assento, no vão entre as colunas
              right: -grid.toDp(1),
              top: 0,
              height: headH,
              child: Column(
                mainAxisAlignment: MainAxisAlignment.center,
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: <Widget>[
                  _SeatName(seat: dto.seat, name: name),
                  SizedBox(height: grid.toDp(1)),
                  _StackDigits(stack: stack),
                ],
              ),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: headH + grid.toDp(SeatMetrics.cardsGapAp),
              height: grid.toDp(SeatMetrics.cardsHeightAp),
              child: SeatCards(
                backSku: dto.cardBackSku ?? CardSprites.defaultBack,
                cards: dto.cards ?? const <CardDto>[],
                dimmed: _out,
                flipDelay: flipDelay,
                bestHand: bestHand,
              ),
            ),
            Positioned(
              left: 0,
              right: 0,
              bottom: 0,
              height: grid.toDp(SeatMetrics.tagHeightAp),
              child: _footer(grid, chip),
            ),
          ],
        ),
      ),
    );

    return Semantics(
      container: true,
      label:
          '$name, $stack fichas${chip == null ? '' : ', ${chip.text}'}'
          '${cardsLabel.isEmpty ? '' : ', $cardsLabel'}'
          '${prizes.isEmpty ? '' : ', ganhou ${prizes.amounts.join(' e ')}'}',
      excludeSemantics: true,
      button: onOpenCards != null,
      onTap: onOpenCards,
      onTapHint: onOpenCards == null ? null : 'ver todas as cartas',
      child: onOpenCards == null
          ? seatBody
          : GestureDetector(
              key: Key('opponent-tap-${dto.seat}'),
              behavior: HitTestBehavior.opaque,
              excludeFromSemantics: true,
              onTap: onOpenCards,
              child: seatBody,
            ),
    );
  }

  /// Estado (se houver) e, ao lado, o prêmio da mão ou a aposta da rodada, como o servidor mandou.
  Widget _footer(PixelGridData grid, _Chip? chip) {
    final bet = dto.roundContrib ?? 0;
    final tag = prizes.isNotEmpty
        ? PrizeTag(key: prizeTagKey(dto.seat), prizes: prizes)
        : bet > 0
        ? BetTag(key: betTagKey(dto.seat), amount: bet)
        : null;
    if (chip == null && tag == null) return const SizedBox.shrink();
    return Center(
      child: FittedBox(
        fit: BoxFit.scaleDown,
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            if (chip != null) _StatusChip(chip),
            if (chip != null && tag != null) SizedBox(width: grid.toDp(2)),
            ?tag,
          ],
        ),
      ),
    );
  }

  /// "N fechadas, M à mostra"; grupo vazio não é falado.
  static String _cardsLabel(List<CardDto> cards) {
    final open = cards.where((c) => SeatCards.faceValue(c) != null).length;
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
    SeatStatus.sittingOut => const _Chip('AUSENTE', PixelPanelStyle.disabled),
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
    // desistiu ou fora da mão: texto claro sobre grafite (o `text500` do botão desligado some
    // em cima do cenário)
    final off = chip.style == PixelPanelStyle.disabled;
    return ColoredBox(
      color: chip.style.fill,
      child: Padding(
        padding: EdgeInsets.symmetric(horizontal: grid.toDp(2)),
        child: Text(
          chip.text,
          maxLines: 1,
          style: LimiarText.label.copyWith(
            color: off ? LimiarColors.text300 : chip.style.onFill,
          ),
        ),
      ),
    );
  }
}

/// Nome do oponente em uma linha, sem reticências no fim (P-544): [seatNameLabel] encurta, e o
/// `FittedBox` reduz o que ainda sobrar (nomes abreviados com texto ampliado).
class _SeatName extends StatelessWidget {
  const _SeatName({required this.seat, required this.name});

  final int seat;
  final String name;

  @override
  Widget build(BuildContext context) {
    final style = OpponentSeat._nameStyle;
    final scaler = MediaQuery.textScalerOf(context);
    return LayoutBuilder(
      builder: (context, box) {
        bool fits(String text) {
          final painter = TextPainter(
            text: TextSpan(text: text, style: style),
            textDirection: TextDirection.ltr,
            textScaler: scaler,
            maxLines: 1,
          )..layout();
          final width = painter.width;
          painter.dispose();
          return width <= box.maxWidth;
        }

        return FittedBox(
          fit: BoxFit.scaleDown,
          alignment: Alignment.centerLeft,
          child: Text(
            seatNameLabel(name, fits),
            key: Key('opponent-name-$seat'),
            maxLines: 1,
            softWrap: false,
            style: style,
          ),
        );
      },
    );
  }
}

/// Ficha e stack em `PixelDigits` ([SeatMetrics.stackScale]).
class _StackDigits extends StatelessWidget {
  const _StackDigits({required this.stack});

  final int stack;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return SizedBox(
      height: grid.toDp(SeatMetrics.stackHeightAp),
      child: FittedBox(
        fit: BoxFit.scaleDown,
        alignment: Alignment.centerLeft,
        child: Row(
          mainAxisSize: MainAxisSize.min,
          children: <Widget>[
            const ClareiraIcon('ficha', sizeAp: 7),
            SizedBox(width: grid.toDp(1)),
            PopDigits(
              stack,
              scale: SeatMetrics.stackScale,
              color: Clareira.gold,
              shadowColor: LimiarColors.ink900,
            ),
          ],
        ),
      ),
    );
  }
}

/// Carta grande do assento, quando todas cabem numa fileira de até [kLargeSeatCards].
const int kLargeSeatCardWidthAp = 12;
const int kLargeSeatCardHeightAp = 17;
const int kLargeSeatCards = 4;

/// Cartinha do assento (`docs/05` §4.4): 9 ap de altura e 1 ap de sombra; 1 ap entre vizinhas.
const int kSeatCardHeightAp = 9;
const int kSeatCardRowAp = kSeatCardHeightAp + 1;
const int kSeatCardGapAp = 1;

/// Sinal estreito (3 ap): com o glifo de 5 ap, o "−1" ocuparia 13 ap.
const int kSeatSignAp = 3;

/// Largura da cartinha, aberta ou fechada: o glifo e 1 ap de cada lado; o −1 soma o sinal (a coluna vazia do glifo
/// `1` faz o vão).
int seatCardWidthAp(int? value) => switch (value) {
  != null && < 0 => kSeatSignAp + PixelGlyphs.glyphWidth + 1,
  _ => PixelGlyphs.glyphWidth + 2,
};

/// Quanto aparece de um verso encaixado no anterior, nas mãos que não cabem.
const int kTuckedBackAp = 3;

/// Largura da etiqueta `+k`: sinal, vão e dígitos (sem fundo, não precisa de margem).
int overflowWidthAp(int hidden) =>
    kSeatSignAp + 1 + PixelGlyphs.measure('$hidden');

/// O que o plano precisa saber de cada carta: o valor (`null` = fechada) e a origem.
typedef SeatCard = ({int? value, CardOrigin? origin});

/// Lugar de uma carta na faixa do assento, em ap.
@immutable
final class SeatCardSlot {
  const SeatCardSlot(this.left, this.top, this.width);

  final int left;
  final int top;
  final int width;
}

/// Ordem das cartas na tela (`docs/05` §4.4), como índices de [cards]: a revelada, as outras
/// iniciais e as compradas, na ordem do servidor dentro de cada grupo.
List<int> seatCardOrder(List<SeatCard> cards) {
  bool revealed(int i) => cards[i].origin == CardOrigin.reveal;
  bool bought(int i) => cards[i].origin == CardOrigin.hit;
  final all = <int>[for (var i = 0; i < cards.length; i++) i];
  return <int>[
    ...all.where(revealed),
    ...all.where((i) => !revealed(i) && !bought(i)),
    ...all.where(bought),
  ];
}

/// O assento não mostra todas as [cards] (há compradas em `+k`).
bool seatCardsOverflow(List<CardDto> cards) =>
    SeatCardsPlan.of(SeatCards.planInput(cards)).overflow > 0;

/// Cartas apagadas a 55%: quem está fora da mão (`docs/05` §4.4, "Desistiu").
bool seatCardsDimmed(SeatStatus status) =>
    status == SeatStatus.folded ||
    status == SeatStatus.sittingOut ||
    status == SeatStatus.waiting;

/// Onde cada carta vai (`docs/05` §4.4): a revelada, as outras duas iniciais (o verso enquanto
/// fechadas) e as compradas. Até [kLargeSeatCards], cartas grandes. Depois, uma fileira se couber; senão as compradas
/// descem; senão tudo corre em duas fileiras, com os versos encaixados, e as compradas mais antigas
/// viram `+k`. Nada cobre um valor. Pura: o teste confere sem montar widget.
class SeatCardsPlan {
  const SeatCardsPlan(
    this.slots, {
    this.overflow = 0,
    this.overflowSlot,
    this.large = false,
  });

  factory SeatCardsPlan.of(List<SeatCard> cards) {
    final order = seatCardOrder(cards);
    if (cards.length <= kLargeSeatCards) {
      const step = kLargeSeatCardWidthAp + kSeatCardGapAp;
      final left = (_seatW - step * cards.length + kSeatCardGapAp) ~/ 2;
      final slots = List<SeatCardSlot?>.filled(cards.length, null);
      for (var i = 0; i < order.length; i++) {
        slots[order[i]] = SeatCardSlot(
          left + step * i,
          1,
          kLargeSeatCardWidthAp,
        );
      }
      return SeatCardsPlan(slots, large: true);
    }
    bool bought(int i) => cards[i].origin == CardOrigin.hit;
    final initial = order.where((i) => !bought(i)).toList();
    final hits = order.where(bought).toList();
    int width(int i) => seatCardWidthAp(cards[i].value);

    final oneRow = <int>[...initial, ...hits];
    if (_rowWidth(oneRow.map(width)) <= _seatW) {
      return _place(cards.length, <List<int>>[oneRow], width);
    }
    if (_rowWidth(initial.map(width)) <= _seatW &&
        _rowWidth(hits.map(width)) <= _seatW) {
      return _place(cards.length, <List<int>>[initial, hits], width);
    }
    // falta espaço: o 2º e o 3º versos se encaixam no anterior (não têm valor a mostrar)
    final tucked = initial.where((i) => cards[i].value == null).skip(1).toSet();
    for (var hidden = 0; ; hidden++) {
      int w(int i) => i == _overflow
          ? overflowWidthAp(hidden)
          : tucked.contains(i)
          ? kTuckedBackAp - kSeatCardGapAp
          : width(i);
      final rows = _wrap(<int>[
        ...initial,
        if (hidden > 0) _overflow,
        ...hits.skip(hidden),
      ], w);
      if (rows.length <= 2) {
        return _place(cards.length, rows, w, overflow: hidden, tucked: tucked);
      }
    }
  }

  /// Um por carta, na ordem do snapshot; `null` = comprada resumida em `+k`.
  final List<SeatCardSlot?> slots;

  /// Quantas compradas ficaram fora (`+k`), e onde vai a etiqueta.
  final int overflow;
  final SeatCardSlot? overflowSlot;

  /// Cartas grandes ([kLargeSeatCardWidthAp] × [kLargeSeatCardHeightAp]).
  final bool large;

  /// Marca a etiqueta `+k` no meio dos índices das cartas.
  static const int _overflow = -1;

  static int get _seatW => TableGeometry.seatWidthAp;

  static int _rowWidth(Iterable<int> widths) => widths.isEmpty
      ? 0
      : widths.fold<int>(0, (a, w) => a + w + kSeatCardGapAp) - kSeatCardGapAp;

  static List<List<int>> _wrap(List<int> items, int Function(int) width) {
    final rows = <List<int>>[<int>[]];
    for (final item in items) {
      if (_rowWidth(<int>[...rows.last, item].map(width)) > _seatW) {
        rows.add(<int>[]);
      }
      rows.last.add(item);
    }
    return rows;
  }

  static SeatCardsPlan _place(
    int count,
    List<List<int>> rows,
    int Function(int) width, {
    int overflow = 0,
    Set<int> tucked = const <int>{},
  }) {
    final slots = List<SeatCardSlot?>.filled(count, null);
    SeatCardSlot? overflowSlot;
    for (var r = 0; r < rows.length; r++) {
      var left = (_seatW - _rowWidth(rows[r].map(width))) ~/ 2;
      final top = rows.length == 1 ? kSeatCardRowAp ~/ 2 : r * kSeatCardRowAp;
      for (final item in rows[r]) {
        final w = width(item);
        final slot = tucked.contains(item)
            ? SeatCardSlot(
                left + w - seatCardWidthAp(null),
                top,
                seatCardWidthAp(null),
              )
            : SeatCardSlot(left, top, w);
        if (item == _overflow) {
          overflowSlot = slot;
        } else {
          slots[item] = slot;
        }
        left += w + kSeatCardGapAp;
      }
    }
    return SeatCardsPlan(slots, overflow: overflow, overflowSlot: overflowSlot);
  }
}

/// Cartas do oponente: cartinhas com o número e, nas fechadas, o verso que o dono equipou.
///
/// Quando o servidor abre uma fechada (revelação e showdown), o verso se fecha, as posições
/// são refeitas no meio do giro e o número abre (`docs/05` §5.1), depois de [flipDelay].
class SeatCards extends StatefulWidget {
  const SeatCards({
    super.key,
    required this.cards,
    this.backSku = CardSprites.defaultBack,
    this.dimmed = false,
    this.flipDelay = Duration.zero,
    this.bestHand = false,
  });

  final List<CardDto> cards;

  /// Verso equipado pelo dono (`cardBackSku` do servidor).
  final String backSku;
  final bool dimmed;
  final Duration flipDelay;
  final bool bestHand;

  /// Valor só se o servidor mandou a face aberta (`faceUp`); `null` = fechada.
  static int? faceValue(CardDto c) => switch (c) {
    PublicCardDto(:final value) => value,
    OwnCardDto(:final value, faceUp: true) => value,
    _ => null,
  };

  /// O que o [SeatCardsPlan] precisa de cada carta.
  static List<SeatCard> planInput(List<CardDto> cards) => <SeatCard>[
    for (final c in cards) (value: faceValue(c), origin: _origin(c)),
  ];

  static CardOrigin? _origin(CardDto c) => switch (c) {
    PublicCardDto(:final origin) => origin,
    OwnCardDto(:final origin) => origin,
    _ => null,
  };

  @override
  State<SeatCards> createState() => SeatCardsState();
}

/// Estado do [SeatCards]. Público só para os testes lerem o que está desenhado.
class SeatCardsState extends State<SeatCards>
    with SingleTickerProviderStateMixin {
  /// `scaleX` das cartas em [_turning].
  late final AnimationController _turn = AnimationController(
    vsync: this,
    value: 1,
  );

  /// O que está desenhado; atrasa em relação a `widget.cards` enquanto o giro não troca o lado.
  late List<CardDto> _shown = widget.cards;
  Set<int> _turning = const <int>{};
  Timer? _delay;
  int _generation = 0;

  /// A partir deste índice, as cartas chegaram agora: voam do baralho.
  int _fresh = 1 << 30;

  /// Cartas ainda desenhadas como fechadas.
  @visibleForTesting
  int get debugClosed =>
      _shown.where((c) => SeatCards.faceValue(c) == null).length;

  @visibleForTesting
  bool get debugTurning => _turn.value != 1;

  @override
  void didUpdateWidget(SeatCards oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (identical(oldWidget.cards, widget.cards)) return;
    if (widget.cards.length > oldWidget.cards.length) {
      _fresh = oldWidget.cards.length;
    }
    final opened = <int>{
      if (widget.cards.length >= _shown.length)
        for (var i = 0; i < _shown.length; i++)
          if (SeatCards.faceValue(_shown[i]) == null &&
              SeatCards.faceValue(widget.cards[i]) != null)
            i,
    };
    // o mesmo giro continua: um snapshot novo não o recomeça
    if (opened.isNotEmpty && setEquals(opened, _turning)) return;
    // já trocou de lado e falta só abrir: atualiza sem cortar o fim do giro
    if (opened.isEmpty &&
        widget.cards.length >= _shown.length &&
        _turning.every((i) => SeatCards.faceValue(_shown[i]) != null)) {
      _shown = widget.cards;
      return;
    }
    _generation++;
    _delay?.cancel();
    _turn.value = 1;
    _turning = opened;
    if (opened.isEmpty) {
      _shown = widget.cards;
      return;
    }
    final generation = _generation;
    if (widget.flipDelay > Duration.zero && !_reduceMotion) {
      _delay = Timer(widget.flipDelay, () => unawaited(_open(generation)));
    } else {
      unawaited(_open(generation));
    }
  }

  @override
  void dispose() {
    _delay?.cancel();
    _turn.dispose();
    super.dispose();
  }

  bool get _reduceMotion =>
      MediaQuery.maybeDisableAnimationsOf(context) ?? false;

  Future<void> _open(int generation) async {
    if (!mounted || generation != _generation) return;
    final half = _reduceMotion
        ? CardMotion.reducedTransition ~/ 2
        : CardMotion.flipHalf;
    try {
      await _turn
          .animateTo(0, duration: half, curve: CardMotion.flipInCurve)
          .orCancel;
      if (!mounted || generation != _generation) return;
      setState(() => _shown = widget.cards);
      await _turn
          .animateTo(1, duration: half, curve: CardMotion.flipOutCurve)
          .orCancel;
      if (mounted && generation == _generation) _turning = const <int>{};
    } on TickerCanceled {
      // outra mudança (ou o dispose) interrompeu este giro
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_shown.isEmpty) return const SizedBox.shrink();
    final grid = PixelGrid.of(context);
    final brightness = widget.dimmed ? 0.55 : 1.0;
    final plan = SeatCardsPlan.of(SeatCards.planInput(_shown));
    return Stack(
      clipBehavior: Clip.none,
      children: <Widget>[
        for (var i = 0; i < _shown.length; i++)
          if (plan.slots[i] case final slot?)
            Positioned(
              key: ValueKey<int>(i),
              left: grid.toDp(slot.left),
              top: grid.toDp(slot.top),
              child: _turned(
                i,
                DrawFlight(
                  animate: i >= _fresh,
                  delay: i >= _fresh ? dealDelay(i - _fresh) : Duration.zero,
                  child: Transform.rotate(
                    angle: plan.large ? _lean(slot, plan) : 0,
                    child: SeatCardTile(
                      value: SeatCards.faceValue(_shown[i]),
                      backSku: widget.backSku,
                      brightness: brightness,
                      bestHand: widget.bestHand,
                      large: plan.large,
                    ),
                  ),
                ),
              ),
            ),
        if (plan.overflowSlot case final slot?)
          Positioned(
            key: const Key('opponent-overflow'),
            left: grid.toDp(slot.left),
            top: grid.toDp(slot.top),
            child: _Overflow(
              hidden: plan.overflow,
              color: dimColor(LimiarColors.text300, brightness),
            ),
          ),
      ],
    );
  }

  /// A primeira e a última carta da fileira grande abrem em leque.
  static double _lean(SeatCardSlot slot, SeatCardsPlan plan) {
    final lefts = plan.slots.map((s) => s!.left);
    if (lefts.length < 2) return 0;
    if (slot.left == lefts.reduce(math.min)) return -0.1;
    if (slot.left == lefts.reduce(math.max)) return 0.1;
    return 0;
  }

  Widget _turned(int i, Widget tile) => _turning.contains(i)
      ? AnimatedBuilder(
          animation: _turn,
          child: tile,
          builder: (context, child) => Transform(
            alignment: Alignment.center,
            transform: Matrix4.diagonal3Values(_turn.value, 1, 1),
            child: child,
          ),
        )
      : tile;
}

/// Uma carta do assento: papel com os cantos cortados, sombra no feltro e o número com sombra
/// (`cardInk`; o −1 em `jade700`, com o sinal). [value] `null` = fechada: o verso [backSku].
class SeatCardTile extends StatelessWidget {
  const SeatCardTile({
    super.key,
    required this.value,
    this.backSku = CardSprites.defaultBack,
    this.brightness = 1,
    this.bestHand = false,
    this.large = false,
  });

  final int? value;
  final String backSku;
  final double brightness;

  /// 12 × 17 ap com borda, em vez da cartinha de 9 ap.
  final bool large;

  /// Melhor mão do showdown: contorno `gold500`.
  final bool bestHand;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final v = value;
    final width = large ? kLargeSeatCardWidthAp : seatCardWidthAp(v);
    Color dim(Color c) => dimColor(c, brightness);
    Widget box(int left, int top, int w, int h, Color color) => Positioned(
      left: grid.toDp(left),
      top: grid.toDp(top),
      width: grid.toDp(w),
      height: grid.toDp(h),
      child: ColoredBox(color: color),
    );
    final h = large ? kLargeSeatCardHeightAp : kSeatCardHeightAp;
    // o valor fica no meio da carta (na cartinha, a 1 ap da borda)
    final glyphTop = (h - PixelGlyphs.glyphHeight) ~/ 2;
    final glyphLeft = large
        ? (width -
                  PixelGlyphs.glyphWidth -
                  (v != null && v < 0 ? kSeatSignAp : 0)) ~/
              2
        : 1;
    final middle = glyphTop + 3;

    final shadow = <Widget>[
      if (bestHand)
        box(-1, -1, width + 2, h + 2, LimiarColors.gold500)
      else ...<Widget>[
        box(1, 1, width, h - 1, LimiarColors.ink900),
        box(1, h, width - 1, 1, LimiarColors.ink900),
      ],
    ];
    final List<Widget> parts;
    if (v == null) {
      parts = <Widget>[...shadow, Positioned.fill(child: _back())];
    } else {
      final paper = dim(LimiarColors.paper100);
      final shade = dim(LimiarColors.paper300);
      final ink = dim(v < 0 ? LimiarColors.jade700 : LimiarColors.cardInk);
      parts = <Widget>[
        ...shadow,
        if (large) ...<Widget>[
          box(0, 0, width, h, dim(Clareira.cardEdge)),
          box(1, 1, width - 2, h - 2, dim(Clareira.cardPaper)),
        ] else ...<Widget>[
          box(1, 0, width - 2, h, paper),
          box(0, 1, width, h - 2, paper),
        ],
        if (v < 0) box(glyphLeft + 1, middle + 1, kSeatSignAp, 1, shade),
        if (v < 0) box(glyphLeft, middle, kSeatSignAp, 1, ink),
        Positioned(
          left: grid.toDp(glyphLeft + (v < 0 ? kSeatSignAp : 0)),
          top: grid.toDp(glyphTop),
          child: PixelDigits('${v.abs()}', color: ink, shadowColor: shade),
        ),
      ];
    }
    return SizedBox(
      width: grid.toDp(width),
      height: grid.toDp(h),
      child: Stack(clipBehavior: Clip.none, children: parts),
    );
  }

  /// O sprite mini reduzido à metade. `medium`: com `none`, a redução perderia linhas do desenho e
  /// o verso não se reconheceria (exceção de `docs/05` §2.4).
  Widget _back() {
    Widget fallback() => FittedBox(
      fit: BoxFit.fill,
      child: CardBackFallback(size: CardSize.mini, brightness: brightness),
    );
    if (!CardSprites.shippedBacks.contains(backSku)) return fallback();
    return Image.asset(
      CardSprites.backAsset(backSku, CardSize.mini),
      fit: BoxFit.fill,
      filterQuality: FilterQuality.medium,
      gaplessPlayback: true,
      excludeFromSemantics: true,
      color: brightness < 1
          ? dimColor(const Color(0xFFFFFFFF), brightness)
          : null,
      colorBlendMode: BlendMode.modulate,
      errorBuilder: (context, error, stack) => fallback(),
    );
  }
}

/// Etiqueta `+k` das compradas resumidas, sem fundo (não é uma carta).
class _Overflow extends StatelessWidget {
  const _Overflow({required this.hidden, required this.color});

  final int hidden;
  final Color color;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    Widget bar(int left, int top, int width, int height) => Positioned(
      left: grid.toDp(left),
      top: grid.toDp(top),
      width: grid.toDp(width),
      height: grid.toDp(height),
      child: ColoredBox(color: color),
    );
    return SizedBox(
      width: grid.toDp(overflowWidthAp(hidden)),
      height: grid.toDp(kSeatCardHeightAp),
      child: Stack(
        children: <Widget>[
          bar(0, 4, kSeatSignAp, 1),
          bar(1, 3, 1, 3),
          Positioned(
            left: grid.toDp(kSeatSignAp + 1),
            top: grid.toDp(1),
            child: PixelDigits('$hidden', color: color),
          ),
        ],
      ),
    );
  }
}
