import 'package:flutter/widgets.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/layout/table_clock.dart';
import 'package:limiar/features/table/layout/table_geometry.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/state/table_store.dart';
import 'package:limiar/features/table/widgets/card_widget.dart';

import '../../../support/table_harness.dart';

/// Cartas do oponente em dois grupos (`docs/05` §4.4; P-144).

/// [closed] fechadas e depois [values] à mostra; a primeira à mostra é a revelada.
List<MiniCard> _cards(int closed, List<int> values, {int revealedAt = 0}) =>
    <MiniCard>[
      for (var i = 0; i < closed; i++) (value: null, revealed: false),
      for (var i = 0; i < values.length; i++)
        (value: values[i], revealed: i == revealedAt),
    ];

Rect _rect(MiniSlot s) => Rect.fromLTWH(
      s.left.toDouble(),
      s.top.toDouble(),
      s.width.toDouble(),
      s.height.toDouble(),
    );

/// O que precisa ficar descoberto: na mini, o selo do canto (a 1 ap da borda, sem a margem
/// direita); a ficha inteira.
Rect _valueRect(MiniSlot s, int value) => s.chip
    ? _rect(s)
    : Rect.fromLTWH(
        s.left + 1.0,
        s.top + 1.0,
        cornerWidthAp(value) - 1.0,
        9,
      );

/// Valores de teste: tudo positivo, tudo −1, −1 alternado e um baralho misto.
List<List<int>> _valueSets(int n) => <List<int>>[
      List<int>.filled(n, 7),
      List<int>.filled(n, -1),
      <int>[for (var i = 0; i < n; i++) i.isEven ? -1 : 4],
      <int>[
        for (var i = 0; i < n; i++) const [5, 1, 2, -1, 3, 6, 1][i % 7],
      ],
    ];

const _hidden = HiddenCardDto();
PublicCardDto _open(int v, [CardOrigin origin = CardOrigin.hit]) =>
    PublicCardDto(value: v, origin: origin);

/// Troca as cartas (e o estado) do assento [seat].
TableState _withCards(
  TableState base,
  int seat,
  List<CardDto> cards, {
  SeatStatus? status,
}) {
  final seats = List<SeatDto>.of(base.view.seats);
  seats[seat] = seats[seat].copyWith(cards: cards, status: status);
  return base.copyWith(view: base.view.copyWith(seats: seats));
}

/// Todos os oponentes (você é o assento 3) com as mesmas [cards].
TableState _allSeats(List<CardDto> cards, {SeatStatus? status}) {
  var s = withPlayers(hitOrStayState(), 6);
  for (final seat in <int>[0, 1, 2, 4, 5]) {
    s = _withCards(s, seat, cards, status: status ?? SeatStatus.active);
  }
  return s;
}

class _Store extends TableStore {
  _Store(this.initial);

  final TableState initial;

  @override
  TableState? build() => initial;

  void show(TableState next) => state = next;
}

