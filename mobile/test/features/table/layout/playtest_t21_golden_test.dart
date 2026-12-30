import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/layout/table_screen.dart';
import 'package:limiar/features/table/layout/table_top_bar.dart';
import 'package:limiar/features/table/state/table_reducer.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/table_harness.dart';

/// Goldens da M4-T21 (`docs/05` §4.4, D-049) para (a)–(e): confirmação de sair, escolha da carta a
/// mostrar, grupos do leque, aposta da rodada e destaque de quem ganhou. Mesmas telas de
/// referência do MOB-03 (`table_golden_test.dart`); cada caso falha com qualquer overflow.
void main() {
  setUpAll(loadAppFonts);

  const screens = <(String, Size, double, EdgeInsets, List<double>)>[
    (
      '360x640',
      Size(360, 640),
      2,
      EdgeInsets.only(top: 24),
      <double>[1.0, 1.3],
    ),
    (
      '430x932',
      Size(430, 932),
      3,
      EdgeInsets.only(top: 47, bottom: 34),
      <double>[1.0],
    ),
  ];

  // fixture 04: você é o assento 3; o assento 2 é o da vez
  TableState bets() {
    final base = stateAfter('04-aposta-call-compra', 13);
    final seats = List<SeatDto>.of(base.view.seats);
    seats[0] = seats[0].copyWith(roundContrib: 40);
    seats[1] = seats[1].copyWith(roundContrib: 25);
    seats[3] = seats[3].copyWith(roundContrib: 15);
    return base.copyWith(view: base.view.copyWith(seats: seats));
  }

  TableState awarded() {
    final s = stateAfter('04-aposta-call-compra', 43);
    return s.copyWith(
      view: s.view.copyWith(phase: TablePhases.payout, leaveAfterHand: null),
    );
  }

  TableState youWon() {
    final base = awarded();
    return base.copyWith(
      view: base.view.copyWith(
        results: const <HandResultDto>[
          HandResultDto(
            seat: 0,
            contributed: 50,
            received: 0,
            net: -50,
            stackBeforePayout: 950,
            outcome: 'Loss',
          ),
          HandResultDto(
            seat: 3,
            contributed: 30,
            received: 80,
            net: 50,
            stackBeforePayout: 970,
            outcome: 'Win',
          ),
        ],
      ),
      awards: const PotsAwardedPayload(
        byForfeit: false,
        pots: <PotAwardDto>[
          PotAwardDto(
            index: 0,
            amount: 80,
            eligibleSeats: <int>[0, 3],
            winners: <UncalledReturnedDto>[
              UncalledReturnedDto(seat: 3, amount: 50),
            ],
          ),
          PotAwardDto(
            index: 1,
            amount: 30,
            eligibleSeats: <int>[3],
            winners: <UncalledReturnedDto>[
              UncalledReturnedDto(seat: 3, amount: 30),
            ],
          ),
        ],
        stacks: <StackDto>[],
      ),
    );
  }

  final cases = <(String, TableState Function(), bool)>[
    ('escolha_revelada', choosingState, false),
    ('apostas_rodada', bets, false),
    ('premiado_oponente', awarded, false),
    ('premiado_voce', youWon, false),
    ('sair_confirmacao', awarded, true),
  ];

  for (final (name, size, dpr, safe, scales) in screens) {
    for (final textScale in scales) {
      for (final (caseName, build, openLeave) in cases) {
        final scaleName = textScale == 1.0 ? '1_0' : '1_3';
        testWidgets('$caseName em $name, texto $textScale', (tester) async {
          useScreen(
            tester,
            logical: size,
            dpr: dpr,
            safe: safe,
            textScale: textScale,
          );
          final s = build();
          await tester.pumpWidget(
            tableHarness(
              state: s,
              clock: clockFor(s),
              screen: TableScreen(onLeave: () {}),
            ),
          );
          await settleImages(tester);
          if (openLeave) {
            await tester.tap(find.byKey(kTableBackKey));
            await tester.pump();
            // P-741: o ícone do diálogo só existe depois do toque; sem decodificá-lo aqui, ele só
            // aparecia se um teste anterior já o tivesse deixado no cache de imagem.
            await settleImages(tester);
          }
          expect(tester.takeException(), isNull);
          await expectLater(
            find.byKey(const Key('table-screen')),
            matchesGoldenFile(
              'goldens/t21_${caseName}_${name}_texto$scaleName.png',
            ),
          );
        });
      }
    }
  }
}
