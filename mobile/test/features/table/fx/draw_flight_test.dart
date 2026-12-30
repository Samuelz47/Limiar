import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/fx/draw_flight.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/layout/table_center.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';

import '../../../support/table_harness.dart';

class _Store extends TableStore {
  _Store(this.initial);

  final TableState initial;

  @override
  TableState? build() => initial;

  void show(TableState next) => state = next;
}

/// A mão de [s] com só as [n] primeiras cartas.
TableState _hand(TableState s, int n) {
  final seats = List<SeatDto>.of(s.view.seats);
  final you = s.yourSeat;
  seats[you] = seats[you].copyWith(cards: seats[you].cards!.take(n).toList());
  return s.copyWith(view: s.view.copyWith(seats: seats));
}

void main() {
  setUpAll(loadAppFonts);

  Future<_Store> pump(
    WidgetTester tester,
    TableState s, {
    bool reduce = false,
  }) async {
    useScreen(tester, logical: const Size(360, 640), dpr: 2);
    final store = _Store(s);
    await tester.pumpWidget(
      ProviderScope(
        overrides: [
          tableStoreProvider.overrideWith(() => store),
          serverClockProvider.overrideWithValue(clockFor(s)),
        ],
        child: Directionality(
          textDirection: TextDirection.ltr,
          child: Builder(
            builder: (context) => MediaQuery(
              data: MediaQueryData.fromView(View.of(context))
                  .copyWith(disableAnimations: reduce),
              child: const PixelGrid(child: TableScreen()),
            ),
          ),
        ),
      ),
    );
    await settleImages(tester);
    return store;
  }

  DrawFlightState flight(WidgetTester tester, int card) => tester.state(
    find.descendant(
      of: find.byKey(cardTouchKey(card)),
      matching: find.byType(DrawFlight),
    ),
  );

  testWidgets('a comprada voa do baralho e pousa; as outras não voam', (
    tester,
  ) async {
    final full = hitOrStayState();
    final store = await pump(tester, _hand(full, 3));
    for (var i = 0; i < 3; i++) {
      expect(flight(tester, i).flying, isFalse, reason: 'snapshot não voa');
    }
    store.show(full);
    await tester.pump();
    await tester.pump();
    expect(flight(tester, 3).flying, isTrue);
    expect(flight(tester, 0).flying, isFalse);
    // no começo do voo o verso está sobre o baralho
    await tester.pump(const Duration(milliseconds: 1));
    final back = find.descendant(
      of: find.descendant(
        of: find.byKey(cardTouchKey(3)),
        matching: find.byType(DrawFlight),
      ),
      matching: find.byType(Image),
    );
    final deck = tester.getCenter(
      find.descendant(of: find.byType(DeckStack), matching: find.byType(Image)),
    );
    expect((tester.getCenter(back.last) - deck).distance, lessThan(12));
    await tester.pumpAndSettle();
    expect(flight(tester, 3).flying, isFalse);
    final target = tester.getCenter(find.byKey(cardTouchKey(3)));
    expect((tester.getCenter(back.last) - target).distance, lessThan(2));
  });

  testWidgets('"Reduzir movimento": a carta aparece no lugar, sem voo', (
    tester,
  ) async {
    final full = hitOrStayState();
    final store = await pump(tester, _hand(full, 3), reduce: true);
    store.show(full);
    await tester.pump();
    await tester.pump();
    expect(flight(tester, 3).flying, isFalse);
    await tester.pumpAndSettle();
  });

  testWidgets('a carta fechada do oponente voa sem número nenhum', (
    tester,
  ) async {
    TableState withCards(TableState s, List<CardDto> cards) {
      final seats = List<SeatDto>.of(s.view.seats);
      seats[0] = seats[0].copyWith(cards: cards);
      return s.copyWith(view: s.view.copyWith(seats: seats));
    }

    const closed = HiddenCardDto();
    final base = hitOrStayState();
    final store = await pump(tester, withCards(base, const [closed]));
    final cards = find.descendant(
      of: find.byKey(const ValueKey<String>('opponent-0')),
      matching: find.byType(SeatCards),
    );
    void onlyBacks(int n) {
      expect(tester.state<SeatCardsState>(cards).debugClosed, n);
      expect(
        find.descendant(of: cards, matching: find.byType(PixelDigits)),
        findsNothing,
      );
    }

    onlyBacks(1);
    store.show(withCards(base, const [closed, closed]));
    await tester.pump();
    await tester.pump();
    final flying = tester
        .stateList<DrawFlightState>(
          find.descendant(of: cards, matching: find.byType(DrawFlight)),
        )
        .where((f) => f.flying);
    expect(flying, hasLength(1));
    for (var i = 0; i < 7; i++) {
      onlyBacks(2);
      await tester.pump(const Duration(milliseconds: 90));
    }
    await tester.pumpAndSettle();
    onlyBacks(2);
  });
}
