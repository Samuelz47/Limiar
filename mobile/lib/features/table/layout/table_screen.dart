/// Mesa (`docs/05` §4): liga o [TableLayout] ao `TableStore`. Lê e exibe; os comandos
/// (`PlaceBet`, `HitOrStay`, `ChooseReveal`, `Rebuy`) saem da barra de ações e dos sheets (M3-T8),
/// que só enviam intenções.
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../profile/equipped_store.dart' show TableThemeScope;
import '../background/table_backdrop.dart';
import '../fx/draw_flight.dart';
import '../fx/fx_overlay.dart';
import '../fx/table_fx.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_store.dart';
import '../widgets/action_bar.dart';
import '../widgets/action_bar_controller.dart';
import '../widgets/bet_sheet.dart';
import '../widgets/clareira.dart';
import '../widgets/leave_confirm.dart';
import '../widgets/settings_sheet.dart';
import 'hand_fan.dart';
import 'opponent_seat.dart';
import 'seat_cards_panel.dart';
import 'table_center.dart';
import 'table_geometry.dart';
import 'table_layout.dart';
import 'table_top_bar.dart';
import 'turn_strip.dart';

/// Quem está sentado onde: o assento do jogador local e a máscara (bit `i` = assento `i`
/// ocupado). Tem igualdade por valor, então o `select` só notifica quando alguém senta ou sai.
typedef TableSeating = ({int you, int occupied});

final tableSeatingProvider = Provider<TableSeating?>(
  (ref) => ref.watch(
    tableStoreProvider.select((s) {
      if (s == null) return null;
      var mask = 0;
      for (final seat in s.seats) {
        if (seat.status != SeatStatus.empty) mask |= 1 << seat.seat;
      }
      return (you: s.yourSeat, occupied: mask);
    }),
  ),
);

/// Ante da mesa, na barra superior. O nome da sala não aparece (D-299).
final _tableTitleProvider = Provider<String?>(
  (ref) => ref.watch(
    tableStoreProvider.select((s) {
      if (s == null) return null;
      return 'Ante ${formatChips(s.view.ante)}';
    }),
  ),
);

class TableScreen extends ConsumerStatefulWidget {
  const TableScreen({
    super.key,
    this.onLeave,
    this.onLeaveSettledHand,
    this.error,
    this.actionBar,
    this.onCardTap,
    this.covered = false,
    this.noticeOpen = false,
  });

  /// Sair da mesa (`LeaveTable`). `null` desabilita o botão (ex.: saindo).
  final VoidCallback? onLeave;

  /// Sair em um toque no intervalo de mão liquidada (`LeaveSettledHand`, D-305).
  final ValueChanged<String>? onLeaveSettledHand;

  /// Mensagem de erro (PT-BR) do último comando, num painel sobre a mesa.
  final String? error;

  /// Troca a [ActionBar] padrão (testes de layout). Sem ela, a zona do polegar usa a barra real.
  final Widget? actionBar;

  /// Troca o toque padrão numa carta sua (que seleciona a carta a mostrar, M3-T8).
  final ValueChanged<int>? onCardTap;

  /// Há uma tela cheia por cima da mesa (conexão encerrada ou aviso da conta, `docs/05` §4.3 e
  /// §4.5): o voltar do sistema fica com o sistema.
  final bool covered;

  /// O aviso de mesa está por cima: o voltar do sistema é dele.
  final bool noticeOpen;

  @override
  ConsumerState<TableScreen> createState() => _TableScreenState();
}

class _TableScreenState extends ConsumerState<TableScreen> {
  /// Onde está o baralho, para o voo das cartas.
  final GlobalKey _deck = GlobalKey(debugLabel: 'deck');

  VoidCallback? get onLeave => widget.onLeave;
  ValueChanged<String>? get onLeaveSettledHand => widget.onLeaveSettledHand;
  String? get error => widget.error;
  Widget? get actionBar => widget.actionBar;
  ValueChanged<int>? get onCardTap => widget.onCardTap;
  bool get covered => widget.covered;
  bool get noticeOpen => widget.noticeOpen;

