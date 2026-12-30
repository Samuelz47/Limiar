/// Sheets da mesa (`docs/05` §4.1): o de aposta (valor, `PixelSlider`, atalhos, `CONFIRMAR`) e o
/// de recompra (`RECOMPRAR` / `SAIR`). Sobem acima da barra de ações; arrastar para baixo fecha o
/// de aposta.
///
/// Todo número vem do servidor: o intervalo do slider é `minBet`/`minRaiseTo` até `maxRaiseTo`
/// do `legal`; o all-in, `allInAmount`; `½ POTE` e `POTE`, `halfPotTo`/`potTo`. O cliente não
/// calcula pote nem valor de atalho (ver [BetSheet.halfPotTo]). O slider dá `selectionClick` a cada
/// 10% do range (M3-T10).
library;

import 'dart:math' as math;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../../core/pixel/pixel_slider.dart';
import '../fx/table_fx.dart';
import '../layout/table_clock.dart';
import '../layout/timer_ring.dart';
import '../layout/turn_strip.dart';
import '../state/table_store.dart';
import 'action_bar.dart';
import 'action_bar_controller.dart';
import '../../lobby/clareira.dart' show DigitText;
import 'clareira.dart';

/// Chaves dos sheets, para os testes.
abstract final class SheetKeys {
  static const Key bet = Key('bet-sheet');
  static const Key rebuy = Key('rebuy-sheet');
  static const Key value = Key('sheet-value');
  static const Key slider = Key('sheet-slider');
  static const Key halfPot = Key('sheet-half-pot');
  static const Key fullPot = Key('sheet-full-pot');
  static const Key allIn = Key('sheet-all-in');
  static const Key confirm = Key('sheet-confirm');
  static const Key rebuyConfirm = Key('sheet-rebuy');
  static const Key rebuyLeave = Key('sheet-rebuy-leave');
  static const Key rebuyBalance = Key('sheet-rebuy-balance');
  static const Key scrim = Key('sheet-scrim');
  static const Key close = Key('sheet-close');
  static const Key minus = Key('sheet-minus');
  static const Key plus = Key('sheet-plus');
}

/// Arrastar o sheet para baixo por esta distância (dp) fecha.
const double kSheetDismissDragDp = 40;

/// O sheet de aposta na tela, ou `null`. Só existe se você o abriu e o turno e o `legal` do
/// servidor ainda valem; com oferta de recompra, quem aparece é o de recompra.
final betSheetProvider = Provider<({int turnId, BettingLegalDto legal})?>((
  ref,
) {
  if (ref.watch(rebuyOfferProvider) != null) return null;
  final turn = ref.watch(turnProvider);
  final you = ref.watch(yourSeatProvider);
  final legal = ref.watch(yourLegalProvider);
  final handId = ref.watch(tableStoreProvider.select((s) => s?.handId));
  final opened = ref.watch(actionControllerProvider.select((u) => u.sheetTurn));
  if (turn == null ||
      turn.seat != you ||
      handId == null ||
      opened != (handId: handId, turnId: turn.turnId) ||
      legal is! BettingLegalDto ||
      !canOpenBetSheet(legal)) {
    return null;
  }
  return (turnId: turn.turnId, legal: legal);
});

/// Camada de sheets da mesa: recompra (se o servidor ofereceu) ou aposta (se você abriu e o
/// turno e o `legal` ainda valem). Fora disso não desenha nada.
class TableSheets extends ConsumerWidget {
  const TableSheets({super.key, this.onLeave});

