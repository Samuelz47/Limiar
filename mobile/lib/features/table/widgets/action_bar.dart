/// Barra de ações por fase (`docs/05` §4.1), no slot dos 35% inferiores da mesa.
///
/// Os botões habilitados vêm **só** do objeto `legal` do servidor: sem `legal`, nada fica
/// habilitado. O cliente não calcula valor nem legalidade; mínimos, máximos e o valor do call
/// são exibidos como o servidor mandou (`AGENTS.md` §4, regra 1). Textos PT-BR originais:
/// "Puxar", "Parar", "Mostrar".
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../lobby/clareira.dart' show DigitText;
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_store.dart';
import '../fx/table_fx.dart';
import 'action_bar_controller.dart';
import 'clareira.dart';

/// Chaves dos botões, para os testes.
abstract final class ActionKeysUi {
  static const Key fold = Key('action-fold');
  static const Key check = Key('action-check');
  static const Key call = Key('action-call');
  static const Key bet = Key('action-bet');
  static const Key hit = Key('action-hit');
  static const Key stay = Key('action-stay');
  static const Key reveal = Key('action-reveal');
}

/// `DESISTIR`: fundo escuro com texto carmesim (`docs/05` §4.1). O fundo é `ink900` para o texto
/// `crimson300` passar de 4,5:1 (sobre o cinza do botão comum daria 3:1). Nunca só cor: o texto diz
/// DESISTIR.
const PixelPanelStyle kFoldStyle = PixelPanelStyle(
  fill: LimiarColors.ink900,
  highlight: LimiarColors.graphite600,
  shadow: LimiarColors.abyss,
  onFill: LimiarColors.crimson300,
);

/// Botão de pixel art da barra: alvo de toque ≥ 48 dp em altura, texto sempre legível (encolhe
/// com `scaleDown` em vez de estourar). `onTap == null` = desabilitado. [pressed] = enviando.
class ActionButton extends StatefulWidget {
  const ActionButton({
    super.key,
    required this.label,
    required this.onTap,
    this.style = PixelPanelStyle.button,
    this.large = false,
    this.pressed = false,
    this.chevron = false,
    this.amount,
    this.selected = false,
    this.framed = true,
  });

  final String label;
  final VoidCallback? onTap;
  final PixelPanelStyle style;

  /// `buttonLg` (PUXAR/PARAR).
  final bool large;

  /// Em envio: chanfro invertido, sem spinner.
  final bool pressed;

  /// Seta para cima: o botão abre o sheet de aposta.
  final bool chevron;

  /// Valor sob o texto (atalhos da aposta), como o servidor mandou.
  final int? amount;

  /// Atalho escolhido: borda dourada e fundo aceso.
  final bool selected;

  /// Moldura tripla do botão; `false` = borda simples (atalhos, − e +).
  final bool framed;

  @override
  State<ActionButton> createState() => _ActionButtonState();
}

