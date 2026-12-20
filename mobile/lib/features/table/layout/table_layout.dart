/// Esqueleto da mesa (`docs/05` §4): posiciona barra superior, arco de oponentes, centro, mão e a
/// zona do polegar na tela, respeitando a safe area e a escala de texto. Não conhece estado de
/// jogo: recebe os filhos prontos (`TableScreen` liga o store).
library;

import 'package:flutter/widgets.dart';

import '../../../app/theme/tokens.dart';
import '../../../core/pixel/pixel.dart';
import '../../profile/equipped_store.dart' show TableThemeScope;
import '../background/felt_background.dart';
import '../fx/table_fx.dart';
import 'table_geometry.dart';

/// Chaves das regiões, para os testes localizarem as caixas.
abstract final class TableKeys {
  static const Key topBar = Key('table-zone-top-bar');
  static const Key opponents = Key('table-zone-opponents');
  static const Key center = Key('table-zone-center');
  static const Key hand = Key('table-zone-hand');
  static const Key actions = Key('table-zone-actions');

  /// Barra de ações (M3-T8 preenche): tudo abaixo da tira do turno.
  static const Key actionSlot = Key('table-action-slot');
  static const Key turnStrip = Key('table-turn-strip');

  /// Assento na posição [slot] do arco (1..5).
  static Key opponentSlot(int slot) => Key('table-opponent-slot-$slot');
}

/// Um oponente na posição [slot] (1..5) do arco.
final class OpponentSlotChild {
  const OpponentSlotChild({required this.slot, required this.child});

  final int slot;
  final Widget child;
}

class TableLayout extends StatelessWidget {
  const TableLayout({
    super.key,
    required this.topBar,
    required this.opponents,
    required this.seatHeight,
    required this.center,
    required this.hand,
    required this.turnStrip,
    required this.turnStripHeight,
    required this.actionBar,
  });

  final Widget topBar;
  final List<OpponentSlotChild> opponents;

  /// Altura natural de um assento de oponente em dp (inclui a escala de texto).
  final double seatHeight;
  final Widget center;
  final Widget hand;

  /// Texto do turno + timer, no alto da zona do polegar.
  final Widget turnStrip;
  final double turnStripHeight;

  /// Barra de ações (`docs/05` §4.1): ocupa o resto da zona do polegar. A M3-T8 coloca os botões.
  final Widget actionBar;

  @override
  Widget build(BuildContext context) {
    final grid = PixelGrid.of(context);
    final media = MediaQuery.of(context);
    return LayoutBuilder(
      builder: (context, box) {
        final size = box.biggest;
        final r = TableGeometry.regions(
          size: size,
          padding: media.padding,
          grid: grid,
        );
        final strip = turnStripHeightFor(r.actions.height);
        final stripRect = Rect.fromLTWH(
          r.actions.left,
          r.actions.top,
          r.actions.width,
          strip,
        );
        final slotRect = Rect.fromLTRB(
          r.actions.left + grid.toDp(Spacing.s2),
          stripRect.bottom,
          r.actions.right - grid.toDp(Spacing.s2),
          r.actions.bottom - grid.toDp(Spacing.s2),
        );
        final stack = Stack(
          clipBehavior: Clip.hardEdge,
          children: <Widget>[
            _fill(TableKeys.topBar, r.topBar, topBar),
            _fill(
              TableKeys.opponents,
              r.opponents,
              const SizedBox.expand(),
            ),
            for (final o in opponents) _seat(o, r.opponents, grid),
            _fill(TableKeys.center, r.center, center),
            _fill(TableKeys.hand, r.hand, hand),
            _fill(TableKeys.actions, r.actions, const SizedBox.expand()),
            _fill(TableKeys.turnStrip, stripRect, turnStrip),
            _fill(TableKeys.actionSlot, slotRect, actionBar),
          ],
        );
        // `uPulse` do juice (estouro, vitória), quando a mesa tem `TableFx` acima.
        final pulse = FxScope.maybeOf(context)?.pulse;
        final theme = TableThemeScope.of(context);
        if (pulse == null) return FeltBackground(theme: theme, child: stack);
        return ValueListenableBuilder<FeltPulse>(
          valueListenable: pulse,
          builder: (context, p, child) => FeltBackground(
            theme: theme,
            pulse: p.value.clamp(0.0, 1.0),
            pulseColor: p.color,
            child: child!,
          ),
          child: stack,
        );
      },
    );
  }

  /// A tira nunca passa de metade da zona do polegar (tela curtíssima).
  double turnStripHeightFor(double actionsHeight) =>
      turnStripHeight < actionsHeight / 2 ? turnStripHeight : actionsHeight / 2;

  Widget _fill(Key key, Rect rect, Widget child) => Positioned.fromRect(
        key: key,
        rect: rect,
        child: child,
      );

  Widget _seat(OpponentSlotChild o, Rect region, PixelGridData grid) {
    final rect = TableGeometry.slotRect(
      slot: o.slot,
      opponents: region,
      grid: grid,
      seatHeight: seatHeight,
    );
    return Positioned.fromRect(
      key: TableKeys.opponentSlot(o.slot),
      rect: rect,
      // Se a região for mais baixa que o assento (tela curta), o assento encolhe em vez de estourar.
      child: FittedBox(
        fit: BoxFit.scaleDown,
        alignment: Alignment.topCenter,
        child: o.child,
      ),
    );
  }
}
