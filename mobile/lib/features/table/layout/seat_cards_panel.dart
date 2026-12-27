/// Painel com todas as cartas de um oponente (`docs/05` §4.4, D-252; P-342), aberto pelo toque num
/// assento com `+k`. Só exibe o que o snapshot traz no [SeatDto]: nenhuma soma, total ou valor de
/// carta fechada (`AGENTS.md` §4, regras 1 e 3).
library;

import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../app/content_width.dart';
import '../../../app/theme/tokens.dart';
import '../../../app/theme/typography.dart';
import '../../../contracts/contracts.dart';
import '../../../core/pixel/pixel.dart';
import '../fx/card_choreography.dart' show isBestHandProvider;
import '../state/table_state.dart';
import '../state/table_store.dart';
import '../widgets/action_bar.dart';
import '../widgets/card_sprite.dart' show CardSprites;
import 'opponent_seat.dart';
import 'table_geometry.dart';

/// Chaves, para os testes.
abstract final class SeatCardsPanelKeys {
  static const Key panel = Key('seat-cards-panel');
  static const Key scrim = Key('seat-cards-scrim');
  static const Key close = Key('seat-cards-close');
  static Key card(int index) => Key('seat-cards-card-$index');
}

/// De quem e de qual mão são as cartas abertas: se qualquer um mudar, o painel fecha.
typedef SeatCardsTarget = ({
  String tableId,
  String? handId,
  int seat,
  String? playerId,
});

final openSeatCardsProvider = NotifierProvider<OpenSeatCards, SeatCardsTarget?>(
  OpenSeatCards.new,
);

class OpenSeatCards extends Notifier<SeatCardsTarget?> {
  @override
  SeatCardsTarget? build() {
    ref.listen(tableStoreProvider, (_, table) {
      final target = state;
      if (target != null && !_holds(target, table)) state = null;
    });
    return null;
  }

  void open(int seat) {
    final table = ref.read(tableStoreProvider);
    if (table == null) return;
    state = (
      tableId: table.tableId,
      handId: table.handId,
      seat: seat,
      playerId: table.seat(seat)?.playerId,
    );
  }

  void close() => state = null;

  /// Mesma mesa, mesma mão, o mesmo jogador no assento e ainda com cartas.
  static bool _holds(SeatCardsTarget target, TableState? table) {
    if (table == null ||
        table.tableId != target.tableId ||
        table.handId != target.handId) {
      return false;
    }
    final seat = table.seat(target.seat);
    return seat != null &&
        seat.status != SeatStatus.empty &&
        seat.playerId == target.playerId &&
        (seat.cards?.isNotEmpty ?? false);
  }
}

/// O painel (com véu) quando aberto; nada quando fechado.
///
/// O véu e o painel ficam entre a barra superior e a zona do polegar. Nessas duas faixas, um
/// [Listener] translúcido fecha o painel sem tirar o toque de quem está embaixo.
class SeatCardsPanelHost extends ConsumerWidget {
  const SeatCardsPanelHost({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final target = ref.watch(openSeatCardsProvider);
    if (target == null) return const SizedBox.shrink();
    final dto = ref.watch(seatProvider(target.seat));
    if (dto == null) return const SizedBox.shrink();

    final grid = PixelGrid.of(context);
    final padding = MediaQuery.paddingOf(context);
    final close = ref.read(openSeatCardsProvider.notifier).close;
    Widget passThrough() => Listener(
      behavior: HitTestBehavior.translucent,
      onPointerUp: (_) => close(),
    );

    return LayoutBuilder(
      builder: (context, box) {
        final r = TableGeometry.regions(
          size: box.biggest,
          padding: padding,
          grid: grid,
        );
        final top = r.topBar.bottom;
        final bottom = r.actions.top;
        return Stack(
          children: <Widget>[
            Positioned(
              left: 0,
              right: 0,
              top: 0,
              height: top,
              child: passThrough(),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: bottom,
              bottom: 0,
              child: passThrough(),
            ),
            Positioned(
              left: 0,
              right: 0,
              top: top,
              height: bottom - top,
              child: Stack(
                children: <Widget>[
                  Positioned.fill(
                    child: Semantics(
                      button: true,
                      label: 'Fechar as cartas',
                      onTap: close,
                      child: GestureDetector(
                        key: SeatCardsPanelKeys.scrim,
                        behavior: HitTestBehavior.opaque,
                        excludeFromSemantics: true,
                        onTap: close,
                        child: const ColoredBox(color: Color(0x99000000)),
                      ),
                    ),
                  ),
                  Positioned.fill(
                    child: Padding(
                      padding: EdgeInsets.all(grid.toDp(Spacing.s2)),
                      child: Center(
                        child: ConstrainedBox(
                          constraints: const BoxConstraints(
                            maxWidth: kMaxContentWidthDp,
                          ),
                          // o toque dentro do painel não chega ao véu
                          child: GestureDetector(
                            behavior: HitTestBehavior.opaque,
                            excludeFromSemantics: true,
                            onTap: () {},
                            child: _Panel(dto: dto, onClose: close),
                          ),
                        ),
                      ),
                    ),
                  ),
                ],
              ),
            ),
          ],
        );
      },
    );
  }
}

class _Panel extends ConsumerWidget {
  const _Panel({required this.dto, required this.onClose});