class _ActionButtonState extends State<ActionButton>
    with SingleTickerProviderStateMixin {
  bool _down = false;

  /// Salto ao soltar (275 ms): afunda, passa do tamanho e assenta.
  late final AnimationController _pop = AnimationController(
    vsync: this,
    duration: const Duration(milliseconds: 275),
    value: 1,
  );
  static final Animatable<double> _scale = TweenSequence<double>(
    <TweenSequenceItem<double>>[
      TweenSequenceItem(tween: Tween(begin: .94, end: 1.045), weight: 45),
      TweenSequenceItem(tween: Tween(begin: 1.045, end: .99), weight: 34),
      TweenSequenceItem(tween: Tween(begin: .99, end: 1), weight: 21),
    ],
  );

  bool get _reduce => MediaQuery.maybeDisableAnimationsOf(context) ?? false;

  @override
  void dispose() {
    _pop.dispose();
    super.dispose();
  }

  void _setDown(bool v) {
    if (_down != v) setState(() => _down = v);
  }

  void _tap(VoidCallback onTap) {
    // `docs/05` §5.4: toque em botão
    FxScope.maybeOf(context)?.selection();
    if (!_reduce) _pop.forward(from: 0);
    onTap();
  }

  @override
  Widget build(BuildContext context) {
    final enabled = widget.onTap != null;
    final on = enabled || widget.pressed;
    final grid = PixelGrid.of(context);
    final look = TablePalette.of(context)
        .button(on ? widget.style : PixelPanelStyle.disabled);
    final color = on ? look.text : LimiarColors.text300;
    final down = widget.pressed || _down;
    final onTap = widget.onTap;
    final amount = widget.amount;
    final framed = widget.framed;

    final label = Row(
      mainAxisSize: MainAxisSize.min,
      children: <Widget>[
        // em Pixelify Sans o 2 se lê "8": o valor da aposta vai em Silkscreen
        DigitText(
          widget.label,
          maxLines: 1,
          style: Clareira.text(
            widget.large ? 25 : 18,
            weight: framed ? 700 : 500,
            color: color,
            onScene: false,
          ),
        ),
        if (widget.chevron) ...<Widget>[
          SizedBox(width: grid.toDp(Spacing.s1)),
          _Chevron(color: color),
        ],
      ],
    );

    final face = CustomPaint(
      painter: framed
          ? ClareiraFramePainter(
              apDp: grid.ap,
              // apertado: o degradê inverte e o botão parece afundar
              top: down ? look.bottom : look.top,
              bottom: down ? look.top : look.bottom,
              edges: on
                  ? const <Color>[
                      Clareira.bronze,
                      Clareira.bark,
                      Clareira.goldEdge,
                    ]
                  : const <Color>[
                      Clareira.bark,
                      Clareira.night,
                      LimiarColors.graphite400,
                    ],
              scanlines: on && widget.style == PixelPanelStyle.primary,
            )
          : ClareiraFramePainter(
              apDp: grid.ap,
              top: widget.selected
                  ? const Color(0xFF315E3E)
                  : const Color(0xFF0E3026),
              bottom: widget.selected
                  ? const Color(0xFF28513B)
                  : const Color(0xFF0B251E),
              edges: <Color>[
                widget.selected ? Clareira.goldEdge : const Color(0xFF52745C),
              ],
            ),
      child: Padding(
        padding: EdgeInsets.all(grid.toDp(framed ? 4 : 2)),
        child: Center(
          child: FittedBox(
            fit: BoxFit.scaleDown,
            child: amount == null
                ? label
                : Column(
                    mainAxisSize: MainAxisSize.min,
                    children: <Widget>[
                      label,
                      SizedBox(height: grid.toDp(1)),
                      PixelDigits.chips(
                        amount,
                        color: on ? Clareira.gold : LimiarColors.text300,
                      ),
                    ],
                  ),
          ),
        ),
      ),
    );

    return Semantics(
      button: true,
      enabled: enabled,
      selected: widget.selected ? true : null,
      label: amount == null
          ? widget.label
          : '${widget.label}, ${formatChips(amount)}',
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap == null ? null : () => _tap(onTap),
        onTapDown: enabled ? (_) => _setDown(true) : null,
        onTapUp: (_) => _setDown(false),
        onTapCancel: () => _setDown(false),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: AnimatedBuilder(
            animation: _pop,
            child: face,
            builder: (context, child) {
              final sunk = _down && !_reduce;
              final scale = sunk ? .95 : _scale.transform(_pop.value);
              return Transform.translate(
                offset: Offset(0, sunk ? 4 : 0),
                transformHitTests: false,
                child: Transform.scale(
                  scale: scale,
                  transformHitTests: false,
                  child: child,
                ),
              );
            },
          ),
        ),
      ),
    );
  }
}

/// Seta para cima em pixel art (5×3 ap).
class _Chevron extends StatelessWidget {
  const _Chevron({required this.color});

  final Color color;

  static const List<String> _rows = <String>['..X..', '.XXX.', 'XXXXX'];

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    return ExcludeSemantics(
      child: CustomPaint(
        size: Size(grid.toDp(5), grid.toDp(3)),
        painter: _ChevronPainter(apDp: grid.ap, color: color),
      ),
    );
  }
}

class _ChevronPainter extends CustomPainter {
  const _ChevronPainter({required this.apDp, required this.color});

  final double apDp;
  final Color color;

  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..color = color
      ..isAntiAlias = false;
    for (var y = 0; y < _Chevron._rows.length; y++) {
      for (var x = 0; x < _Chevron._rows[y].length; x++) {
        if (_Chevron._rows[y][x] == 'X') {
          canvas.drawRect(Rect.fromLTWH(x * apDp, y * apDp, apDp, apDp), paint);
        }
      }
    }
  }

  @override
  bool shouldRepaint(_ChevronPainter old) =>
      old.apDp != apDp || old.color != color;
}

/// Fora da mão (esperando jogadores, fim da mão) a barra fica **sem botões**: `SAIR DA MESA` não
/// mora mais aqui, e sim no `←` da barra superior, com confirmação (`docs/05` §4.4, D-049; P-54).
class ActionBar extends ConsumerWidget {
  const ActionBar({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final phase = ref.watch(phaseProvider);
    final turn = ref.watch(turnProvider);
    final you = ref.watch(yourSeatProvider);
    final reveal = ref.watch(revealProvider);
    final legal = ref.watch(yourLegalProvider);
    final handId = ref.watch(tableStoreProvider.select((s) => s?.handId));
    final offer = ref.watch(rebuyOfferProvider);
    final ui = ref.watch(actionControllerProvider);
    final ctl = ref.read(actionControllerProvider.notifier);
    final grid = PixelGrid.of(context);

    final List<Widget>? buttons;
    if (phase == null || offer != null) {
      // a oferta de recompra tem o próprio sheet (bet_sheet.dart)
      buttons = null;
    } else if (reveal != null) {
      buttons = reveal.yourChoice == null
          ? null
          : _revealButtons(ui, handId, reveal, ctl);
    } else if (turn != null && turn.seat == you) {
      final acted =
          handId != null &&
          ui.actedTurn == (handId: handId, turnId: turn.turnId);
      final busy = ui.sending != null || acted;
      buttons = switch (turn.phase) {
        TablePhases.betting => _bettingButtons(
          legal is BettingLegalDto ? legal : null,
          ui,
          busy,
          ctl,
        ),
        TablePhases.hitOrStay => _hitButtons(
          legal is HitOrStayLegalDto ? legal : null,
          ui,
          busy,
          ctl,
        ),
        _ => null,
      };
    } else {
      buttons = null;
    }

    // sem moldura: os botões ficam direto sobre o cenário
    if (buttons == null) return const SizedBox.expand();
    return Center(
      child: ConstrainedBox(
        constraints: BoxConstraints(maxHeight: grid.toDp(34)),
        child: Padding(
          padding: EdgeInsets.all(grid.toDp(1)),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.stretch,
            children: _spaced(buttons, grid.toDp(Spacing.s2)),
          ),
        ),
      ),
    );
  }