  @override
  Widget build(BuildContext context) {
    final seating = ref.watch(tableSeatingProvider);
    final title = ref.watch(_tableTitleProvider);
    final phase = ref.watch(phaseProvider);
    final handId = ref.watch(tableStoreProvider.select((s) => s?.handId));
    final leaveAfterHand = ref.watch(leaveAfterHandProvider);
    final inCurrentHand = ref.watch(localInCurrentHandProvider);
    final leavePending = ref.watch(
      actionControllerProvider.select((u) => u.leaveAfterHandPending),
    );
    // o erro do lobby (sair da mesa) tem prioridade sobre o toast do último comando
    final message =
        error ?? ref.watch(actionControllerProvider.select((u) => u.toast));
    final grid = PixelGrid.of(context);

    // Saída protegida (D-305, docs/05 §4.4, SEC-D305-01):
    // - Servidor antigo (`leaveAfterHand == null`), fora de mão (`handId == null`) ou jogador
    //   local fora da mão atual (ex.: `waiting`, `sittingOut`, ausente de `results`):
    //   mantém o `←` legado com confirmação (`LeaveConfirmHost` → `LeaveTable`).
    // - Com suporte do servidor numa mão em curso da qual participa: "Sair ao fim" /
    //   "Cancelar saída" via `SetLeaveAfterHand` (sem repetir enquanto espera ack).
    // - No intervalo de mão liquidada (`Showdown`/`Payout`) da qual participou: "Sair" em um
    //   toque via `LeaveSettledHand(handId)` (ou "Cancelar saída" se já estava agendado).
    final bool protectedExit =
        leaveAfterHand != null && handId != null && inCurrentHand;
    final bool settledPhase =
        phase?.phase == TablePhases.showdown ||
        phase?.phase == TablePhases.payout;
    String? backLabel;
    String? backSemanticsLabel;
    VoidCallback? onBack;
    if (!protectedExit) {
      onBack = onLeave == null
          ? null
          : ref.read(leaveConfirmOpenProvider.notifier).open;
    } else if (leaveAfterHand) {
      backLabel = 'Cancelar saída';
      backSemanticsLabel = 'Cancelar saída';
      onBack = leavePending || onLeave == null
          ? null
          : () => ref
                .read(actionControllerProvider.notifier)
                .setLeaveAfterHand(false);
    } else if (settledPhase) {
      backLabel = 'Sair';
      backSemanticsLabel = 'Sair da mesa';
      final settled = onLeaveSettledHand;
      onBack = settled == null || leavePending ? null : () => settled(handId);
    } else {
      backLabel = 'Sair ao fim';
      backSemanticsLabel = 'Sair ao fim da mão';
      onBack = leavePending || onLeave == null
          ? null
          : () => ref
                .read(actionControllerProvider.notifier)
                .setLeaveAfterHand(true);
    }

    final topBar = TableTopBar(
      title: title ?? '',
      onBack: onBack,
      backLabel: backLabel,
      backHighlighted: protectedExit && leaveAfterHand,
      backSemanticsLabel: backSemanticsLabel,
      trailing: const TableTopBarActions(),
      trailingSlots: 2,
    );
    if (seating == null) {
      // Ainda sem snapshot: o servidor manda um ao sentar; o `Resync` cobre o resto.
      return _SystemBack(
        onLeave: onLeave,
        covered: covered,
        noticeOpen: noticeOpen,
        child: TableFx(
          child: Stack(
            children: <Widget>[
              Positioned.fill(child: _loading(topBar)),
              const Positioned.fill(child: SettingsSheetHost()),
              Positioned.fill(child: LeaveConfirmHost(onLeave: onLeave)),
            ],
          ),
        ),
      );
    }

    final placements = TableGeometry.placements(
      yourSeat: seating.you,
      occupied: <bool>[
        for (var i = 0; i < 6; i++) (seating.occupied >> i) & 1 == 1,
      ],
    );
    final seatHeight = OpponentSeat.heightDp(context);

    // Pontos de partida/chegada das fichas: o centro do assento, a sua linha (nome e stack) e o
    // pote. Mesma geometria do `TableLayout` (mesmo tamanho de tela).
    Offset? anchorFor(int? seat, Size size) {
      final r = TableGeometry.regions(
        size: size,
        padding: MediaQuery.paddingOf(context),
        grid: grid,
      );
      if (seat == null) {
        return Offset(
          r.center.center.dx,
          (r.opponents.bottom + r.center.bottom) / 2,
        );
      }
      if (seat == seating.you) {
        return Offset(r.hand.center.dx, r.hand.bottom - grid.toDp(8));
      }
      for (final p in placements) {
        if (p.seat == seat) {
          return TableGeometry.slotRect(
            slot: p.slot,
            opponents: r.opponents,
            grid: grid,
            seatHeight: seatHeight,
            screenHeight: size.height,
          ).center;
        }
      }
      return null;
    }

    return _SystemBack(
      onLeave: onLeave,
      covered: covered,
      noticeOpen: noticeOpen,
      child: TableFx(
        overlay: FxOverlay(anchorFor: anchorFor),
        child: DeckAnchor(
          deckKey: _deck,
          child: _table(
            context,
            topBar: topBar,
            placements: placements,
            seatHeight: seatHeight,
            message: message,
            grid: grid,
          ),
        ),
      ),
    );
  }