  final VoidCallback? onLeave;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final offer = ref.watch(rebuyOfferProvider);
    final ctl = ref.read(actionControllerProvider.notifier);
    final ui = ref.watch(actionControllerProvider);
    if (offer != null) {
      return _Anchored(
        onScrimTap: null,
        child: RebuySheet(
          key: SheetKeys.rebuy,
          offer: offer,
          sending: ui.sending == ActionKeys.rebuy,
          header: _OfferHeader(offer: offer),
          onRebuy: ctl.rebuy,
          onLeave: onLeave,
        ),
      );
    }
    final open = ref.watch(betSheetProvider);
    if (open == null) return const SizedBox.shrink();
    return _Anchored(
      onScrimTap: ctl.closeBetSheet,
      child: BetSheet(
        key: ValueKey<int>(open.turnId),
        legal: open.legal,
        halfPotTo: open.legal.halfPotTo,
        potTo: open.legal.potTo,
        sending: ui.sending == ActionKeys.bet,
        header: SizedBox(
          height: turnStripHeightDp(context),
          child: const TurnStrip(),
        ),
        pot: _potShown(ref),
        step: ref.watch(tableStoreProvider.select((s) => s?.view.ante ?? 1)),
        onClose: ctl.closeBetSheet,
        onConfirm: (action, amount) =>
            ctl.placeBet(ActionKeys.bet, action, amount: amount),
      ),
    );
  }
}

/// O pote como a mesa mostra, ou `null` com potes paralelos (o cliente não os soma).
int? _potShown(WidgetRef ref) {
  final live = ref.watch(potTotalProvider);
  final pots = ref.watch(potsProvider);
  return live ?? (pots.length == 1 ? pots.first.amount : null);
}

/// `selectionClick` a cada 10% do range do slider (`docs/05` §5.4): dispara quando o valor
/// cruza uma fronteira de décimo.
void sliderStepHaptic(
  BuildContext context,
  int from,
  int to,
  int min,
  int max,
) {
  final span = max - min;
  if (span <= 0) return;
  int tenth(int v) => ((v - min).clamp(0, span) * 10) ~/ span;
  if (tenth(from) != tenth(to)) FxScope.maybeOf(context)?.selection();
}

/// O maior valor que o sheet de recompra oferece: o teto da sala ou a carteira, o que for menor. Os
/// dois vêm do servidor, que confere o saldo de novo no `Rebuy`.
int _rebuyMax(RebuyOfferPayload offer) =>
    math.min(offer.max, offer.walletBalance);

/// Cabeçalho do sheet de recompra: segundos até o prazo (relógio do servidor), o título e o saldo da
/// carteira.
class _OfferHeader extends ConsumerWidget {
  const _OfferHeader({required this.offer});

  final RebuyOfferPayload offer;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final clock = ref.watch(serverClockProvider);
    final balance = 'Saldo: ${formatChips(offer.walletBalance)}';
    return Row(
      children: <Widget>[
        Countdown(
          clock: clock,
          deadline: offer.deadline,
          builder: (context, fraction, seconds) => PixelDigits.chips(
            seconds,
            key: const Key('rebuy-seconds'),
            scale: 2,
            color: ringDigitsColorForSeconds(seconds),
          ),
        ),
        SizedBox(width: PixelGrid.of(context).toDp(Spacing.s2)),
        Expanded(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: <Widget>[
              Text(
                'VOCÊ FICOU SEM FICHAS',
                maxLines: 2,
                overflow: TextOverflow.ellipsis,
                style: LimiarText.label.copyWith(color: LimiarColors.text100),
              ),
              DigitText(
                _rebuyMax(offer) >= offer.min
                    ? balance
                    : '$balance. A recompra mínima é ${formatChips(offer.min)}.',
                key: SheetKeys.rebuyBalance,
                style: LimiarText.caption,
                align: TextAlign.left,
              ),
            ],
          ),
        ),
      ],
    );
  }
}

/// Ancora o sheet no pé da tela, sobre um véu que fecha ao toque (quando [onScrimTap] existe).
class _Anchored extends StatelessWidget {
  const _Anchored({required this.child, required this.onScrimTap});

  final Widget child;
  final VoidCallback? onScrimTap;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final inset = grid.toDp(Spacing.s2);
    return Stack(
      children: <Widget>[
        Positioned.fill(
          child: GestureDetector(
            key: SheetKeys.scrim,
            behavior: HitTestBehavior.opaque,
            onTap: onScrimTap,
            child: const ColoredBox(color: Color(0x99000000)),
          ),
        ),
        Positioned(
          left: inset,
          right: inset,
          bottom: MediaQuery.paddingOf(context).bottom + inset,
          child: SheetRise(child: child),
        ),
      ],
    );
  }
}

