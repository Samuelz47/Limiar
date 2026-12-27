/// Assento de oponente no arco do topo (`docs/05` §4): avatar com anel do timer, cartinhas,
/// nome e stack. Só exibe o que o servidor mandou no [SeatDto] (`AGENTS.md` §4, regra 1; MOB-07).
library;

import 'dart:async';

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
import '../fx/pop_digits.dart';
import '../fx/seat_prizes.dart';
import '../fx/table_fx.dart';
import '../state/table_store.dart';
import '../widgets/card_sprite.dart'
    show CardBackFallback, CardSize, CardSprites, dimColor;
import '../widgets/settings_sheet.dart' show IconSprite;
import 'avatar_sprite.dart';
import 'seat_cards_panel.dart' show openSeatCardsProvider;
import 'seat_name.dart';
import 'seat_tags.dart';
import 'table_clock.dart';
import 'table_geometry.dart';
import 'timer_ring.dart';

/// Medidas do assento em ap (a altura total soma a linha do nome, que cresce com a escala de
/// texto: ver [OpponentSeat.heightDp]).
abstract final class SeatMetrics {
  /// Avatar (32) + anel (1 de cada lado).
  static const int ringAp = kAvatarAp + 2;

  /// Faixa das cartinhas (`docs/05` §4.4): até duas fileiras de 9 ap + 1 ap de sombra. A de cima
  /// só encosta na borda do avatar; uma fileira sozinha fica centrada, abaixo dele.
  static const int cardsTopAp = 32;
  static const int cardsHeightAp = 2 * kSeatCardRowAp;
  static const int nameTopAp = cardsTopAp + cardsHeightAp;

  /// Quanto o nome passa do assento de cada lado: a coluna do arco tem 36 ap, e sobra 1 ap de
  /// vão entre dois nomes.
  static const double nameBleedAp = 0.5;

  /// Dígitos do stack, em escala 1 (`docs/05` §2.3, D-249): 5 assentos em 180 ap deixam 34 ap
  /// por coluna, e um stack de 3 dígitos em escala 2 já ocupa 34 ap (os vizinhos encostam).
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
    required this.deadline,
    required this.clock,
    required this.flipDelay,
    required this.bestHand,
    required this.prizes,
    required this.onOpenCards,
  });

  final SeatDto dto;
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
              child: SeatCards(
                backSku: dto.cardBackSku ?? CardSprites.defaultBack,
                cards: dto.cards ?? const <CardDto>[],
                dimmed: _out,
                flipDelay: flipDelay,
                bestHand: bestHand,
              ),
            ),
            // o nome usa a coluna inteira do arco (36 ap), 1 ap além do assento de cada lado
            Positioned(
              left: -grid.toDp(SeatMetrics.nameBleedAp),
              right: -grid.toDp(SeatMetrics.nameBleedAp),
              top: grid.toDp(SeatMetrics.nameTopAp),
              height: nameH,
              child: _SeatName(seat: dto.seat, name: name),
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
              top:
                  grid.toDp(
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
                left: grid.toDp(
                  TableGeometry.seatWidthAp - SeatMetrics.crownAp + 2,
                ),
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
    return ConstrainedBox(
      constraints: BoxConstraints(
        maxWidth: grid.toDp(TableGeometry.seatWidthAp),
      ),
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

/// Nome do oponente em uma linha, sem reticências no fim (P-544): [seatNameLabel] encurta, e o
/// `FittedBox` reduz o que ainda sobrar (nomes abreviados com texto ampliado).
class _SeatName extends StatelessWidget {
  const _SeatName({required this.seat, required this.name});

  final int seat;
  final String name;

  @override
  Widget build(BuildContext context) {
    final style = LimiarText.caption.copyWith(color: LimiarColors.text100);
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

/// Onde cada carta vai (`docs/05` §4.4), sempre no mesmo estilo: a revelada, as outras duas
/// iniciais (o verso enquanto fechadas) e as compradas. Uma fileira se couber; senão as compradas
/// descem; senão tudo corre em duas fileiras, com os versos encaixados, e as compradas mais antigas
/// viram `+k`. Nada cobre um valor. Pura: o teste confere sem montar widget.
class SeatCardsPlan {
  const SeatCardsPlan(this.slots, {this.overflow = 0, this.overflowSlot});

  factory SeatCardsPlan.of(List<SeatCard> cards) {
    final order = seatCardOrder(cards);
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
                SeatCardTile(
                  value: SeatCards.faceValue(_shown[i]),
                  backSku: widget.backSku,
                  brightness: brightness,
                  bestHand: widget.bestHand,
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
  });

  final int? value;
  final String backSku;
  final double brightness;

  /// Melhor mão do showdown: contorno `gold500`.
  final bool bestHand;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final v = value;
    final width = seatCardWidthAp(v);
    Color dim(Color c) => dimColor(c, brightness);
    Widget box(int left, int top, int w, int h, Color color) => Positioned(
      left: grid.toDp(left),
      top: grid.toDp(top),
      width: grid.toDp(w),
      height: grid.toDp(h),
      child: ColoredBox(color: color),
    );
    // o meio do glifo de 7 ap, depois de 1 ap de margem
    const middle = 4;
    const h = kSeatCardHeightAp;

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
        box(1, 0, width - 2, h, paper),
        box(0, 1, width, h - 2, paper),
        if (v < 0) box(2, middle + 1, kSeatSignAp, 1, shade),
        if (v < 0) box(1, middle, kSeatSignAp, 1, ink),
        Positioned(
          left: grid.toDp(v < 0 ? kSeatSignAp + 1 : 1),
          top: grid.toDp(1),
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