  Widget _loading(Widget topBar) => TableBackdrop(
    key: const Key('table-loading'),
    sku: TableThemeScope.of(context).sku,
    child: SafeArea(
      child: Column(
        children: <Widget>[
          SizedBox(height: kMinTouchTargetDp, child: topBar),
          Expanded(
            child: Center(
              child: Text('Sincronizando a mesa...', style: Clareira.text(17)),
            ),
          ),
        ],
      ),
    ),
  );

  Widget _table(
    BuildContext context, {
    required Widget topBar,
    required List<OpponentPlacement> placements,
    required double seatHeight,
    required String? message,
    required PixelGridData grid,
  }) {
    return Stack(
      key: const Key('table-screen'),
      children: <Widget>[
        Positioned.fill(
          child: TableLayout(
            topBar: topBar,
            seatHeight: seatHeight,
            opponents: <OpponentSlotChild>[
              for (final p in placements)
                OpponentSlotChild(
                  slot: p.slot,
                  child: OpponentSeat(seat: p.seat),
                ),
            ],
            center: (potTop) => TableCenter(potTop: potTop),
            hand: _Hand(onCardTap: onCardTap),
            turnStrip: const TurnStrip(),
            turnStripHeight: turnStripHeightDp(context),
            actionBar: actionBar ?? const ActionBar(),
          ),
        ),
        // abaixo dos sheets: uma oferta de recompra ou a confirmação de sair cobrem o painel
        const Positioned.fill(child: SeatCardsPanelHost()),
        Positioned.fill(child: TableSheets(onLeave: onLeave)),
        const Positioned.fill(child: SettingsSheetHost()),
        Positioned.fill(child: LeaveConfirmHost(onLeave: onLeave)),
        if (message != null)
          Positioned(
            left: grid.toDp(Spacing.s2),
            right: grid.toDp(Spacing.s2),
            top: MediaQuery.paddingOf(context).top + kMinTouchTargetDp,
            child: PixelPanel(
              style: PixelPanelStyle.danger,
              paddingAp: Spacing.s2,
              child: Text(
                message,
                key: const Key('lobby-error'),
                style: LimiarText.body.copyWith(
                  color: PixelPanelStyle.danger.onFill,
                ),
              ),
            ),
          ),
      ],
    );
  }
}

/// Voltar do sistema (Android) na mesa (`docs/05` §4.4, P-502): nunca fecha o app com o jogador
/// sentado. Fecha o que estiver por cima (confirmação, ajustes, sheet de aposta, cartas de um
/// oponente) e, sem nada aberto, abre a mesma confirmação do `←`. Não manda nada ao servidor.
class _SystemBack extends ConsumerWidget {
  const _SystemBack({
    required this.child,
    required this.onLeave,
    required this.covered,
    required this.noticeOpen,
  });

  final Widget child;
  final VoidCallback? onLeave;
  final bool covered;
  final bool noticeOpen;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return PopScope(
      canPop: covered,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop && !noticeOpen) _back(ref);
      },
      child: child,
    );
  }

  void _back(WidgetRef ref) {
    if (ref.read(leaveConfirmOpenProvider)) {
      ref.read(leaveConfirmOpenProvider.notifier).close();
    } else if (ref.read(settingsSheetOpenProvider)) {
      ref.read(settingsSheetOpenProvider.notifier).close();
    } else if (ref.read(rebuyOfferProvider) != null) {
      // A oferta é do servidor e não se dispensa: o sheet já tem `RECOMPRAR` / `SAIR`.
      return;
    } else if (ref.read(betSheetProvider) != null) {
      ref.read(actionControllerProvider.notifier).closeBetSheet();
    } else if (ref.read(openSeatCardsProvider) != null) {
      ref.read(openSeatCardsProvider.notifier).close();
    } else if (onLeave != null) {
      // `null`: já está saindo (o `←` também fica desligado)
      ref.read(leaveConfirmOpenProvider.notifier).open();
    }
  }
}

/// Mão com a escolha da revelada ligada: durante a janela de revelação (e só se você está na
/// mão), tocar numa carta inicial a seleciona; o envio é do `MOSTRAR`.
class _Hand extends ConsumerWidget {
  const _Hand({this.onCardTap});

  final ValueChanged<int>? onCardTap;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final choosing = ref.watch(
      revealProvider.select((r) => r != null && r.yourChoice != null),
    );
    final handId = ref.watch(tableStoreProvider.select((s) => s?.handId));
    final pending = ref.watch(
      actionControllerProvider.select((u) => u.pendingReveal),
    );
    final slot = choosing && pending != null && pending.handId == handId
        ? pending.slot
        : null;
    final tap =
        onCardTap ?? ref.read(actionControllerProvider.notifier).selectSlot;
    final fx = FxScope.maybeOf(context);
    return HandZone(
      onCardTap: choosing
          ? (slot) {
              fx?.selection(); // `docs/05` §5.4: selecionar carta
              tap(slot);
            }
          : null,
      pendingSlot: slot,
    );
  }
}
