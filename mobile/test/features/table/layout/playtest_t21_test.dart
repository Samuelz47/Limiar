import 'dart:io';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/app/theme/tokens.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/pixel/pixel.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/fx/seat_prizes.dart';
import 'package:limiar/features/table/layout/hand_fan.dart';
import 'package:limiar/features/table/layout/seat_tags.dart';
import 'package:limiar/features/table/layout/table_geometry.dart';
import 'package:limiar/features/table/layout/table_layout.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/layout/timer_ring.dart';
import 'package:limiar/features/table/layout/turn_strip.dart';
import 'package:limiar/features/table/state/table_reducer.dart' show TablePhases;
import 'package:limiar/features/table/state/table_state.dart';
import 'package:limiar/features/table/widgets/leave_confirm.dart';

import '../../../support/action_harness.dart';
import '../../../support/table_harness.dart';

/// M4-T21 (`docs/05` §4.4, D-049): ajustes de mesa do playtest da M3-T15 (P-52, P-54, P-55, P-59,
/// P-60, P-61). Cada grupo confere uma das regras da spec; os goldens estão em
/// `playtest_t21_golden_test.dart`.
void main() {
  setUpAll(loadAppFonts);

  const phone = Size(360, 640);

  void screen(WidgetTester tester, {double textScale = 1}) => useScreen(
    tester,
    logical: phone,
    dpr: 2,
    safe: const EdgeInsets.only(top: 24),
    textScale: textScale,
  );

  /// Mesa em apostas (fixture 04, linha 13): você é o assento 3 e os assentos 3, 0 e 1 já
  /// apostaram 10 na rodada; o turno é do assento 2.
  TableState betsState({int? a0, int? a1, int? you}) {
    final base = stateAfter('04-aposta-call-compra', 13);
    final seats = List<SeatDto>.of(base.view.seats);
    if (a0 != null) seats[0] = seats[0].copyWith(roundContrib: a0);
    if (a1 != null) seats[1] = seats[1].copyWith(roundContrib: a1);
    if (you != null) seats[3] = seats[3].copyWith(roundContrib: you);
    return base.copyWith(view: base.view.copyWith(seats: seats));
  }

  /// Fim da mão da fixture 04 (linha 43, `PotsAwarded`) já em `Payout` (D-305: prêmios só
  /// aparecem a partir do pagamento; `leaveAfterHand: null` para testar a saída legada com
  /// confirmação da P-54).
  TableState awardedState() {
    final s = stateAfter('04-aposta-call-compra', 43);
    return s.copyWith(
      view: s.view.copyWith(phase: TablePhases.payout, leaveAfterHand: null),
    );
  }

  TableState withAwards(TableState s, List<PotAwardDto> pots) => s.copyWith(
    awards: PotsAwardedPayload(
      byForfeit: false,
      pots: pots,
      stacks: const <StackDto>[],
    ),
  );

  List<String> digitsUnder(WidgetTester tester, Finder of) => <String>[
    for (final d in tester.widgetList<PixelDigits>(
      find.descendant(of: of, matching: find.byType(PixelDigits)),
    ))
      d.text,
  ];

  group('(a) P-54: sair da mesa sai da barra de ações', () {
    testWidgets('fim da mão: nenhum botão na barra e nada abre ao tocar nela', (
      tester,
    ) async {
      screen(tester);
      var left = 0;
      final s = awardedState();
      await tester.pumpWidget(
        actionHarness(
          state: s,
          commands: FakeCommands(),
          onLeave: () => left++,
        ),
      );
      await tester.pump();
      expect(find.text('SAIR DA MESA'), findsNothing);
      // um toque atrasado ou repetido onde ficava o botão não faz nada
      final slot = tester.getCenter(find.byKey(TableKeys.actionSlot));
      await tester.tapAt(slot);
      await tester.tapAt(slot);
      await tester.pump();
      expect(left, 0);
      expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
    });

    for (final textScale in <double>[1.0, 1.3]) {
      testWidgets(
        'geometria (texto $textScale): o ← e a confirmação ficam fora da '
        'zona do polegar',
        (tester) async {
          screen(tester, textScale: textScale);
          final s = awardedState();
          await tester.pumpWidget(
            tableHarness(
              state: s,
              clock: clockFor(s),
              screen: TableScreen(onLeave: () {}),
            ),
          );
          await settleImages(tester);
          final thumbTop = tester.getTopLeft(find.byKey(TableKeys.actions)).dy;
          final slot = tester.getRect(find.byKey(TableKeys.actionSlot));
          final back = tester.getRect(find.byKey(kTableBackKey));
          expect(back.bottom, lessThan(thumbTop));
          expect(back.height, greaterThanOrEqualTo(48));

          await tester.tap(find.byKey(kTableBackKey));
          await tester.pump();
          final panel = tester.getRect(find.byKey(LeaveConfirmKeys.panel));
          final leave = tester.getRect(find.byKey(LeaveConfirmKeys.leave));
          final stay = tester.getRect(find.byKey(LeaveConfirmKeys.stay));
          expect(panel.bottom, lessThan(thumbTop));
          for (final r in <Rect>[leave, stay]) {
            expect(r.overlaps(slot), isFalse);
            expect(r.height, greaterThanOrEqualTo(48));
          }
          expect(tester.takeException(), isNull);
        },
      );
    }

    testWidgets('o véu engole o toque; só SAIR envia o LeaveTable', (
      tester,
    ) async {
      screen(tester);
      var left = 0;
      final s = awardedState();
      await tester.pumpWidget(
        actionHarness(
          state: s,
          commands: FakeCommands(),
          onLeave: () => left++,
        ),
      );
      await tester.pump();
      await tester.tap(find.byKey(kTableBackKey));
      await tester.pump();
      expect(find.text('Sair da mesa?'), findsOneWidget);
      // toque repetido no véu e onde ficava o botão da barra: nada acontece
      await tester.tapAt(const Offset(10, 300));
      await tester.tapAt(tester.getCenter(find.byKey(TableKeys.actionSlot)));
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsOneWidget);
      expect(left, 0);
      await tester.tap(find.byKey(LeaveConfirmKeys.leave));
      await tester.pump();
      expect(left, 1);
      expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
    });

    testWidgets('sem onLeave (já saindo): o ← e o SAIR ficam desabilitados', (
      tester,
    ) async {
      screen(tester);
      final s = awardedState();
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await tester.pump();
      await tester.tap(find.byKey(kTableBackKey));
      await tester.pump();
      expect(find.byKey(LeaveConfirmKeys.panel), findsNothing);
    });
  });

  group('(b) P-55: tira na escolha da carta a mostrar', () {
    testWidgets('ainda sem escolha: tira "ESCOLHA..." e dica sob o leque', (
      tester,
    ) async {
      screen(tester);
      final s = choosingState();
      expect(s.view.reveal?.yourChoice?.slot, isNull);
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await tester.pump();
      final strip = tester.widget<Text>(find.byKey(kTurnTextKey)).data;
      expect(strip, 'Escolha a carta para mostrar');
      expect(strip, isNot(contains('Aguardando')));
      // a dica de tocar numa carta ocupa o lugar da legenda `NA MÃO`
      expect(
        tester.widget<Text>(find.byKey(kHandCaptionKey)).data,
        'Toque numa carta',
      );
    });

    testWidgets('tocar numa carta devolve a legenda `NA MÃO`', (tester) async {
      screen(tester);
      final s = choosingState();
      await tester.pumpWidget(
        actionHarness(state: s, commands: FakeCommands()),
      );
      await tester.pump();
      await tester.tap(find.byKey(cardTouchKey(1)));
      await tester.pump();
      expect(tester.widget<Text>(find.byKey(kHandCaptionKey)).data, 'Na mão');
    });

    testWidgets('com a escolha registrada pelo servidor: espera os outros', (
      tester,
    ) async {
      screen(tester);
      final base = choosingState();
      final s = base.copyWith(
        view: base.view.copyWith(
          reveal: RevealWindowDto(
            deadline: base.view.reveal!.deadline,
            readySeats: base.view.reveal!.readySeats,
            yourChoice: const RevealChoiceDto(slot: 1),
          ),
        ),
      );
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await tester.pump();
      expect(
        tester.widget<Text>(find.byKey(kTurnTextKey)).data,
        'Aguardando os outros jogadores',
      );
      expect(tester.widget<Text>(find.byKey(kHandCaptionKey)).data, 'Na mão');
    });
  });

  group('(c) P-59: cartas à mostra separadas das cartas na mão', () {
    test('o plano põe `na mão` à esquerda e `à mostra` à direita, com vão', () {
      // snapshot: [inicial, revelada (slot 1), inicial, comprada]
      final plan = HandFanPlan.of(
        <bool>[false, true, false, true],
        availableAp: 116,
        captionHandAp: 24,
        captionDisplayAp: 32,
      );
      final hand = plan.inHand!;
      final shown = plan.onDisplay!;
      expect(shown.left, greaterThanOrEqualTo(hand.left + hand.width + 5));
      // cada grupo mantém a ordem do snapshot
      expect(plan.lefts[0], lessThan(plan.lefts[2]));
      expect(plan.lefts[1], lessThan(plan.lefts[3]));
      // as cartas à mostra caem todas à direita das que estão na mão
      expect(plan.lefts[1], greaterThan(plan.lefts[2]));
      expect(plan.lefts[3], greaterThan(plan.lefts[2]));
      expect(plan.width, lessThanOrEqualTo(116));
      expect(plan.separatorLeft, hand.width + 2);
    });

    test('um grupo só: sem vão nem separador; grupo vazio some', () {
      final only = HandFanPlan.of(
        <bool>[false, false, false],
        availableAp: 116,
        captionHandAp: 24,
      );
      expect(only.onDisplay, isNull);
      expect(only.separatorLeft, isNull);
      expect(only.inHand!.left, 0);
      final shown = HandFanPlan.of(<bool>[true], availableAp: 116);
      expect(shown.inHand, isNull);
      expect(shown.lefts, <int>[0]);
    });

    test(
      'a legenda mais larga que a carta alarga o grupo e centra a carta',
      () {
        final plan = HandFanPlan.of(
          <bool>[true],
          availableAp: 116,
          captionDisplayAp: 40,
        );
        expect(plan.onDisplay!.width, 40);
        expect(plan.lefts.single, (40 - 28) ~/ 2);
      },
    );

    test('cabe na faixa mesmo com muitas compras (passo mínimo de 8 ap)', () {
      final plan = HandFanPlan.of(
        <bool>[false, false, true, true, true, true],
        availableAp: 116,
        captionHandAp: 24,
        captionDisplayAp: 32,
      );
      expect(plan.step, greaterThanOrEqualTo(8));
      expect(plan.width, lessThanOrEqualTo(116));
    });

    test('só `revelada aberta` e `comprada` estão à mostra', () {
      expect(
        const HandCard(
          value: 1,
          slot: 0,
          origin: CardOrigin.reveal,
          faceUp: true,
        ).onDisplay,
        isTrue,
      );
      expect(
        const HandCard(
          value: 2,
          origin: CardOrigin.hit,
          faceUp: true,
        ).onDisplay,
        isTrue,
      );
      expect(const HandCard(value: 3, slot: 1).onDisplay, isFalse);
      expect(
        const HandCard(
          value: 4,
          slot: 2,
          origin: CardOrigin.showdown,
          faceUp: true,
        ).onDisplay,
        isFalse,
      );
    });

    testWidgets(
      'na mesa: a revelada e a comprada ficam à direita das fechadas',
      (tester) async {
        screen(tester);
        final s = hitOrStayState();
        await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
        await settleImages(tester);
        expect(find.byKey(kHandCaptionKey), findsOneWidget);
        expect(find.byKey(kDisplayCaptionKey), findsOneWidget);
        expect(find.byKey(kHandSeparatorKey), findsOneWidget);
        final cards = s.view.seats[s.yourSeat].cards!
            .map(HandCard.from)
            .whereType<HandCard>()
            .toList();
        final shown = <int>[
          for (var i = 0; i < cards.length; i++)
            if (cards[i].onDisplay) i,
        ];
        final hidden = <int>[
          for (var i = 0; i < cards.length; i++)
            if (!cards[i].onDisplay) i,
        ];
        expect(shown, isNotEmpty);
        expect(hidden, isNotEmpty);
        final sep = tester.getCenter(find.byKey(kHandSeparatorKey)).dx;
        for (final i in hidden) {
          expect(
            tester.getCenter(find.byKey(cardTouchKey(i))).dx,
            lessThan(sep),
          );
        }
        for (final i in shown) {
          expect(
            tester.getCenter(find.byKey(cardTouchKey(i))).dx,
            greaterThan(sep),
          );
        }
        // a legenda de cada grupo fica sob o grupo
        expect(tester.getCenter(find.byKey(kHandCaptionKey)).dx, lessThan(sep));
        expect(
          tester.getCenter(find.byKey(kDisplayCaptionKey)).dx,
          greaterThan(sep),
        );
        expect(tester.takeException(), isNull);
      },
    );

    testWidgets('antes da revelação: só `NA MÃO`', (tester) async {
      screen(tester);
      final s = choosingState();
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(find.byKey(kHandCaptionKey), findsOneWidget);
      expect(find.byKey(kDisplayCaptionKey), findsNothing);
      expect(find.byKey(kHandSeparatorKey), findsNothing);
    });

    test('a faixa da mão tem o mínimo da legenda (docs/05 §4.4)', () {
      expect(TableMinimums.handAp, 74);
    });
  });

  group('(d) P-60: aposta da rodada por assento (só exibe, não soma)', () {
    testWidgets('o `roundContrib` do fixture aparece no assento certo', (
      tester,
    ) async {
      screen(tester);
      final s = betsState();
      expect(s.view.seats[0].roundContrib, 10);
      expect(s.view.seats[2].roundContrib, 0);
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      for (final seat in <int>[0, 1]) {
        final inSeat = find.byKey(ValueKey<String>('opponent-$seat'));
        expect(
          find.descendant(of: inSeat, matching: find.byKey(betTagKey(seat))),
          findsOneWidget,
          reason: 'assento $seat',
        );
        expect(digitsUnder(tester, find.byKey(betTagKey(seat))), <String>[
          '10',
        ]);
      }
      // sem aposta na rodada: sem etiqueta
      expect(find.byKey(betTagKey(2)), findsNothing);
      // a sua aparece na linha sob o leque
      expect(find.byKey(betTagKey(3)), findsOneWidget);
      expect(digitsUnder(tester, find.byKey(betTagKey(3))), <String>['10']);
      expect(find.text('Aposta'), findsOneWidget);
    });

    testWidgets('mostra o valor de cada assento como veio; nenhuma soma', (
      tester,
    ) async {
      screen(tester);
      final s = betsState(a0: 40, a1: 25, you: 15);
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(digitsUnder(tester, find.byKey(betTagKey(0))), <String>['40']);
      expect(digitsUnder(tester, find.byKey(betTagKey(1))), <String>['25']);
      expect(digitsUnder(tester, find.byKey(betTagKey(3))), <String>['15']);
      // 40 + 25 + 15 = 80 é o pote do servidor (`potTotal`), não uma etiqueta de assento
      final all = <String>[
        for (final d in tester.widgetList<PixelDigits>(
          find.byType(PixelDigits),
        ))
          d.text,
      ];
      expect(all, isNot(contains('65')));
      expect(all, isNot(contains('55')));
      expect(all, isNot(contains('40/25/15')));
    });

    testWidgets('zero ou ausente: nenhuma etiqueta', (tester) async {
      screen(tester);
      final base = betsState();
      final seats = List<SeatDto>.of(base.view.seats);
      seats[0] = seats[0].copyWith(roundContrib: 0);
      final s = base.copyWith(view: base.view.copyWith(seats: seats));
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(find.byKey(betTagKey(0)), findsNothing);
    });

    test('nenhum código do layout ou dos widgets soma `roundContrib`', () {
      final files = <File>[
        ...dartFilesUnder('lib/features/table/layout'),
        ...dartFilesUnder('lib/features/table/widgets'),
      ];
      final arithmetic = RegExp(r'(\+|\bfold\b|\breduce\b|\bsum\b)');
      final hits = <String>[];
      for (final f in files) {
        var i = 0;
        for (final line in f.readAsLinesSync()) {
          i++;
          final code = line.split('//').first;
          if (code.contains('roundContrib') && arithmetic.hasMatch(code)) {
            hits.add('${f.path}:$i: $line');
          }
        }
      }
      expect(hits, isEmpty);
    });
  });

  group('(e) P-61: destaque de quem ganhou a mão', () {
    testWidgets('moldura e +valor no assento premiado, só nele', (
      tester,
    ) async {
      screen(tester);
      final s = awardedState();
      expect(prizesFor(s, 0).amounts, <int>[80]);
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      final inSeat = find.byKey(const ValueKey<String>('opponent-0'));
      expect(
        find.descendant(of: inSeat, matching: find.byKey(prizeTagKey(0))),
        findsOneWidget,
      );
      expect(digitsUnder(tester, find.byKey(prizeTagKey(0))), <String>['+80']);
      for (final seat in <int>[1, 2]) {
        expect(find.byKey(prizeTagKey(seat)), findsNothing);
      }
      expect(tester.takeException(), isNull);
    });

    testWidgets('você ganhou: valor na linha sob o leque', (tester) async {
      screen(tester);
      final s = withAwards(awardedState(), const <PotAwardDto>[
        PotAwardDto(
          index: 0,
          amount: 80,
          eligibleSeats: <int>[0, 3],
          winners: <UncalledReturnedDto>[
            UncalledReturnedDto(seat: 3, amount: 80),
          ],
        ),
      ]);
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(digitsUnder(tester, find.byKey(prizeTagKey(3))), <String>['+80']);
      expect(find.byKey(prizeTagKey(0)), findsNothing);
    });

    test('vários potes: um valor por pote, na ordem, sem somar', () {
      final s = withAwards(awardedState(), const <PotAwardDto>[
        PotAwardDto(
          index: 1,
          amount: 30,
          eligibleSeats: <int>[0, 3],
          winners: <UncalledReturnedDto>[
            UncalledReturnedDto(seat: 3, amount: 30),
          ],
        ),
        PotAwardDto(
          index: 0,
          amount: 100,
          eligibleSeats: <int>[0, 1, 3],
          winners: <UncalledReturnedDto>[
            UncalledReturnedDto(seat: 3, amount: 50),
            UncalledReturnedDto(seat: 1, amount: 50),
          ],
        ),
      ]);
      expect(prizesFor(s, 3).amounts, <int>[50, 30]);
      expect(prizesFor(s, 1).amounts, <int>[50]);
      expect(prizesFor(s, 0), SeatPrizes.none);
      // igualdade por valor: o `select` do Riverpod não rebuilda à toa
      expect(prizesFor(s, 3), prizesFor(s, 3));
    });

    test('vitória por W.O. também premia; nova mão apaga o destaque', () {
      final s = awardedState();
      final wo = s.copyWith(
        awards: PotsAwardedPayload(
          byForfeit: true,
          pots: s.awards!.pots,
          stacks: s.awards!.stacks,
        ),
      );
      expect(prizesFor(wo, 0).amounts, <int>[80]);
      expect(
        prizesFor(
          s.copyWith(
            awards: null,
            view: s.view.copyWith(phase: TablePhases.dealing, results: null),
          ),
          0,
        ),
        SeatPrizes.none,
      );
      expect(prizesFor(null, 0), SeatPrizes.none);
    });

    testWidgets('prêmio vale com "Reduzir movimento" (destaque estático)', (
      tester,
    ) async {
      screen(tester);
      tester.platformDispatcher.accessibilityFeaturesTestValue =
          const FakeAccessibilityFeatures(disableAnimations: true);
      addTearDown(
        tester.platformDispatcher.clearAccessibilityFeaturesTestValue,
      );
      final s = awardedState();
      await tester.pumpWidget(tableHarness(state: s, clock: clockFor(s)));
      await settleImages(tester);
      expect(find.byKey(prizeTagKey(0)), findsOneWidget);
    });
  });

  group('(f) P-52: cor do anel por segundos restantes', () {
    test('> 5 s verde; ≤ 5 s âmbar; ≤ 3 s carmesim (docs/05 §5.2)', () {
      expect(ringColorForSeconds(10), LimiarColors.jade400);
      expect(ringColorForSeconds(6), LimiarColors.jade400);
      expect(ringColorForSeconds(5), LimiarColors.amber500);
      expect(ringColorForSeconds(4), LimiarColors.amber500);
      expect(ringColorForSeconds(3), LimiarColors.crimson500);
      expect(ringColorForSeconds(1), LimiarColors.crimson500);
      expect(ringColorForSeconds(0), LimiarColors.crimson500);
    });

    test('os dígitos seguem a regra, com carmesim de texto', () {
      expect(ringDigitsColorForSeconds(6), LimiarColors.text100);
      expect(ringDigitsColorForSeconds(5), LimiarColors.amber500);
      expect(ringDigitsColorForSeconds(3), LimiarColors.crimson300);
    });

    /// Cor do desenho do anel com [msLeft] de turno restantes (relógio parado).
    Future<Color> ringColor(WidgetTester tester, int msLeft) async {
      screen(tester);
      const deadline = 1796320810000;
      final clock = ServerClock(localNow: () => deadline - msLeft);
      await tester.pumpWidget(
        tableHarness(
          state: null,
          clock: clock,
          screen: Center(
            child: TimerRing(
              clock: clock,
              deadline: deadline,
              child: const SizedBox(width: 60, height: 60),
            ),
          ),
        ),
      );
      await tester.pump();
      final paint = tester.widget<CustomPaint>(
        find
            .descendant(
              of: find.byType(TimerRing),
              matching: find.byType(CustomPaint),
            )
            .first,
      );
      // o painter é privado: lê a cor que o anel vai desenhar
      return (paint.foregroundPainter! as dynamic).color as Color;
    }

    testWidgets('a cor sai dos segundos, não da fração do turno', (
      tester,
    ) async {
      // 7,4 s de 10 s (fração 0,74): verde
      expect(await ringColor(tester, 7400), LimiarColors.jade400);
      await tester.pumpWidget(const SizedBox());
      // 4,6 s (fração 0,46, que o código antigo ainda pintava de dourado): âmbar
      expect(await ringColor(tester, 4600), LimiarColors.amber500);
      await tester.pumpWidget(const SizedBox());
      // 2,5 s: carmesim
      expect(await ringColor(tester, 2500), LimiarColors.crimson500);
    });
  });
}
