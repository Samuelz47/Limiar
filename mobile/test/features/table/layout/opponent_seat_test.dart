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

List<bool> _faces(int closed, int open) => <bool>[
      for (var i = 0; i < closed; i++) false,
      for (var i = 0; i < open; i++) true,
    ];

Rect _rect(MiniSlot s) => Rect.fromLTWH(
      s.left.toDouble(),
      s.top.toDouble(),
      CardSize.mini.widthAp.toDouble(),
      s.height.toDouble(),
    );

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
    test('0..3 fechadas × 0..26 à mostra: sem sobreposição e dentro do assento',
        () {
      for (var closed = 0; closed <= 3; closed++) {
        for (var open = 0; open <= 26; open++) {
          final faces = _faces(closed, open);
          final plan = MiniHandPlan.of(faces);
          final reason = '$closed fechadas, $open à mostra';
          expect(plan.slots, hasLength(faces.length), reason: reason);
          final hidden = <Rect>[];
          final shown = <Rect>[];
          for (var i = 0; i < faces.length; i++) {
            final slot = plan.slots[i];
            if (slot == null) continue;
            final r = _rect(slot);
            expect(r.left, greaterThanOrEqualTo(0), reason: reason);
            expect(
              r.right,
              lessThanOrEqualTo(TableGeometry.seatWidthAp),
              reason: reason,
            );
            (faces[i] ? shown : hidden).add(r);
          }
          expect(hidden, hasLength(closed), reason: reason);
          expect(shown.length + plan.overflow, open, reason: reason);
          for (final h in hidden) {
            for (final o in shown) {
              expect(h.overlaps(o), isFalse, reason: reason);
            }
          }
        }
      }
    });

    test('fechadas em cima (só o topo), à mostra embaixo (carta inteira)', () {
      final plan = MiniHandPlan.of(_faces(2, 1));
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
      final plan = MiniHandPlan.of(_faces(3, 0));
      for (final slot in plan.slots) {
        expect(slot!.top, 8);
        expect(slot.height, 20);
      }
    });

    test('grupo vazio não ocupa lugar', () {
      expect(MiniHandPlan.of(_faces(0, 2)).slots.map((s) => s!.top), [8, 8]);
      expect(MiniHandPlan.of(const <bool>[]).slots, isEmpty);
    });

    test('a ordem do snapshot manda: o grupo sai de faceUp, não da posição',
        () {
      final plan = MiniHandPlan.of(<bool>[true, false, true, false]);
      expect(plan.slots.map((s) => s!.top), [8, 0, 8, 0]);
    });

    test('mais de 5 à mostra: as 5 últimas e +k', () {
      final plan = MiniHandPlan.of(_faces(2, 9));
      expect(plan.overflow, 4);
      expect(plan.slots.sublist(2, 6), everyElement(isNull));
      expect(plan.slots.sublist(6), everyElement(isNotNull));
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
        for (var i = 0; i < 9; i++) _open(1),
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
      await pump(tester, cases['abertas']!);
      expect(find.byKey(const Key('opponent-overflow')), findsNothing);
      await pump(tester, cases['mistas_resumidas']!);
      expect(find.text('+4'), findsNWidgets(5));
    });

    testWidgets('leitor de tela diz os grupos e omite o vazio', (tester) async {
      final handle = tester.ensureSemantics();
      await pump(tester, cases['mistas_resumidas']!);
      expect(
        find.bySemanticsLabel(RegExp('2 fechadas, 9 à mostra')),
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
