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
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_store.dart';
import '../fx/table_fx.dart';
import 'action_bar_controller.dart';
import 'settings_sheet.dart' show IconSprite;

/// Chaves dos botões, para os testes.
abstract final class ActionKeysUi {
  static const Key fold = Key('action-fold');
  static const Key check = Key('action-check');
  static const Key call = Key('action-call');
  static const Key bet = Key('action-bet');
  static const Key hit = Key('action-hit');
  static const Key stay = Key('action-stay');
  static const Key reveal = Key('action-reveal');
  static const Key leave = Key('action-leave');
}

/// Fases em que não há mão rolando para você e a barra oferece `SAIR DA MESA`.
const Set<String> _leavePhases = <String>{
  TablePhases.waitingForPlayers,
  TablePhases.showdown,
  TablePhases.payout,
};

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
    this.icon,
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

  /// Ícone da M3-T13 à esquerda do texto (`fold`, `check`, `hit`, `stay`, `reveal`, `allin`).
  final String? icon;

  @override
  State<ActionButton> createState() => _ActionButtonState();
}

class _ActionButtonState extends State<ActionButton> {
  bool _down = false;

  void _setDown(bool v) {
    if (_down != v) setState(() => _down = v);
  }

  @override
  Widget build(BuildContext context) {
    final enabled = widget.onTap != null;
    final panel =
        enabled || widget.pressed ? widget.style : PixelPanelStyle.disabled;
    final color = panel.onFill;
    final base = widget.large ? LimiarText.buttonLg : LimiarText.button;
    final grid = PixelGrid.of(context);
    final onTap = widget.onTap;
    final icon = widget.icon;
    return Semantics(
      button: true,
      enabled: enabled,
      label: widget.label,
      excludeSemantics: true,
      child: GestureDetector(
        behavior: HitTestBehavior.opaque,
        onTap: onTap == null
            ? null
            : () {
                // `docs/05` §5.4: toque em botão
                FxScope.maybeOf(context)?.selection();
                onTap();
              },
        onTapDown: enabled ? (_) => _setDown(true) : null,
        onTapUp: (_) => _setDown(false),
        onTapCancel: () => _setDown(false),
        child: ConstrainedBox(
          constraints: const BoxConstraints(minHeight: kMinTouchTargetDp),
          child: PixelPanel(
            style: panel,
            paddingAp: Spacing.s1,
            pressed: widget.pressed || _down,
            child: Center(
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: <Widget>[
                    if (icon != null) ...<Widget>[
                      IconSprite(
                        icon,
                        // sprites de 64 px (P-41): 16 ap no botão grande, 12 ap no comum
                        sizeAp: widget.large ? 16 : 12,
                        color: enabled || widget.pressed
                            ? null
                            : LimiarColors.text500,
                      ),
                      SizedBox(width: grid.toDp(Spacing.s1)),
                    ],
                    Text(
                      widget.label,
                      maxLines: 1,
                      style: base.copyWith(color: color),
                    ),
                    if (widget.chevron) ...<Widget>[
                      SizedBox(width: grid.toDp(Spacing.s1)),
                      _Chevron(color: color),
                    ],
                  ],
                ),
              ),
            ),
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

class ActionBar extends ConsumerWidget {
  const ActionBar({super.key, this.onLeave});

  /// Sair da mesa (`LeaveTable`); `null` desabilita `SAIR DA MESA`.
  final VoidCallback? onLeave;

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
      final acted = handId != null &&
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
    } else if (turn == null && _leavePhases.contains(phase.phase)) {
      buttons = <Widget>[
        Expanded(
          child: ActionButton(
            key: ActionKeysUi.leave,
            label: 'SAIR DA MESA',
            onTap: onLeave,
          ),
        ),
      ];
    } else {
      buttons = null;
    }

    return PixelPanel(
      style: PixelPanelStyle.sheet,
      paddingAp: buttons == null ? Spacing.s2 : 0,
      child: buttons == null
          ? const SizedBox.expand()
          : Padding(
              padding: EdgeInsets.all(grid.toDp(Spacing.s1)),
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: _spaced(buttons, grid.toDp(Spacing.s2)),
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
    final selected =
        pending != null && pending.handId == handId ? pending.slot : null;
    final committed = reveal.yourChoice?.slot;
    final enabled =
        selected != null && selected != committed && ui.sending == null;
    return <Widget>[
      Expanded(
        child: ActionButton(
          key: ActionKeysUi.reveal,
          label: 'MOSTRAR',
          icon: 'reveal',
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
        const Expanded(
          child: ActionButton(label: 'PASSAR', icon: 'check', onTap: null),
        ),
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
            icon: 'check',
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
          icon: 'fold',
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
          icon: 'hit',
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
          icon: 'stay',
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
