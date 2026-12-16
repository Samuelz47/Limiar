import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/table/layout/opponent_seat.dart';
import 'package:limiar/features/table/layout/timer_ring.dart';
import 'package:limiar/features/table/layout/turn_strip.dart';

import '../../../support/pixel_harness.dart';

void main() {
  group('Countdown (deadline − serverNow, MOB-02)', () {
    testWidgets('usa o relógio do servidor, não um contador local', (
      tester,
    ) async {
      useArtScale(tester, 4);
      var now = 1000000;
      // offset +500: o servidor está 0,5 s à frente do aparelho
      final clock = ServerClock(localNow: () => now)..addServerTime(now + 500);
      final seen = <(double, int)>[];
      await tester.pumpWidget(
        pixelHarness(
          Countdown(
            clock: clock,
            deadline: 1000500 + 10000,
            builder: (context, fraction, seconds) {
              seen.add((fraction, seconds));
              return const SizedBox();
            },
          ),
        ),
      );
      expect(seen.last.$2, 10);
      expect(seen.last.$1, closeTo(1, 0.01));
      // 4,5 s depois pelo relógio local
      now += 4500;
      await tester.pump(kCountdownStep);
      expect(seen.last.$2, 6);
      expect(seen.last.$1, closeTo(0.55, 0.01));
      // voltar do background (8 s de uma vez) cai direto no valor certo
      now += 4000;
      await tester.pump(kCountdownStep);
      expect(seen.last.$2, 2);
      now += 2000;
      await tester.pump(kCountdownStep);
      expect(seen.last, (0.0, 0));
    });

    testWidgets('prazo vencido: 0 e nenhum timer pendente', (tester) async {
      useArtScale(tester, 4);
      final clock = ServerClock(localNow: () => 5000);
      var last = (1.0, 99);
      await tester.pumpWidget(
        pixelHarness(
          Countdown(
            clock: clock,
            deadline: 4000,
            builder: (context, fraction, seconds) {
              last = (fraction, seconds);
              return const SizedBox();
            },
          ),
        ),
      );
      expect(last, (0.0, 0));
    });

    testWidgets('relógio parado não pede frames (pumpAndSettle termina)', (
      tester,
    ) async {
      useArtScale(tester, 4);
      final clock = ServerClock(localNow: () => 0);
      await tester.pumpWidget(
        pixelHarness(
          TimerRing(
            clock: clock,
            deadline: 7000,
            child: const SizedBox(width: 40, height: 40),
          ),
        ),
      );
      await tester.pumpAndSettle();
    });
  });

  group('pulso do anel nos 3 s finais (docs/05 §5.2)', () {
    test('1,0 fora dos 3 s finais e no prazo vencido', () {
      expect(ringPulseScale(const Duration(seconds: 10)), 1);
      expect(ringPulseScale(const Duration(milliseconds: 3001)), 1);
      expect(ringPulseScale(Duration.zero), 1);
      expect(ringPulseScale(const Duration(milliseconds: -50)), 1);
    });

    test('1,08 no tique de cada segundo, voltando a 1,0 até o próximo', () {
      for (final tick in <int>[3000, 2000, 1000]) {
        expect(
          ringPulseScale(Duration(milliseconds: tick)),
          closeTo(1.08, 1e-9),
        );
        expect(
          ringPulseScale(Duration(milliseconds: tick - 1)),
          closeTo(1.08, 1e-3),
          reason: 'logo depois do tique',
        );
        expect(
          ringPulseScale(Duration(milliseconds: tick - 999)),
          closeTo(1, 1e-3),
          reason: 'logo antes do próximo',
        );
        final mid = ringPulseScale(Duration(milliseconds: tick - 300));
        expect(mid, inExclusiveRange(1, 1.08));
      }
    });

    testWidgets(
        'o anel cresce pelo relógio do servidor, nunca por contador local',
        (tester) async {
      useArtScale(tester, 4);
      var now = 0;
      final clock = ServerClock(localNow: () => now);
      await tester.pumpWidget(
        pixelHarness(
          TimerRing(
            clock: clock,
            deadline: 10000,
            child: const SizedBox(width: 40, height: 40),
          ),
        ),
      );
      double scale() => tester
          .widget<Transform>(
            find.descendant(
              of: find.byType(TimerRing),
              matching: find.byType(Transform),
            ),
          )
          .transform
          .storage[0];
      expect(scale(), 1);

      now = 7000; // 3 s restantes (o tique)
      await tester.pump(kCountdownStep);
      expect(scale(), closeTo(1.08, 1e-6));
      now = 7500;
      await tester.pump(kCountdownStep);
      expect(scale(), inExclusiveRange(1, 1.08));
      now = 9999; // 1 ms restante: o último pulso já voltou a 1,0
      await tester.pump(kCountdownStep);
      expect(scale(), closeTo(1, 1e-2));
      now = 20000;
      await tester.pump(kCountdownStep);
    });

    testWidgets('"Reduzir movimento" desliga o pulso', (tester) async {
      useArtScale(tester, 4);
      final clock = ServerClock(localNow: () => 7000);
      await tester.pumpWidget(
        pixelHarness(
          MediaQuery(
            data: const MediaQueryData(disableAnimations: true),
            child: TimerRing(
              clock: clock,
              deadline: 10000,
              child: const SizedBox(width: 40, height: 40),
            ),
          ),
        ),
      );
      final t = tester.widget<Transform>(
        find.descendant(
          of: find.byType(TimerRing),
          matching: find.byType(Transform),
        ),
      );
      expect(t.transform.storage[0], 1);
    });
  });

  group('describeTurn: só repassa o que o servidor mandou', () {
    const turn = TurnDto(
      turnId: 1,
      seat: 2,
      phase: 'Betting',
      bettingRound: 1,
      deadline: 123,
      legal: null,
    );

    TurnStatus d({
      String phase = 'Betting',
      TurnDto? turn,
      int you = 0,
      String? name,
      RevealWindowDto? reveal,
      bool inHand = true,
      SeatStatus? status,
    }) =>
        describeTurn(
          phase: phase,
          step: null,
          turn: turn,
          yourSeat: you,
          turnName: name,
          reveal: reveal,
          inHand: inHand,
          yourStatus: status,
        );

    test('vez de outro', () {
      final s = d(turn: turn, name: 'Corvo_221');
      expect(s.text, 'VEZ DE CORVO_221');
      expect(s.deadline, 123);
      expect(s.mine, isFalse);
    });
    test('sua vez', () {
      final s = d(turn: turn, you: 2);
      expect(s.text, 'SUA VEZ');
      expect(s.mine, isTrue);
    });
    test('janela de revelação: escolher × esperar (P-55, D-049)', () {
      // `{ slot: null }`: participa e ainda não escolheu (docs/03 §3.6)
      const choosing = RevealWindowDto(
        deadline: 99,
        readySeats: <int>[],
        yourChoice: RevealChoiceDto(slot: null),
      );
      final pick = d(reveal: choosing);
      expect(pick.text, 'ESCOLHA A CARTA PARA MOSTRAR');
      expect(pick.mine, isTrue);
      expect(pick.deadline, 99);

      // escolha registrada pelo servidor: só resta esperar (sem dica)
      const chosen = RevealWindowDto(
        deadline: 99,
        readySeats: <int>[],
        yourChoice: RevealChoiceDto(slot: 1),
      );
      expect(d(reveal: chosen).text, 'AGUARDANDO OS OUTROS JOGADORES');

      // `yourChoice == null`: fora da mão
      const out = RevealWindowDto(
        deadline: 99,
        readySeats: <int>[],
        yourChoice: null,
      );
      expect(d(reveal: out).text, 'AGUARDANDO A PRÓXIMA MÃO');
      expect(
        d(reveal: choosing, inHand: false).text,
        'AGUARDANDO A PRÓXIMA MÃO',
      );
    });
    test('sem turno', () {
      expect(d(phase: 'WaitingForPlayers').text, 'AGUARDANDO JOGADORES');
      expect(d(phase: 'Showdown').text, 'FIM DA MÃO');
      expect(d(status: SeatStatus.folded).text, 'VOCÊ DESISTIU');
      expect(d(phase: 'Showdown').deadline, isNull);
    });
  });

  group('cartas mini do oponente', () {
    test('fechadas coladas à esquerda, abertas espaçadas dentro de 34 ap', () {
      // 2 fechadas + 3 abertas (revelada e 2 compradas)
      final plan = MiniHandPlan.of(<bool>[false, false, true, true, true]);
      expect(plan.lefts.take(2), <int>[0, 3]);
      expect(plan.width, lessThanOrEqualTo(34));
      // as abertas mostram pelo menos o valor do canto (7 ap) exceto a última
      expect(plan.lefts[3] - plan.lefts[2], greaterThanOrEqualTo(7));
    });
    test('uma aberta e duas fechadas', () {
      final plan = MiniHandPlan.of(<bool>[false, false, true]);
      expect(plan.lefts, <int>[0, 3, 6]);
      expect(plan.width, 20);
    });
    test('muitas abertas: passo cai ao mínimo, nunca abaixo de 4 ap', () {
      final plan =
          MiniHandPlan.of(<bool>[false, false, true, true, true, true, true]);
      for (var i = 3; i < plan.lefts.length; i++) {
        expect(plan.lefts[i] - plan.lefts[i - 1], greaterThanOrEqualTo(4));
      }
    });
  });
}