  static List<Widget> _spaced(List<Widget> items, double gap) => <Widget>[
    for (var i = 0; i < items.length; i++) ...<Widget>[
      if (i > 0) SizedBox(width: gap),
      items[i],
    ],
  ];

  /// `ChoosingReveal`: `MOSTRAR` habilitado depois de tocar numa carta nova.
  List<Widget> _revealButtons(
    ActionUiState ui,
    String? handId,
    RevealWindowDto reveal,
    ActionController ctl,
  ) {
    final pending = ui.pendingReveal;
    final selected = pending != null && pending.handId == handId
        ? pending.slot
        : null;
    final committed = reveal.yourChoice?.slot;
    final enabled =
        selected != null && selected != committed && ui.sending == null;
    return <Widget>[
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.reveal,
          label: 'MOSTRAR',
          style: PixelPanelStyle.primary,
          large: true,
          pressed: ui.sending == ActionKeys.reveal,
          onTap: enabled ? ctl.confirmReveal : null,
        ),
      ),
    ];
  }

  /// `Betting`: o layout segue `canCheck` do servidor; cada botão só liga se o `legal` permite.
  List<Widget> _bettingButtons(
    BettingLegalDto? legal,
    ActionUiState ui,
    bool busy,
    ActionController ctl,
  ) {
    if (legal == null) {
      // turno sem `legal` (superado no lote): layout neutro, tudo desabilitado
      return <Widget>[
        const Expanded(child: ActionButton(label: 'PASSAR', onTap: null)),
        const Expanded(
          child: ActionButton(
            label: 'APOSTAR',
            onTap: null,
            chevron: true,
            style: PixelPanelStyle.primary,
          ),
        ),
      ];
    }
    final canOpen = canOpenBetSheet(legal);
    final raise = Expanded(
      child: ActionButton(
        key: ActionKeysUi.bet,
        label: legal.canCheck ? 'APOSTAR' : 'AUMENTAR',
        style: PixelPanelStyle.primary,
        chevron: true,
        onTap: !busy && canOpen ? ctl.openBetSheet : null,
      ),
    );
    if (legal.canCheck) {
      return <Widget>[
        Expanded(
          child: ActionButton(
            key: ActionKeysUi.check,
            label: 'PASSAR',
            pressed: ui.sending == ActionKeys.check,
            onTap: !busy
                ? () => ctl.placeBet(ActionKeys.check, BetAction.check)
                : null,
          ),
        ),
        raise,
      ];
    }
    return <Widget>[
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.fold,
          label: 'DESISTIR',
          style: kFoldStyle,
          pressed: ui.sending == ActionKeys.fold,
          onTap: !busy && legal.canFold
              ? () => ctl.placeBet(ActionKeys.fold, BetAction.fold)
              : null,
        ),
      ),
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.call,
          label: 'PAGAR ${formatChips(legal.callAmount)}',
          pressed: ui.sending == ActionKeys.call,
          onTap: !busy
              ? () => ctl.placeBet(ActionKeys.call, BetAction.call)
              : null,
        ),
      ),
      raise,
    ];
  }

  /// `PUXAR` e `PARAR` grandes, 50/50.
  List<Widget> _hitButtons(
    HitOrStayLegalDto? legal,
    ActionUiState ui,
    bool busy,
    ActionController ctl,
  ) {
    return <Widget>[
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.hit,
          label: 'PUXAR',
          large: true,
          style: PixelPanelStyle.primary,
          pressed: ui.sending == ActionKeys.hit,
          onTap: !busy && legal != null && legal.canHit
              ? () => ctl.hitOrStay(HitDecision.hit)
              : null,
        ),
      ),
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.stay,
          label: 'PARAR',
          large: true,
          pressed: ui.sending == ActionKeys.stay,
          onTap: !busy && legal != null && legal.canStay
              ? () => ctl.hitOrStay(HitDecision.stay)
              : null,
        ),
      ),
    ];
  }
}

/// O sheet tem o que mostrar: um intervalo de `bet`/`raise` do servidor, ou só o all-in.
bool canOpenBetSheet(BettingLegalDto legal) =>
    (legal.maxRaiseTo != null &&
        (legal.minBet != null || legal.minRaiseTo != null)) ||
    legal.allInAmount != null;
