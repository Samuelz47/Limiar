import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/contracts/contracts.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/features/table/fx/haptics.dart';
import 'package:limiar/features/table/fx/juice_cues.dart';
import 'package:limiar/features/table/state/table_state.dart';

import '../../../support/fx_fakes.dart';
import '../../../support/table_harness.dart';

/// Gatilhos de `docs/05` §6 (SFX) e §5.4 (haptics), conferidos nas 20 mãos gravadas pelo fio real
/// do servidor (M2-T11): cada som sai do evento que a tabela manda, e só dele.
void main() {
  final all = <BeatOf>[for (final name in fixtureNames()) ...replayBeats(name)];

  Iterable<BeatOf> withSound(Sfx sfx) =>
      all.where((b) => b.beat.sounds.contains(sfx));

  Set<String> typesWith(Sfx sfx) => <String>{
    for (final b in withSound(sfx)) b.event.type,
  };

  test('as fixtures geram batidas', () => expect(all, isNotEmpty));

  test('sfx_shuffle: HandStarted', () {
    expect(typesWith(Sfx.shuffle), <String>{'HandStarted'});
  });

  test('sfx_deal: cada carta distribuída/comprada', () {
    expect(typesWith(Sfx.deal), <String>{'CardsDealt', 'PlayerHit'});
    // CardsDealt: um "fsst" por carta que saiu do baralho (4 jogadores × 3 = 12), em 70 ms
    final dealt = all.firstWhere((b) => b.event.type == 'CardsDealt').beat;
    final deals = dealt.cues.whereType<SfxCue>().toList();
    expect(deals, hasLength(12));
    expect(deals[1].delay - deals[0].delay, kDealStagger);
  });

  test('sfx_flip: virar carta (revelação, compra aberta, showdown)', () {
    expect(typesWith(Sfx.flip), <String>{
      'CardsRevealed',
      'PlayerHit',
      'ShowdownRevealed',
    });
    final reveal = all.firstWhere((b) => b.event.type == 'CardsRevealed');
    final flips = reveal.beat.cues
        .whereType<SfxCue>()
        .where((c) => c.sfx == Sfx.flip)
        .toList();
    expect(flips[1].delay, kRevealStagger); // 40 ms em ordem horária
    final sd = all.firstWhere((b) => b.event.type == 'ShowdownRevealed');
    final sdFlips = sd.beat.cues
        .whereType<SfxCue>()
        .where((c) => c.sfx == Sfx.flip)
        .toList();
    expect(sdFlips[1].delay, kShowdownStagger); // 120 ms por assento
  });

  test('sfx_phase: entrada em apostas 1, compras e apostas 2 (D-305)', () {
    expect(typesWith(Sfx.phase), <String>{
      'CardsRevealed',
      'BettingRoundEnded',
      'HitPhaseEnded',
    });
    for (final b in withSound(Sfx.phase).where(
      (b) => b.event.type == 'BettingRoundEnded',
    )) {
      expect((b.event.payload as BettingRoundEndedPayload).round, 1);
    }
  });

  test('sfx_reveal: revelação final em disputa (D-305)', () {
    expect(typesWith(Sfx.reveal), <String>{'ShowdownRevealed'});
  });

  test('sfx_chip: ficha batendo (bet, call, raise)', () {
    final bets = withSound(Sfx.chip);
    expect(bets, isNotEmpty);
    expect(
      <BetAction>{
        for (final b in bets) (b.event.payload as BetPlacedPayload).action,
      },
      containsAll(<BetAction>[BetAction.bet, BetAction.call, BetAction.raise]),
    );
    // a ficha bate quando pousa, e as fichas voam do assento
    final cue = bets.first.beat.cues.whereType<SfxCue>().single;
    expect(cue.delay, kChipFlight);
    expect(bets.first.beat.cues.whereType<ChipFlightCue>(), isNotEmpty);
  });

  test('sfx_chips_collect: potes formados e prêmio', () {
    expect(typesWith(Sfx.chipsCollect), <String>{
      'AntesPosted',
      'BettingRoundEnded',
      'PotsAwarded',
    });
  });

  test('sfx_check, sfx_fold, sfx_allin: pela ação do BetPlaced', () {
    for (final (sfx, action) in <(Sfx, BetAction)>[
      (Sfx.check, BetAction.check),
      (Sfx.fold, BetAction.fold),
      (Sfx.allin, BetAction.allIn),
    ]) {
      final hits = withSound(sfx).toList();
      expect(hits, isNotEmpty, reason: '${sfx.name} sem gatilho nas fixtures');
      for (final b in hits) {
        expect((b.event.payload as BetPlacedPayload).action, action);
      }
    }
  });

  test('all-in: shake (2 ap alheio, 3 ap seu) e heavy só no seu', () {
    for (final b in withSound(Sfx.allin)) {
      final p = b.event.payload as BetPlacedPayload;
      final shake = b.beat.cues.whereType<ShakeCue>().single;
      final yours = p.seat == b.after.yourSeat;
      expect(shake.amplitudeAp, yours ? 3 : 2);
      expect(shake.duration, Duration(milliseconds: yours ? 200 : 120));
      expect(b.beat.haptics.contains(HapticKind.heavy), yours);
    }
  });

  test(
    'sfx_turn + mediumImpact: só no começo do SEU turno, furando a fila',
    () {
      final turns = withSound(Sfx.turn).toList();
      expect(turns, isNotEmpty);
      for (final b in turns) {
        expect(b.event.type, 'TurnStarted');
        expect((b.event.payload as TurnStartedPayload).seat, b.after.yourSeat);
        expect(b.beat.immediate, isTrue);
        expect(b.beat.haptics, contains(HapticKind.medium));
      }
      // turno alheio: nada
      final others = all.where(
        (b) =>
            b.event.type == 'TurnStarted' &&
            (b.event.payload as TurnStartedPayload).seat != b.after.yourSeat,
      );
      expect(others, isEmpty);
    },
  );

  test(
    'sfx_win: só com results do servidor, vitória local (Win) e net > 0 (D-305)',
    () {
      // Sem `results` (servidor antigo / fixtures legadas), nunca infere vitória nem ganho líquido.
      expect(withSound(Sfx.win), isEmpty);

      final base = stateAfter('03-showdown-sem-apostas', 1);
      final you = base.yourSeat;
      TableState withResult(String outcome, int net, int received) =>
          base.copyWith(
            view: base.view.copyWith(
              phase: 'Payout',
              results: <HandResultDto>[
                HandResultDto(
                  seat: you,
                  contributed: 120,
                  received: received,
                  net: net,
                  stackBeforePayout: 580,
                  outcome: outcome,
                ),
              ],
            ),
          );

      // Vitória com net > 0: toca sfx_win, heavy, faíscas e pulso dourado.
      final winBeat = payoutBeatFor(withResult('Win', 240, 360));
      expect(winBeat.sounds, contains(Sfx.win));
      expect(winBeat.haptics, contains(HapticKind.heavy));
      expect(winBeat.cues.whereType<SparksCue>(), isNotEmpty);
      expect(winBeat.cues.whereType<PulseCue>().single.peak, 0.35);

      // Empate com lucro (net > 0): sem comemoração de vitória.
      final splitBeat = payoutBeatFor(withResult('Split', 60, 180));
      expect(splitBeat.sounds, isNot(contains(Sfx.win)));
      expect(splitBeat.haptics, isNot(contains(HapticKind.heavy)));
      expect(splitBeat.cues.whereType<SparksCue>(), isEmpty);

      // Vitória com net == 0 ou Derrota: sem comemoração.
      expect(
        payoutBeatFor(withResult('Win', 0, 120)).sounds,
        isNot(contains(Sfx.win)),
      );
      expect(
        payoutBeatFor(withResult('Loss', -120, 0)).sounds,
        isNot(contains(Sfx.win)),
      );
    },
  );

  test('sfx_bust: seu estouro (soma local > L) numa compra sua', () {
    final busts = withSound(Sfx.bust).toList();
    expect(busts, isNotEmpty, reason: 'fixture 08 tem todos estourados');
    for (final b in busts) {
      expect(b.event.type, 'PlayerHit');
      expect((b.event.payload as PlayerHitPayload).seat, b.after.yourSeat);
      expect(ownSum(b.after)! > b.after.view.limit!, isTrue);
      expect(b.beat.haptics, contains(HapticKind.bust));
      final shake = b.beat.cues.whereType<ShakeCue>().single;
      expect(
        (shake.duration, shake.amplitudeAp),
        (const Duration(milliseconds: 280), 4.0),
      );
      expect(b.beat.cues.whereType<PulseCue>().single.peak, 0.6);
    }
  });

  group('sfx_save', () {
    // você (assento 3) com limite 12; as cartas abaixo são da mão local
    TableState hand(TableState base, List<int> values, {int? hit}) {
      final you = base.you!;
      final seats = List<SeatDto>.of(base.view.seats);
      seats[base.yourSeat] = you.copyWith(
        cards: <CardDto>[
          for (final v in values)
            PublicCardDto(value: v, origin: CardOrigin.hit, faceUp: true),
        ],
      );
      final e = base.lastEvent!;
      return base.copyWith(
        view: base.view.copyWith(seats: seats),
        lastEvent: hit == null
            ? e
            : EventEnvelope(
                type: 'PlayerHit',
                tableId: e.tableId,
                handId: e.handId,
                stateVersion: e.stateVersion + 1,
                serverTime: e.serverTime,
                payload: PlayerHitPayload(
                  seat: base.yourSeat,
                  card: PublicCardDto(
                    value: hit,
                    origin: CardOrigin.hit,
                    faceUp: true,
                  ),
                  cardCount: values.length,
                  deckCount: 10,
                ),
              ),
      );
    }

    test('−1 que tira você do estouro: sino + "SALVO!"', () {
      final base = hitOrStayState();
      expect(base.view.limit, 12);
      final before = hand(base, <int>[7, 6]); // 13 > 12
      final after = hand(base, <int>[7, 6, -1], hit: -1); // 12
      final beat = beatFor(before, after)!;
      expect(beat.sounds, contains(Sfx.save));
      expect(beat.sounds, isNot(contains(Sfx.bust)));
      expect(beat.cues.whereType<ToastCue>().single.text, 'SALVO!');
      // o contorno jade400 da carta −1 acompanha o toast, no mesmo instante
      final toast = beat.cues.whereType<ToastCue>().single;
      expect(beat.cues.whereType<SavedGlowCue>().single.delay, toast.delay);
    });

    test('−1 que não muda o estouro: nada de sino', () {
      final base = hitOrStayState();
      final before = hand(base, <int>[7, 7]); // 14
      final after = hand(base, <int>[7, 7, -1], hit: -1); // 13
      expect(beatFor(before, after)!.sounds, isNot(contains(Sfx.save)));
    });

    test('compra de oponente nunca toca estouro nem sino', () {
      for (final b in all.where((b) => b.event.type == 'PlayerHit')) {
        if ((b.event.payload as PlayerHitPayload).seat == b.after.yourSeat) {
          continue;
        }
        expect(b.beat.sounds, isNot(contains(Sfx.bust)));
        expect(b.beat.sounds, isNot(contains(Sfx.save)));
      }
    });
  });

  test('haptic leve ao receber carta (CardsDealt com as suas, compra sua)', () {
    final dealt = all.where((b) => b.event.type == 'CardsDealt');
    for (final b in dealt) {
      final mine =
          (b.event.payload as CardsDealtPayload).yourCards?.isNotEmpty ?? false;
      expect(b.beat.haptics.contains(HapticKind.light), mine);
    }
  });

  test('o sorteio do limite só sai do LimitRolled, com o valor do evento', () {
    final rolls = all.where(
      (b) => b.beat.cues.whereType<LimitRollCue>().isNotEmpty,
    );
    expect(rolls, isNotEmpty);
    for (final b in rolls) {
      expect(b.event.type, 'LimitRolled');
      expect(
        b.beat.cues.whereType<LimitRollCue>().single.limit,
        (b.event.payload as LimitRolledPayload).limit,
      );
    }
  });

  test(
    'TableSnapshot não tem batida (a fila limpa e renderiza sem animar)',
    () {
      final snap = stateAfter('04-aposta-call-compra', 1);
      expect(snap.lastEvent!.type, 'TableSnapshot');
      expect(beatFor(null, snap), isNull);
    },
  );

  test('fichas voando: de 1 a 6 por aposta', () {
    for (final b in all) {
      for (final c in b.beat.cues.whereType<ChipFlightCue>()) {
        expect(c.count, inInclusiveRange(1, kMaxFlyingChips));
      }
    }
  });

  group('os 17 SFX', () {
    test('cada um aponta para um .ogg que existe', () {
      expect(Sfx.values, hasLength(17));
      for (final s in Sfx.values) {
        expect(File(s.asset).existsSync(), isTrue, reason: s.asset);
      }
    });

    test('cada um está registrado no pubspec.yaml', () {
      final pubspec = File('pubspec.yaml').readAsStringSync();
      for (final s in Sfx.values) {
        expect(pubspec, contains('- ${s.asset}'), reason: s.asset);
      }
      // a pasta inteira levaria o `sources.json` (origem dos takes) para o bundle
      expect(pubspec, isNot(contains('- assets/sfx/\n')));
    });

    test('as 15 da mesa têm gatilho nas fixtures ou num teste acima', () {
      final heard = <Sfx>{for (final b in all) ...b.beat.sounds};
      // win e save: testes sintéticos acima; tick: table_fx_test (relógio); ui: ajustes;
      // purchase: loja/recompensas (M4)
      expect(
        heard,
        containsAll(<Sfx>{
          Sfx.shuffle,
          Sfx.deal,
          Sfx.flip,
          Sfx.chip,
          Sfx.chipsCollect,
          Sfx.check,
          Sfx.fold,
          Sfx.allin,
          Sfx.turn,
          Sfx.bust,
          Sfx.phase,
          Sfx.reveal,
        }),
      );
    });
  });
}