/// Moldura comum: painel `sheet`, cabeçalho, valor grande, slider e botões.
class _SheetFrame extends StatelessWidget {
  const _SheetFrame({
    super.key,
    required this.header,
    required this.value,
    required this.valueLabel,
    required this.slider,
    required this.shortcuts,
    required this.actions,
    this.range,
    this.onStep,
  });

  /// Mínimo e máximo, sob o slider.
  final (int, int)? range;

  /// `−` e `+` ao lado do valor (−1 ou 1); `null` = sem botões.
  final ValueChanged<int>? Function(int direction)? onStep;

  final Widget? header;
  final int value;
  final String valueLabel;
  final Widget slider;
  final Widget? shortcuts;
  final Widget actions;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final gap = SizedBox(height: grid.toDp(Spacing.s2));
    final range = this.range;
    final onStep = this.onStep;
    Widget step(Key key, String label, int direction) {
      final act = onStep!(direction);
      return SizedBox(
        width: kMinTouchTargetDp,
        height: kMinTouchTargetDp,
        child: Semantics(
          label: direction < 0 ? 'Diminuir' : 'Aumentar',
          child: ActionButton(
            key: key,
            label: label,
            framed: false,
            onTap: act == null ? null : () => act(direction),
          ),
        ),
      );
    }

    return ClareiraPanel(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: <Widget>[
          if (header != null) ...<Widget>[header!, gap],
          Row(
            mainAxisAlignment: onStep == null
                ? MainAxisAlignment.center
                : MainAxisAlignment.spaceBetween,
            children: <Widget>[
              if (onStep != null) step(SheetKeys.minus, '−', -1),
              Semantics(
                label: '$valueLabel ${formatChips(value)}',
                child: ExcludeSemantics(
                  child: PixelDigits.chips(
                    value,
                    key: SheetKeys.value,
                    scale: 3,
                    color: Clareira.gold,
                    shadowColor: LimiarColors.ink900,
                  ),
                ),
              ),
              if (onStep != null) step(SheetKeys.plus, '+', 1),
            ],
          ),
          slider,
          if (range != null)
            ExcludeSemantics(
              child: Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: <Widget>[
                  for (final v in <int>[range.$1, range.$2])
                    PixelDigits.chips(v, color: const Color(0xFFC2D1AB)),
                ],
              ),
            ),
          gap,
          if (shortcuts != null) ...<Widget>[shortcuts!, gap],
          actions,
        ],
      ),
    );
  }
}

/// Sheet de aposta (`bet`/`raise`/`allIn`). O botão que o abriu só existe se o `legal` do
/// servidor permite (`canOpenBetSheet`).
class BetSheet extends StatefulWidget {
  const BetSheet({
    super.key,
    required this.legal,
    required this.onConfirm,
    required this.onClose,
    this.sending = false,
    this.header,
    this.halfPotTo,
    this.potTo,
    this.pot,
    this.step = 1,
  });

  /// Pote mostrado no alto (`null` = não mostra).
  final int? pot;

  /// Passo dos botões `−` e `+` (o ante da mesa), sempre dentro da faixa do servidor.
  final int step;

  final BettingLegalDto legal;

  /// `bet`/`raise` com o total escolhido, ou `allIn` sem valor.
  final void Function(BetAction action, int? amount) onConfirm;
  final VoidCallback onClose;

  /// `PlaceBet` em andamento: `CONFIRMAR` fica apertado e desligado.
  final bool sending;
  final Widget? header;

  /// `Legal.halfPotTo`/`potTo` (docs/03 §3.5): o `amount` a mandar em `bet`/`raise`. O cliente não
  /// calcula pote (`AGENTS.md` §4, regra 1): `null` (ou servidor antigo) = atalho desabilitado.
  final int? halfPotTo;
  final int? potTo;

