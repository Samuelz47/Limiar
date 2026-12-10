import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../../support/fx_fakes.dart';
import '../../../support/table_harness.dart';

/// Store que deixa o teste trocar o estado (o app aplica eventos pelo `reduceTable`).
class _SettableStore extends TableStore {
  _SettableStore(this.initial);

  final TableState? initial;

  @override
  TableState? build() => initial;

  void put(TableState s) => state = s;
}

/// (antes, depois) do primeiro evento do tipo [type] com pelo menos [minSeats] assentos.
({TableState before, TableState after, EventEnvelope event})? _pair(
  String type,
  int Function(ServerEventPayload) seats,
  int minSeats,
) {
  for (final name in fixtureNames()) {
    TableState? s;
    for (final e in fixtureEvents(name)) {
      final before = s;
      s = reduceTable(s, e);
      if (before != null &&
          s != null &&
          e.type == type &&
          seats(e.payload) >= minSeats) {
        return (before: before, after: s, event: e);
      }
    }
  }
  return null;
}

void main() {
  testWidgets(
    'showdown: as cartas fechadas dos oponentes viram em sequência (120 ms por assento)',
    (tester) async {
      final pair = _pair(
        'ShowdownRevealed',
        (p) => (p as ShowdownRevealedPayload).hands.length,
        3,
      );
      expect(pair, isNotNull, reason: 'fixture com showdown de 3+ mãos');
      useScreen(tester, logical: const Size(360, 640), dpr: 2);

      final store = _SettableStore(pair!.before);
      final clock = ServerClock(localNow: () => 0);
      await tester.pumpWidget(
        ProviderScope(
          overrides: [
            tableStoreProvider.overrideWith(() => store),
            serverClockProvider.overrideWithValue(clock),
          ],
          child: Directionality(
            textDirection: TextDirection.ltr,
            child: Builder(
              builder: (context) => MediaQuery.fromView(
                view: View.of(context),
                child: const PixelGrid(child: TableScreen()),
              ),
            ),
          ),
        ),
      );
      await tester.pump();

      final payload = pair.event.payload as ShowdownRevealedPayload;
      final you = pair.after.yourSeat;
      final n = pair.after.view.seats.length;
      final opponents = <int>[
        for (final h in payload.hands)
          if (h.seat != you) h.seat,
      ]..sort(
          (a, b) => ((a - you + n) % n).compareTo((b - you + n) % n),
        );
      expect(opponents.length, greaterThanOrEqualTo(2));

      // as cartas que estavam fechadas e agora têm face, por assento
      Iterable<CardWidgetState> flipping(int seat) => tester
          .stateList<CardWidgetState>(
            find.descendant(
              of: find.byKey(ValueKey<String>('opponent-$seat')),
              matching: find.byType(CardWidget),
            ),
          )
          .where((s) => s.debugShownValue == null);

      store.put(pair.after);
      await tester.pump(); // reconstrói com os valores novos; os timers começam

      // 130 ms: o 1º assento já passou da metade do flip (90 ms) e o 2º (120 ms) ainda não
      await tester.pump(const Duration(milliseconds: 1));
      await tester.pump(const Duration(milliseconds: 130));
      expect(
        flipping(opponents[0]),
        isEmpty,
        reason: 'o 1º assento virou sem esperar',
      );
      expect(
        flipping(opponents[1]),
        isNotEmpty,
        reason: 'o 2º espera os 120 ms',
      );

      await tester.pumpAndSettle();
      for (final seat in opponents) {
        expect(flipping(seat), isEmpty, reason: 'assento $seat terminou');
      }
    },
  );
}