void main() {
  group('MiniHandPlan', () {
    test(
      '0..3 fechadas × 0..26 à mostra: todo valor visível inteiro, revelada sempre visível',
      () {
        for (var closed = 0; closed <= 3; closed++) {
          for (var open = 0; open <= 26; open++) {
            for (final values in _valueSets(open)) {
              for (final revealedAt in <int>{0, open ~/ 2, open - 1}) {
                if (open > 0 && revealedAt < 0) continue;
                final cards = _cards(closed, values, revealedAt: revealedAt);
                final plan = MiniHandPlan.of(cards);
                final reason = '$closed + $values (revelada $revealedAt)';
                final placed = <(int, MiniSlot)>[
                  for (var i = 0; i < cards.length; i++)
                    if (plan.slots[i] case final slot?) (i, slot),
                ];
                final all = <MiniSlot>[
                  for (final (_, slot) in placed) slot,
                  if (plan.overflowSlot case final slot?) slot,
                ];
                for (final slot in all) {
                  final r = _rect(slot);
                  expect(r.left, greaterThanOrEqualTo(0), reason: reason);
                  expect(
                    r.right,
                    lessThanOrEqualTo(TableGeometry.seatWidthAp),
                    reason: reason,
                  );
                  expect(
                    r.bottom,
                    lessThanOrEqualTo(SeatMetrics.cardsHeightAp),
                    reason: reason,
                  );
                }
                final shownOpen = placed.where((p) => p.$1 >= closed).toList();
                expect(
                  placed.length - shownOpen.length,
                  closed,
                  reason: reason,
                );
                expect(shownOpen.length + plan.overflow, open, reason: reason);
                if (open > 0) {
                  expect(
                    plan.slots[closed + revealedAt],
                    isNotNull,
                    reason: reason,
                  );
                }
                for (var k = 0; k < shownOpen.length; k++) {
                  final (i, slot) = shownOpen[k];
                  final value = _valueRect(slot, cards[i].value!);
                  // nada pintado depois cobre o valor
                  for (final (_, later) in shownOpen.skip(k + 1)) {
                    expect(
                      value.overlaps(_rect(later)),
                      isFalse,
                      reason: reason,
                    );
                  }
                  if (plan.overflowSlot case final extra?) {
                    expect(
                      value.overlaps(_rect(extra)),
                      isFalse,
                      reason: reason,
                    );
                  }
                  for (final (_, h) in placed.take(closed)) {
                    expect(
                      _rect(h).overlaps(_rect(slot)),
                      isFalse,
                      reason: reason,
                    );
                  }
                }
              }
            }
          }
        }
      },
    );

    test('fechadas em cima (só o topo), à mostra embaixo (carta inteira)', () {
      final plan = MiniHandPlan.of(_cards(2, <int>[5]));
      expect(plan.slots[0]!.top, 0);
      expect(plan.slots[0]!.height, 6);
      expect(plan.slots[2]!.top, 8);
      expect(plan.slots[2]!.height, 20);
      // as duas fechadas não se tocam
      expect(
        plan.slots[1]!.left - plan.slots[0]!.left,
        greaterThanOrEqualTo(14),
      );
    });

    test('sem à mostra, as fechadas aparecem inteiras na linha de baixo', () {
      for (final slot in MiniHandPlan.of(_cards(3, <int>[])).slots) {
        expect(slot!.top, 8);
        expect(slot.height, 20);
      }
    });

    test('grupo vazio não ocupa lugar', () {
      expect(
        MiniHandPlan.of(_cards(0, <int>[2, 3])).slots.map((s) => s!.top),
        <int>[8, 8],
      );
      expect(MiniHandPlan.of(const <MiniCard>[]).slots, isEmpty);
    });

    test('minis enquanto os valores cabem; depois, fichas', () {
      bool chips(List<int> values) =>
          MiniHandPlan.of(_cards(0, values)).slots.any((s) => s!.chip);
      expect(chips(<int>[5, 1, 2]), isFalse);
      expect(chips(<int>[-1, 7, 2]), isFalse);
      expect(chips(<int>[5, 1, 2, 3]), isTrue);
      expect(chips(<int>[-1, -1, 2]), isTrue);
    });

    test('até 8 positivas aparecem todas; a 9ª resume as mais antigas', () {
      expect(MiniHandPlan.of(_cards(2, List<int>.filled(8, 1))).overflow, 0);
      final plan = MiniHandPlan.of(_cards(2, List<int>.filled(9, 1)));
      expect(plan.overflow, greaterThan(0));
      // a revelada (a 1ª à mostra) fica; somem as seguintes
      expect(plan.slots[2], isNotNull);
      expect(plan.slots[3], isNull);
    });
    test('nunca mostra menos que 5 cartas, com até 7 "−1" no baralho', () {
      for (var open = 1; open <= 14; open++) {
        for (var mask = 0; mask < (1 << open); mask++) {
          final minus = mask.toRadixString(2).replaceAll('0', '').length;
          if (minus > 7) continue;
          final plan = MiniHandPlan.of(<MiniCard>[
            for (var i = 0; i < open; i++)
              (value: mask & (1 << i) != 0 ? -1 : 3, revealed: i == 0),
          ]);
          expect(
            open - plan.overflow,
            greaterThanOrEqualTo(open < 5 ? open : 5),
            reason: '$open à mostra, máscara $mask',
          );
        }
      }
    });
  });

  group('assento', () {
    setUpAll(loadAppFonts);

    Future<void> pump(
      WidgetTester tester,
      TableState s, {
      double textScale = 1,
    }) async {
      useScreen(
        tester,
        logical: const Size(360, 640),
        dpr: 2,
        safe: const EdgeInsets.only(top: 24),
        textScale: textScale,
      );
      // desmonta antes: o `ProviderScope` não troca o override de um já montado
      await tester.pumpWidget(const SizedBox.shrink());
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(tester.takeException(), isNull);
    }

    final cases = <String, TableState>{
      'fechadas': _allSeats(<CardDto>[_hidden, _hidden, _hidden]),
      'abertas': _allSeats(<CardDto>[
        _open(5, CardOrigin.showdown),
        _open(2, CardOrigin.reveal),
        _open(3, CardOrigin.showdown),
        _open(-1),
      ]),
      'mistas_mesa_cheia': _allSeats(<CardDto>[
        _hidden,
        _hidden,
        _open(5, CardOrigin.reveal),
        _open(1),
        _open(-1),
        _open(7),
        _open(2),
        _open(3),
      ]),
      'mistas_resumidas': _allSeats(<CardDto>[
        _hidden,
        _hidden,
        _open(5, CardOrigin.reveal),
        for (var i = 0; i < 10; i++) _open(i.isEven ? 1 : -1),
      ]),
      'desistido': _allSeats(
        <CardDto>[_hidden, _hidden, _open(4, CardOrigin.reveal)],
        status: SeatStatus.folded,
      ),
    };

    for (final entry in cases.entries) {
      for (final textScale in <double>[1, 1.3]) {
        final scale = textScale == 1 ? '1_0' : '1_3';
        testWidgets('golden ${entry.key}, texto $textScale', (tester) async {
          await pump(tester, entry.value, textScale: textScale);
          await expectLater(
            find.byKey(const Key('table-screen')),
            matchesGoldenFile('goldens/t26_${entry.key}_texto$scale.png'),
          );
        });
      }
    }

    testWidgets('+k só quando não cabem', (tester) async {
      await pump(tester, cases['mistas_mesa_cheia']!);
      expect(find.byKey(const Key('opponent-overflow')), findsNothing);
      await pump(tester, cases['mistas_resumidas']!);
      expect(find.byKey(const Key('opponent-overflow')), findsNWidgets(5));
    });

    testWidgets('leitor de tela diz os grupos e omite o vazio', (tester) async {
      final handle = tester.ensureSemantics();
      await pump(tester, cases['mistas_resumidas']!);
      expect(
        find.bySemanticsLabel(RegExp('2 fechadas, 11 à mostra')),
        findsNWidgets(5),
      );
      await pump(tester, cases['fechadas']!);
      expect(find.bySemanticsLabel(RegExp('3 fechadas')), findsNWidgets(5));
      expect(find.bySemanticsLabel(RegExp('à mostra')), findsNothing);
      handle.dispose();
    });

    testWidgets('a carta que abre no showdown mantém o estado (flip)',
        (tester) async {
      final closed = _withCards(
        hitOrStayState(),
        0,
        <CardDto>[_hidden, _open(2, CardOrigin.reveal)],
      );
      final store = _Store(closed);
      useScreen(tester, logical: const Size(360, 640), dpr: 2);
      await tester.pumpWidget(
        ProviderScope(
          overrides: [
            tableStoreProvider.overrideWith(() => store),
            serverClockProvider.overrideWithValue(clockFor(closed)),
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
      await settleImages(tester);
      final card = find.descendant(
        of: find.byKey(const ValueKey<String>('opponent-0')),
        matching: find.byType(CardWidget),
      );
      final before = tester.state(card.first);
      final open = _withCards(
        hitOrStayState(),
        0,
        <CardDto>[
          _open(6, CardOrigin.showdown),
          _open(2, CardOrigin.reveal),
        ],
      );
      store.show(open);
      await tester.pump();
      expect(tester.widget<CardWidget>(card.first).value, 6);
      expect(identical(tester.state(card.first), before), isTrue);
      await tester.pumpAndSettle();
    });
  });
}
