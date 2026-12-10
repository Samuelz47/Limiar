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
import '../../lobby/rooms.dart';
import '../state/table_store.dart';
import '../widgets/action_bar.dart';
import '../widgets/action_bar_controller.dart';
import '../widgets/bet_sheet.dart';
import 'hand_fan.dart';
import 'opponent_seat.dart';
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

/// Sala e ante da mesa (`tier` do snapshot): só texto da barra superior.
final _tableTitleProvider = Provider<String?>(
  (ref) => ref.watch(
    tableStoreProvider.select((s) {
      if (s == null) return null;
      final room = kRooms.where((r) => r.tier == s.view.tier);
      final name = room.isEmpty ? s.view.tier : room.first.name;
      return '${name.toUpperCase()} · ANTE ${s.view.ante}';
    }),
  ),
);

class TableScreen extends ConsumerWidget {
  const TableScreen({
    super.key,
    this.onLeave,
    this.error,
    this.actionBar,
    this.onCardTap,
  });

  /// Sair da mesa (`LeaveTable`). `null` desabilita o botão (ex.: saindo).
  final VoidCallback? onLeave;

  /// Mensagem de erro (PT-BR) do último comando, num painel sobre a mesa.
  final String? error;

  /// Troca a [ActionBar] padrão (testes de layout). Sem ela, a zona do polegar usa a barra real.
  final Widget? actionBar;

  /// Troca o toque padrão numa carta sua (que seleciona a carta a mostrar, M3-T8).
  final ValueChanged<int>? onCardTap;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final seating = ref.watch(tableSeatingProvider);
    final title = ref.watch(_tableTitleProvider);
    // o erro do lobby (sair da mesa) tem prioridade sobre o toast do último comando
    final message =
        error ?? ref.watch(actionControllerProvider.select((u) => u.toast));
    final grid = PixelGrid.of(context);

    final topBar = TableTopBar(title: title ?? '', onBack: onLeave);
    if (seating == null) {
      // Ainda sem snapshot: o servidor manda um ao sentar; o `Resync` cobre o resto.
      return ColoredBox(
        key: const Key('table-loading'),
        color: LimiarColors.felt900,
        child: SafeArea(
          child: Column(
            children: <Widget>[
              SizedBox(height: kMinTouchTargetDp, child: topBar),
              Expanded(
                child: Center(
                  child: Text(
                    'Sincronizando a mesa...',
                    style: LimiarText.caption,
                  ),
                ),
              ),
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

    return Stack(
      key: const Key('table-screen'),
      children: <Widget>[
        Positioned.fill(
          child: TableLayout(
            topBar: topBar,
            seatHeight: OpponentSeat.heightDp(context),
            opponents: <OpponentSlotChild>[
              for (final p in placements)
                OpponentSlotChild(
                  slot: p.slot,
                  child: OpponentSeat(seat: p.seat),
                ),
            ],
            center: const TableCenter(),
            hand: _Hand(onCardTap: onCardTap),
            turnStrip: const TurnStrip(),
            turnStripHeight: turnStripHeightDp(context),
            actionBar: actionBar ?? ActionBar(onLeave: onLeave),
          ),
        ),
        Positioned.fill(child: TableSheets(onLeave: onLeave)),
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
    return HandZone(
      onCardTap: choosing
          ? (onCardTap ??
              ref.read(actionControllerProvider.notifier).selectSlot)
          : null,
      pendingSlot: slot,
    );
  }
}
