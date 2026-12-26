import 'dart:math' as math;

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

import '../../../support/table_harness.dart';

/// Cartas do oponente: cartinhas com o número e o verso equipado nas fechadas (`docs/05` §4.4; P-144).

/// [closed] fechadas, a revelada ([values] vazio = sem ela) e o resto comprado; [opened] iniciais
/// abertas no showdown.
List<SeatCard> _cards(
  int closed,
  List<int> values, {
  List<int> opened = const <int>[],
}) => <SeatCard>[
  for (var i = 0; i < closed; i++) (value: null, origin: null),
  for (final v in opened) (value: v, origin: CardOrigin.showdown),
  for (var i = 0; i < values.length; i++)
    (value: values[i], origin: i == 0 ? CardOrigin.reveal : CardOrigin.hit),
];

Rect _rect(SeatCardSlot s) => Rect.fromLTWH(
  s.left.toDouble(),
  s.top.toDouble(),
  s.width.toDouble(),
  kSeatCardHeightAp.toDouble(),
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

/// Confere o plano: tudo dentro do assento, nada sobre nada, a conta fecha e as iniciais ficam.
void _check(List<SeatCard> cards) {
  final plan = SeatCardsPlan.of(cards);
  final reason = '$cards';
  expect(plan.slots.length, cards.length, reason: reason);
  final placed = <(bool, Rect)>[
    for (var i = 0; i < cards.length; i++)
      if (plan.slots[i] case final slot?) (cards[i].value == null, _rect(slot)),
    if (plan.overflowSlot case final slot?) (false, _rect(slot)),
  ];
  for (var i = 0; i < placed.length; i++) {
    final (closed, r) = placed[i];
    expect(r.left, greaterThanOrEqualTo(0), reason: reason);
    expect(
      r.right,
      lessThanOrEqualTo(TableGeometry.seatWidthAp),
      reason: reason,
    );
    expect(r.top, greaterThanOrEqualTo(0), reason: reason);
    expect(
      r.bottom,
      lessThanOrEqualTo(SeatMetrics.cardsHeightAp),
      reason: reason,
    );
    for (final (otherClosed, other) in placed.skip(i + 1)) {
      // só um verso pode se encaixar em outro, e sobram 3 ap dele
      if (closed && otherClosed) {
        expect((other.left - r.left).abs(), greaterThanOrEqualTo(3));
      } else {
        expect(r.overlaps(other), isFalse, reason: reason);
      }
    }
  }
  expect(
    plan.slots.where((s) => s == null).length,
    plan.overflow,
    reason: reason,
  );
  for (var i = 0; i < cards.length; i++) {
    if (cards[i].origin != CardOrigin.hit) {
      expect(plan.slots[i], isNotNull, reason: 'inicial $i some: $reason');
    }
  }
}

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

/// O mesmo assento com o verso [sku] (o `copyWith` não troca cosmético).
SeatDto _withBack(SeatDto o, String sku) => SeatDto(
  seat: o.seat,
  status: o.status,
  playerId: o.playerId,
  displayName: o.displayName,
  avatarSku: o.avatarSku,
  cardBackSku: sku,
  stack: o.stack,
  roundContrib: o.roundContrib,
  handContrib: o.handContrib,
  afkStrikes: o.afkStrikes,
  isYou: o.isYou,
  cards: o.cards,
);

/// Todos os oponentes (você é o assento 3) com as mesmas [cards].
TableState _allSeats(List<CardDto> cards, {SeatStatus? status}) {
  var s = withPlayers(hitOrStayState(), 6);
  for (final seat in <int>[0, 1, 2, 4, 5]) {
    s = _withCards(s, seat, cards, status: status ?? SeatStatus.active);
  }
  return s;
}

/// Telas de referência do MOB-03.
const _screens = <(String, Size, double, EdgeInsets, double)>[
  ('360x640_texto1_0', Size(360, 640), 2, EdgeInsets.only(top: 24), 1),
  ('360x640_texto1_3', Size(360, 640), 2, EdgeInsets.only(top: 24), 1.3),
  (
    '430x932_texto1_0',
    Size(430, 932),
    3,
    EdgeInsets.only(top: 47, bottom: 34),
    1,
  ),
  (
    '430x932_texto1_3',
    Size(430, 932),
    3,
    EdgeInsets.only(top: 47, bottom: 34),
    1.3,
  ),
];

/// Showdown premiado (fixture 04): todos abriram, menos o assento 1, que desistiu.
TableState _showdown() {
  var s = withPlayers(stateAfter('04-aposta-call-compra', 43), 6);
  for (final seat in <int>[0, 2, 4, 5]) {
    s = _withCards(s, seat, <CardDto>[
      _open(2, CardOrigin.showdown),
      _open(4, CardOrigin.reveal),
      _open(seat == 5 ? -1 : 3, CardOrigin.showdown),
      _open(1),
      if (seat != 4) _open(-1),
    ], status: SeatStatus.active);
  }
  return _withCards(s, 1, <CardDto>[
    _hidden,
    _open(1, CardOrigin.reveal),
    _hidden,
  ], status: SeatStatus.folded);
}

class _Store extends TableStore {
  _Store(this.initial);

  final TableState initial;

  @override
  TableState? build() => initial;

  void show(TableState next) => state = next;
}

void main() {
  group('SeatCardsPlan', () {
    test(
      '0..3 fechadas × 0..24 à mostra: todo valor inteiro, iniciais visíveis',
      () {
        for (var closed = 0; closed <= 3; closed++) {
          for (var open = 0; open <= 24; open++) {
            for (final values in _valueSets(open)) {
              _check(_cards(closed, values));
            }
          }
        }
      },
    );

    test('showdown: 2 abertas + a revelada + 0..23 compradas', () {
      for (var bought = 0; bought <= 23; bought++) {
        for (final values in _valueSets(bought + 1)) {
          for (final opened in const <List<int>>[
            <int>[7, 3],
            <int>[-1, 3],
            <int>[-1, -1],
          ]) {
            _check(_cards(0, values, opened: opened));
          }
        }
      }
    });

    test(
      'ordem na tela: revelada, fechadas, compradas; uma fileira se couber',
      () {
        // no snapshot a revelada está no meio das fechadas
        final plan = SeatCardsPlan.of(const <SeatCard>[
          (value: null, origin: null),
          (value: 5, origin: CardOrigin.reveal),
          (value: null, origin: null),
          (value: -1, origin: CardOrigin.hit),
        ]);
        final lefts = plan.slots.map((s) => s!.left).toList();
        expect(lefts[1], lessThan(lefts[0]));
        expect(lefts[0], lessThan(lefts[2]));
        expect(lefts[2], lessThan(lefts[3]));
        expect(plan.slots.map((s) => s!.top).toSet(), <int>{5});
      },
    );

    test('a fileira única fica abaixo do avatar e do anel', () {
      expect(
        SeatMetrics.cardsTopAp + kSeatCardRowAp ~/ 2,
        greaterThan(SeatMetrics.ringAp),
      );
    });

    test('sem caber numa fileira, as compradas descem', () {
      final plan = SeatCardsPlan.of(_cards(2, <int>[3, -1, -1, -1]));
      expect(plan.slots.map((s) => s!.top), <int>[0, 0, 0, 10, 10, 10]);
    });

    test('`+k` resume as compradas mais antigas', () {
      final plan = SeatCardsPlan.of(_cards(2, List<int>.filled(12, 1)));
      expect(plan.overflow, 7);
      final bought = plan.slots.skip(3).toList();
      expect(bought.take(plan.overflow), everyElement(isNull));
      expect(bought.skip(plan.overflow), everyElement(isNotNull));
    });

    test('mínimo à mostra com 2 fechadas, até 14 abertas e até 7 "−1"', () {
      var least = 99;
      var leastHuge = 99;
      var leastPositive = 99;
      for (var open = 1; open <= 14; open++) {
        for (var mask = 0; mask < (1 << open); mask++) {
          final minus = mask.toRadixString(2).replaceAll('0', '').length;
          if (minus > 7) continue;
          final plan = SeatCardsPlan.of(
            _cards(2, <int>[
              for (var i = 0; i < open; i++) mask & (1 << i) != 0 ? -1 : 3,
            ]),
          );
          if (plan.overflow > 0) {
            expect(open, greaterThan(5), reason: 'até 5 à mostra nada some');
            if (plan.overflow < 10) {
              least = math.min(least, open - plan.overflow);
            } else {
              leastHuge = math.min(leastHuge, open - plan.overflow);
            }
            if (minus == 0) leastPositive = open - plan.overflow;
          }
        }
      }
      expect(leastPositive, 5);
      expect(least, 4);
      // `+k` de dois dígitos: só a partir de 12 à mostra
      expect(leastHuge, 2);
    });
  });

  group('assento', () {
    setUpAll(loadAppFonts);

    Future<void> pump(
      WidgetTester tester,
      TableState s, {
      Size size = const Size(360, 640),
      double dpr = 2,
      EdgeInsets safe = const EdgeInsets.only(top: 24),
      double textScale = 1,
    }) async {
      useScreen(
        tester,
        logical: size,
        dpr: dpr,
        safe: safe,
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
      'comum': _allSeats(<CardDto>[
        _hidden,
        _open(5, CardOrigin.reveal),
        _hidden,
        _open(1),
        _open(-1),
      ]),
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
      'desistido': _allSeats(<CardDto>[
        _hidden,
        _hidden,
        _open(4, CardOrigin.reveal),
      ], status: SeatStatus.folded),
    };

    for (final entry in cases.entries) {
      for (final (name, size, dpr, safe, textScale) in _screens) {
        testWidgets('golden ${entry.key}, $name', (tester) async {
          await pump(
            tester,
            entry.value,
            size: size,
            dpr: dpr,
            safe: safe,
            textScale: textScale,
          );
          await expectLater(
            find.byKey(const Key('table-screen')),
            matchesGoldenFile('goldens/t26_${entry.key}_$name.png'),
          );
        });
      }
    }

    testWidgets('golden showdown, com a melhor mão', (tester) async {
      await pump(tester, _showdown());
      await expectLater(
        find.byKey(const Key('table-screen')),
        matchesGoldenFile('goldens/t26_showdown_360x640_texto1_0.png'),
      );
    });

    testWidgets('mostra só os valores das cartas à mostra, nunca o total', (
      tester,
    ) async {
      await pump(tester, cases['comum']!);
      for (final seat in <int>[0, 1, 2, 4, 5]) {
        final digits =
            tester
                .widgetList<PixelDigits>(
                  find.descendant(
                    of: find.descendant(
                      of: find.byKey(ValueKey<String>('opponent-$seat')),
                      matching: find.byType(SeatCards),
                    ),
                    matching: find.byType(PixelDigits),
                  ),
                )
                .map((d) => d.text)
                .toList()
              ..sort();
        expect(digits, <String>['1', '1', '5'], reason: 'assento $seat');
      }
      expect(find.byType(SeatCardTile), findsNWidgets(25));
    });

    testWidgets(
      'a fechada mostra o verso equipado; SKU sem sprite não quebra',
      (tester) async {
        final base = _allSeats(<CardDto>[_hidden, _open(5, CardOrigin.reveal)]);
        final seats = List<SeatDto>.of(base.view.seats);
        const skus = <int, String>{
          0: 'back_plain',
          1: 'back_waves',
          2: 'back_matte_gold',
          4: 'back_constellation',
          5: 'back_do_futuro',
        };
        skus.forEach((i, sku) => seats[i] = _withBack(seats[i], sku));
        await pump(
          tester,
          base.copyWith(view: base.view.copyWith(seats: seats)),
        );
        skus.forEach((i, sku) {
          final image = find.descendant(
            of: find.descendant(
              of: find.byKey(ValueKey<String>('opponent-$i')),
              matching: find.byType(SeatCards),
            ),
            matching: find.byType(Image),
          );
          if (sku == 'back_do_futuro') {
            expect(image, findsNothing);
          } else {
            expect(
              (tester.widget<Image>(image).image as AssetImage).assetName,
              'assets/sprites/backs/${sku}_mini.png',
            );
          }
        });
        await expectLater(
          find.byKey(const Key('table-screen')),
          matchesGoldenFile('goldens/t26_versos_360x640_texto1_0.png'),
        );
      },
    );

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

    testWidgets('showdown: o verso fecha, troca no meio e o número abre', (
      tester,
    ) async {
      final closed = _withCards(hitOrStayState(), 0, <CardDto>[
        _hidden,
        _open(2, CardOrigin.reveal),
      ]);
      final store = _Store(closed);
      await _pumpStore(tester, store, closed);
      SeatCardsState seat() => tester.state(
        find.descendant(
          of: find.byKey(const ValueKey<String>('opponent-0')),
          matching: find.byType(SeatCards),
        ),
      );
      expect(seat().debugClosed, 1);
      store.show(
        _withCards(closed, 0, <CardDto>[
          _open(6, CardOrigin.showdown),
          _open(2, CardOrigin.reveal),
        ]),
      );
      await tester.pump();
      await tester.pump(const Duration(milliseconds: 45));
      expect(seat().debugClosed, 1, reason: 'ainda fechando');
      expect(seat().debugTurning, isTrue);
      await tester.pumpAndSettle();
      expect(seat().debugClosed, 0);
      expect(seat().debugTurning, isFalse);
    });

    testWidgets(
      'mão nova no meio do giro: volta a fechada, sem o valor antigo',
      (tester) async {
        final closed = _withCards(hitOrStayState(), 0, <CardDto>[
          _hidden,
          _hidden,
          _hidden,
        ]);
        final store = _Store(closed);
        await _pumpStore(tester, store, closed);
        store.show(
          _withCards(closed, 0, <CardDto>[
            _hidden,
            _open(6, CardOrigin.reveal),
            _hidden,
          ]),
        );
        await tester.pump();
        await tester.pump(const Duration(milliseconds: 45));
        store.show(_withCards(closed, 0, <CardDto>[_hidden, _hidden, _hidden]));
        await tester.pumpAndSettle();
        final seat = find.byKey(const ValueKey<String>('opponent-0'));
        final state = tester.state<SeatCardsState>(
          find.descendant(of: seat, matching: find.byType(SeatCards)),
        );
        expect(state.debugClosed, 3);
        expect(state.debugTurning, isFalse);
      },
    );
  });
}

Future<void> _pumpStore(
  WidgetTester tester,
  _Store store,
  TableState initial,
) async {
  useScreen(tester, logical: const Size(360, 640), dpr: 2);
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        tableStoreProvider.overrideWith(() => store),
        serverClockProvider.overrideWithValue(clockFor(initial)),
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
}