  @override
  State<BetSheet> createState() => _BetSheetState();
}

class _BetSheetState extends State<BetSheet> {
  late int _value;
  bool _allIn = false;
  double _drag = 0;

  BettingLegalDto get _legal => widget.legal;
  int? get _min => _legal.minBet ?? _legal.minRaiseTo;
  int? get _max => _legal.maxRaiseTo;
  BetAction? get _action => _legal.minBet != null
      ? BetAction.bet
      : (_legal.minRaiseTo != null ? BetAction.raise : null);
  bool get _hasRange => _min != null && _max != null && _max! >= _min!;
  bool get _sliderOn => _hasRange && _max! > _min!;

  @override
  void initState() {
    super.initState();
    if (_hasRange) {
      _value = _min!;
    } else {
      // só resta o all-in: mostra o que o servidor diz que sai do stack
      _allIn = true;
      _value = _legal.allInAmount ?? 0;
    }
  }

  bool _inRange(int? v) => v != null && _hasRange && v >= _min! && v <= _max!;

  void _pick(int v) => setState(() {
    _value = v;
    _allIn = false;
  });

  ValueChanged<int>? _stepper(int direction) {
    if (!_sliderOn) return null;
    final next = (_value + direction * widget.step).clamp(_min!, _max!);
    return next == _value ? null : (_) => _pick(next);
  }

  void _pickAllIn() => setState(() {
    _allIn = true;
    if (_hasRange) _value = _max!;
  });

  void _confirm() {
    if (widget.sending) return;
    if (_allIn) {
      widget.onConfirm(BetAction.allIn, null);
    } else if (_action != null && _hasRange) {
      widget.onConfirm(_action!, _value);
    }
  }

  bool get _canConfirm =>
      !widget.sending && (_allIn || (_action != null && _hasRange));

  Widget _header(PixelGridData grid) {
    final info = <String>[
      if (widget.pot case final p?) 'Pote ${formatChips(p)}',
      if (_legal.allInAmount case final a?) 'Disponível ${formatChips(a)}',
    ].join(' · ');
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: <Widget>[
        SizedBox(
          height: kMinTouchTargetDp,
          child: Stack(
            alignment: Alignment.center,
            children: <Widget>[
              Padding(
                padding: const EdgeInsets.symmetric(
                  horizontal: kMinTouchTargetDp,
                ),
                child: FittedBox(
                  fit: BoxFit.scaleDown,
                  child: Column(
                    children: <Widget>[
                      Text(
                        _action == BetAction.raise ? 'Aumentar' : 'Apostar',
                        style: Clareira.text(
                          23,
                          weight: 600,
                          color: Clareira.gold,
                        ),
                      ),
                      if (info.isNotEmpty)
                        Text(
                          info,
                          style: LimiarText.digitsIn(
                            Clareira.text(
                              14,
                              color: const Color(0xFFCCDDBF),
                              onScene: false,
                            ),
                          ),
                        ),
                    ],
                  ),
                ),
              ),
              Align(
                alignment: Alignment.centerRight,
                child: Semantics(
                  button: true,
                  label: 'Fechar',
                  excludeSemantics: true,
                  child: GestureDetector(
                    key: SheetKeys.close,
                    behavior: HitTestBehavior.opaque,
                    onTap: widget.onClose,
                    child: const SizedBox(
                      width: kMinTouchTargetDp,
                      height: kMinTouchTargetDp,
                      child: Center(child: ClareiraIcon('fechar', sizeAp: 9)),
                    ),
                  ),
                ),
              ),
            ],
          ),
        ),
        ?widget.header,
      ],
    );
  }

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final gap = SizedBox(width: grid.toDp(Spacing.s2));
    final half = widget.halfPotTo;
    final pot = widget.potTo;
    return GestureDetector(
      behavior: HitTestBehavior.opaque,
      onVerticalDragStart: (_) => _drag = 0,
      onVerticalDragUpdate: (d) {
        _drag += d.delta.dy;
        if (_drag >= kSheetDismissDragDp) {
          _drag = double.negativeInfinity; // fecha uma vez só
          widget.onClose();
        }
      },
      child: _SheetFrame(
        key: SheetKeys.bet,
        header: _header(grid),
        value: _value,
        valueLabel: 'Aposta',
        range: _hasRange ? (_min!, _max!) : null,
        onStep: _stepper,
        slider: PixelSlider(
          key: SheetKeys.slider,
          min: _hasRange ? _min! : 0,
          max: _hasRange ? _max! : 0,
          value: _value,
          semanticLabel: 'Valor da aposta',
          onChanged: _sliderOn
              ? (v) {
                  sliderStepHaptic(context, _value, v, _min!, _max!);
                  _pick(v);
                }
              : null,
        ),
        shortcuts: Row(
          children: <Widget>[
            Expanded(
              child: ActionButton(
                key: SheetKeys.halfPot,
                label: '1/2 pote',
                framed: false,
                amount: half,
                selected: !_allIn && half == _value,
                onTap: _inRange(half) ? () => _pick(half!) : null,
              ),
            ),
            gap,
            Expanded(
              child: ActionButton(
                key: SheetKeys.fullPot,
                label: 'Pote',
                framed: false,
                amount: pot,
                selected: !_allIn && pot == _value && pot != half,
                onTap: _inRange(pot) ? () => _pick(pot!) : null,
              ),
            ),
            gap,
            Expanded(
              child: ActionButton(
                key: SheetKeys.allIn,
                label: 'All-in',
                framed: false,
                amount: _legal.allInAmount,
                selected: _allIn,
                onTap: _legal.allInAmount != null ? _pickAllIn : null,
              ),
            ),
          ],
        ),
        actions: ActionButton(
          key: SheetKeys.confirm,
          label: _allIn ? 'Confirmar all-in' : 'Confirmar',
          style: PixelPanelStyle.primary,
          pressed: widget.sending,
          onTap: _canConfirm ? _confirm : null,
        ),
      ),
    );
  }
}

