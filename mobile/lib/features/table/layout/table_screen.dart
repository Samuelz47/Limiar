/// Mesa (`docs/05` §4): liga o [TableLayout] ao `TableStore`. Só lê e exibe; os comandos
/// (`PlaceBet`, `HitOrStay`, `ChooseReveal`) são da barra de ações (M3-T8).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../../lobby/rooms.dart';
import '../state/table_store.dart';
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

  /// Barra de ações (M3-T8). Sem ela, a zona do polegar mostra só um painel vazio.
  final Widget? actionBar;

  /// Toque numa carta sua (escolha da revelada, M3-T8).
  final ValueChanged<int>? onCardTap;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final seating = ref.watch(tableSeatingProvider);
    final title = ref.watch(_tableTitleProvider);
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
            hand: HandZone(onCardTap: onCardTap),
            turnStrip: const TurnStrip(),
            turnStripHeight: turnStripHeightDp(context),
            actionBar: actionBar ?? const _ActionBarPlaceholder(),
          ),
        ),
        if (error != null)
          Positioned(
            left: grid.toDp(Spacing.s2),
            right: grid.toDp(Spacing.s2),
            top: MediaQuery.paddingOf(context).top + kMinTouchTargetDp,
            child: PixelPanel(
              style: PixelPanelStyle.danger,
              paddingAp: Spacing.s2,
              child: Text(
                error!,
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

/// Reserva da barra de ações até a M3-T8: um painel vazio do tamanho do slot.
class _ActionBarPlaceholder extends StatelessWidget {
  const _ActionBarPlaceholder();

  @override
  Widget build(BuildContext context) => const PixelPanel(
        style: PixelPanelStyle.sheet,
        child: SizedBox.expand(),
      );
}
