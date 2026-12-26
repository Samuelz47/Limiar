import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/features/table/fx/card_choreography.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/fx_fakes.dart';

/// Coreografia das cartas (`docs/05` §5.1, M3-T18) sobre as 20 mãos gravadas do servidor real.
void main() {
  final all = <BeatOf>[for (final name in fixtureNames()) ...replayBeats(name)];

  List<BeatOf> of(String type) =>
      all.where((b) => b.event.type == type).toList();

  /// Assentos de [s] em ordem horária a partir de você (sem você).
  List<int> clockwise(TableState s, Iterable<int> seats) {
    final n = s.view.seats.length;
    final out = seats.where((x) => x != s.yourSeat).toList()
      ..sort(
        (a, b) =>
            ((a - s.yourSeat + n) % n).compareTo((b - s.yourSeat + n) % n),
      );
    return out;
  }

  group('flipDelayFor', () {
    test('revelação: 40 ms por posição, em ordem horária, sem contar você', () {
      final reveals = of('CardsRevealed');
      expect(reveals, isNotEmpty);
      for (final b in reveals) {
        final p = b.event.payload as CardsRevealedPayload;
        final order = clockwise(b.after, <int>[
          for (final r in p.reveals) r.seat,
        ]);
        for (var i = 0; i < order.length; i++) {
          expect(
            flipDelayFor(b.after, order[i]),
            kRevealStagger * i,
            reason: '${b.event.type} assento ${order[i]}',
          );
        }
      }
    });

    test('showdown: 120 ms por assento, em ordem horária', () {
      final showdowns = of('ShowdownRevealed');
      expect(showdowns, isNotEmpty);
      for (final b in showdowns) {
        final p = b.event.payload as ShowdownRevealedPayload;
        final order = clockwise(b.after, <int>[
          for (final h in p.hands) h.seat,
        ]);
        for (var i = 0; i < order.length; i++) {
          expect(flipDelayFor(b.after, order[i]), kShowdownStagger * i);
        }
      }
      // pelo menos uma mão tem 2+ oponentes no showdown (o escalonamento aparece de verdade)
      expect(
        showdowns.any(
          (b) => (b.event.payload as ShowdownRevealedPayload).hands.length > 2,
        ),
        isTrue,
      );
    });

    test('assento fora do evento e outros eventos: zero', () {
      for (final b in all) {
        final p = b.event.payload;
        if (p is CardsRevealedPayload || p is ShowdownRevealedPayload) continue;
        for (var seat = 0; seat < 6; seat++) {
          expect(flipDelayFor(b.after, seat), Duration.zero);
        }
      }
      final b = of('ShowdownRevealed').first;
      final inEvent = <int>{
        for (final h in (b.event.payload as ShowdownRevealedPayload).hands)
          h.seat,
      };
      for (var seat = 0; seat < 6; seat++) {
        if (!inEvent.contains(seat)) {
          expect(flipDelayFor(b.after, seat), Duration.zero);
        }
      }
      expect(flipDelayFor(null, 1), Duration.zero);
    });
  });

  group('bestHandSeats', () {
    test(
      'só com showdown: os premiados no pote principal que chegaram nele',
      () {
        final awards = of('PotsAwarded');
        expect(awards, isNotEmpty);
        var sawShowdown = false;
        for (final b in awards) {
          final p = b.event.payload as PotsAwardedPayload;
          final best = bestHandSeats(b.after);
          if (p.byForfeit || b.after.showdown == null) {
            expect(best, isEmpty, reason: 'sem showdown não há melhor mão');
            continue;
          }
          sawShowdown = true;
          final main = p.pots.reduce((a, c) => a.index <= c.index ? a : c);
          expect(best, isNotEmpty);
          expect(
            best,
            <int>{for (final w in main.winners) w.seat}.intersection(<int>{
              for (final h in b.after.showdown!.hands) h.seat,
            }),
          );
        }
        expect(sawShowdown, isTrue);
      },
    );

    test('antes do PotsAwarded e sem estado: vazio', () {
      for (final b in of('ShowdownRevealed')) {
        expect(bestHandSeats(b.after), isEmpty);
      }
      expect(bestHandSeats(null), isEmpty);
    });
  });
}