  final SeatDto dto;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final grid = PixelGrid.of(context);
    // As cartinhas do assento com o dobro do tamanho: a mesma grade, em escala inteira.
    final big = PixelGridData(
      artScale: grid.artScale * 2,
      devicePixelRatio: grid.devicePixelRatio,
    );
    final cards = dto.cards ?? const <CardDto>[];
    final brightness = seatCardsDimmed(dto.status) ? 0.55 : 1.0;
    final bestHand = ref.watch(isBestHandProvider(dto.seat));
    final name = dto.displayName ?? '';

    return Semantics(
      container: true,
      explicitChildNodes: true,
      liveRegion: true,
      label: 'Cartas de $name',
      child: PixelPanel(
        key: SeatCardsPanelKeys.panel,
        style: PixelPanelStyle.sheet,
        paddingAp: Spacing.s2,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: <Widget>[
            ExcludeSemantics(
              child: FittedBox(
                fit: BoxFit.scaleDown,
                child: Text(
                  name,
                  maxLines: 1,
                  style: LimiarText.title.copyWith(color: LimiarColors.text100),
                ),
              ),
            ),
            SizedBox(height: grid.toDp(Spacing.s2)),
            Flexible(
              // só rola numa tela mais baixa que as conferidas em teste
              child: SingleChildScrollView(
                padding: EdgeInsets.all(big.toDp(1)),
                child: PixelGrid(
                  data: big,
                  child: Wrap(
                    alignment: WrapAlignment.center,
                    spacing: big.toDp(2),
                    runSpacing: big.toDp(2),
                    children: <Widget>[
                      for (final i in seatCardOrder(SeatCards.planInput(cards)))
                        _card(
                          i,
                          SeatCards.faceValue(cards[i]),
                          brightness,
                          bestHand,
                        ),
                    ],
                  ),
                ),
              ),
            ),
            SizedBox(height: grid.toDp(Spacing.s2)),
            ActionButton(
              key: SeatCardsPanelKeys.close,
              label: 'FECHAR',
              onTap: onClose,
            ),
          ],
        ),
      ),
    );
  }

  Widget _card(int index, int? value, double brightness, bool bestHand) =>
      Semantics(
        key: SeatCardsPanelKeys.card(index),
        container: true,
        // o `PixelDigits` falaria o número de novo
        excludeSemantics: true,
        label: switch (value) {
          null => 'carta fechada',
          < 0 => 'carta −${-value}',
          _ => 'carta $value',
        },
        child: SeatCardTile(
          value: value,
          backSku: dto.cardBackSku ?? CardSprites.defaultBack,
          brightness: brightness,
          bestHand: bestHand,
        ),
      );
}