/// Sheet de recompra: valor entre o `min` do `RebuyOffer` e [_rebuyMax], e `RECOMPRAR` / `SAIR`.
class RebuySheet extends StatefulWidget {
  const RebuySheet({
    super.key,
    required this.offer,
    required this.onRebuy,
    required this.onLeave,
    this.sending = false,
    this.header,
  });

  final RebuyOfferPayload offer;
  final ValueChanged<int> onRebuy;

  /// `SAIR` (`LeaveTable`); `null` desabilita.
  final VoidCallback? onLeave;
  final bool sending;
  final Widget? header;

  @override
  State<RebuySheet> createState() => _RebuySheetState();
}

class _RebuySheetState extends State<RebuySheet> {
  late int _value = widget.offer.min;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final offer = widget.offer;
    final max = _rebuyMax(offer);
    final ok = max >= offer.min;
    return _SheetFrame(
      header: widget.header,
      value: _value,
      valueLabel: 'Recompra',
      slider: PixelSlider(
        key: SheetKeys.slider,
        min: ok ? offer.min : 0,
        max: ok ? max : 0,
        value: _value,
        semanticLabel: 'Valor da recompra',
        onChanged: ok && max > offer.min
            ? (v) {
                sliderStepHaptic(context, _value, v, offer.min, max);
                setState(() => _value = v);
              }
            : null,
      ),
      shortcuts: null,
      actions: Row(
        children: <Widget>[
          Expanded(
            child: ActionButton(
              key: SheetKeys.rebuyLeave,
              label: 'SAIR',
              onTap: widget.sending ? null : widget.onLeave,
            ),
          ),
          SizedBox(width: grid.toDp(Spacing.s2)),
          Expanded(
            child: ActionButton(
              key: SheetKeys.rebuyConfirm,
              label: 'RECOMPRAR',
              style: PixelPanelStyle.primary,
              pressed: widget.sending,
              onTap: ok && !widget.sending
                  ? () => widget.onRebuy(_value)
                  : null,
            ),
          ),
        ],
      ),
    );
  }
}
