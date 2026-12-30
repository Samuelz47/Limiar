/// Gatilhos de juice (`docs/05` §5 e §6): de cada evento aplicado pelo `TableStore`, quais sons,
/// haptics e efeitos visuais tocam. Função pura, testada sem widget.
///
/// Regra de ouro 1 (`AGENTS.md` §4): aqui nada decide jogo. Os gatilhos leem o que o evento trouxe
/// (ação, assento, vencedores, `busted`). A única conta é cosmética e de `docs/05`: a **soma local
/// da própria mão** (já exibida na `HandInfo`) contra o limite, para o shake de estouro e o
/// "SALVO!" (`docs/05` §5.2: "sua soma local > L"). Quantidade de fichas voando e de sons de
/// distribuição são enfeite, nunca estado.
library;

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart' show Color;

import '../../../app/theme/tokens.dart';
import '../../../contracts/contracts.dart';
import '../../../core/audio/sfx_service.dart';
import '../state/table_state.dart';
import 'haptics.dart';

/// Um efeito, com atraso relativo ao começo da batida.
@immutable
sealed class JuiceCue {
  const JuiceCue({this.delay = Duration.zero});

  final Duration delay;
}

final class SfxCue extends JuiceCue {
  const SfxCue(this.sfx, {super.delay});

  final Sfx sfx;

  @override
  bool operator ==(Object other) =>
      other is SfxCue && other.sfx == sfx && other.delay == delay;

  @override
  int get hashCode => Object.hash(sfx, delay);

  @override
  String toString() => 'SfxCue(${sfx.name}, ${delay.inMilliseconds}ms)';
}

final class HapticCue extends JuiceCue {
  const HapticCue(this.kind, {super.delay});

  final HapticKind kind;

  @override
  bool operator ==(Object other) =>
      other is HapticCue && other.kind == kind && other.delay == delay;

  @override
  int get hashCode => Object.hash(kind, delay);

  @override
  String toString() => 'HapticCue(${kind.name})';
}

/// Screen shake (`docs/05` §5.2). Desligado por "Reduzir movimento".
final class ShakeCue extends JuiceCue {
  const ShakeCue(this.duration, this.amplitudeAp, {super.delay});

  final Duration duration;
  final double amplitudeAp;

  /// All-in próprio: 200 ms, 3 ap. All-in alheio: 120 ms, 2 ap. Estouro: 280 ms, 4 ap.
  static const ShakeCue allInYours = ShakeCue(Duration(milliseconds: 200), 3);
  static const ShakeCue allInOther = ShakeCue(Duration(milliseconds: 120), 2);
  static const ShakeCue bust = ShakeCue(Duration(milliseconds: 280), 4);
}

/// `uPulse` do feltro: 0 → [peak] → 0 em [duration].
final class PulseCue extends JuiceCue {
  const PulseCue(this.color, this.peak, this.duration, {super.delay});

  final Color color;
  final double peak;
  final Duration duration;

  /// Estouro: carmesim 0 → 0,6 → 0 (350 ms).
  static const PulseCue bust = PulseCue(
    LimiarColors.crimson800,
    0.6,
    Duration(milliseconds: 350),
  );

  /// Vitória: dourado 0,35.
  static const PulseCue win = PulseCue(
    LimiarColors.gold500,
    0.35,
    Duration(milliseconds: 600),
  );
}

/// Fichas voando em arco (`docs/05` §5.2). [fromSeat]/[toSeat] `null` = o pote.
final class ChipFlightCue extends JuiceCue {
  const ChipFlightCue({
    this.fromSeat,
    this.toSeat,
    required this.count,
    super.delay,
  }) : assert(count >= 1 && count <= kMaxFlyingChips);

  final int? fromSeat;
  final int? toSeat;
  final int count;
}

/// 12 partículas `spark` saindo do pote (vitória).
final class SparksCue extends JuiceCue {
  const SparksCue({this.count = 12, super.delay});

  final int count;
}

/// A placa do limite cicla 5–12 por 600 ms e para em [limit] (só depois do `LimitRolled`).
final class LimitRollCue extends JuiceCue {
  const LimitRollCue(this.limit, {super.delay});

  final int limit;
}

/// Toast curto sobre a mesa ("SALVO!").
final class ToastCue extends JuiceCue {
  const ToastCue(this.text, {super.delay});

  final String text;
}

/// O contorno `jade400` da carta −1 que salvou você, pulsando 2× (`docs/05` §5.2, "Salvo pelo −1").
/// Vem junto do [ToastCue] "SALVO!"; o leque da mão desenha.
final class SavedGlowCue extends JuiceCue {
  const SavedGlowCue({super.delay});

  /// Duração dos 2 pulsos.
  static const Duration duration = Duration(milliseconds: 900);
}

/// Tudo o que um evento dispara. [occupancy] é quanto a fila espera antes da próxima batida;
/// [immediate] fura a fila (início do seu turno: o jogador nunca perde tempo por animação).
@immutable
final class JuiceBeat {
  const JuiceBeat(
    this.cues, {
    this.occupancy = Duration.zero,
    this.immediate = false,
    this.label = '',
  });

  final List<JuiceCue> cues;
  final Duration occupancy;
  final bool immediate;

  /// Tipo do evento (diagnóstico e testes).
  final String label;

  Iterable<Sfx> get sounds => cues.whereType<SfxCue>().map((c) => c.sfx);
  Iterable<HapticKind> get haptics =>
      cues.whereType<HapticCue>().map((c) => c.kind);

  @override
  String toString() => 'JuiceBeat($label, $cues)';
}

/// Máximo de fichas num voo (`docs/05` §5.2: de 1 a 6 sprites).
const int kMaxFlyingChips = 6;

/// Duração de um voo de ficha e intervalo entre fichas (`docs/05` §5.2).
const Duration kChipFlight = Duration(milliseconds: 300);
const Duration kChipStagger = Duration(milliseconds: 40);

/// Duração do sorteio do limite.
const Duration kLimitRoll = Duration(milliseconds: 600);

/// Intervalo entre cartas distribuídas (`CardMotion.dealStagger`).
const Duration kDealStagger = Duration(milliseconds: 70);

/// Revelação simultânea: 40 ms em ordem horária. Showdown: 120 ms por assento.
const Duration kRevealStagger = Duration(milliseconds: 40);
const Duration kShowdownStagger = Duration(milliseconds: 120);

/// A batida de [after.lastEvent], ou `null` se o evento não tem juice. `TableSnapshot` não tem
/// batida: ele limpa a fila (`docs/05` §5.3).
JuiceBeat? beatFor(TableState? before, TableState after) {
  final e = after.lastEvent;
  if (e == null) return null;
  final you = after.yourSeat;
  final p = e.payload;
  return switch (p) {
    HandStartedPayload() => const JuiceBeat(
      <JuiceCue>[SfxCue(Sfx.shuffle)],
      occupancy: Duration(milliseconds: 300),
      label: 'HandStarted',
    ),
    AntesPostedPayload() => _chipsToPot(
      <int>[for (final a in p.posted) a.seat],
      label: 'AntesPosted',
      collect: true,
    ),
    LimitRolledPayload() => JuiceBeat(
      <JuiceCue>[LimitRollCue(p.limit)],
      occupancy: kLimitRoll,
      label: 'LimitRolled',
    ),
    CardsDealtPayload() => _dealt(before, after, p),
    CardsRevealedPayload() => JuiceBeat(
      <JuiceCue>[
        const SfxCue(Sfx.phase),
        for (var i = 0; i < p.reveals.length && i < 6; i++)
          SfxCue(Sfx.flip, delay: kRevealStagger * i),
      ],
      occupancy: const Duration(milliseconds: 200),
      label: 'CardsRevealed',
    ),
    TurnStartedPayload() when p.seat == you => const JuiceBeat(
      <JuiceCue>[SfxCue(Sfx.turn), HapticCue(HapticKind.medium)],
      immediate: true,
      label: 'TurnStarted',
    ),
    BetPlacedPayload() => _bet(after, p, you),
    BettingRoundEndedPayload() when p.pots.isNotEmpty || p.round == 1 =>
      JuiceBeat(
        <JuiceCue>[
          if (p.pots.isNotEmpty) const SfxCue(Sfx.chipsCollect),
          if (p.round == 1) const SfxCue(Sfx.phase),
        ],
        occupancy: const Duration(milliseconds: 300),
        label: 'BettingRoundEnded',
      ),
    PlayerHitPayload() => _hit(before, after, p, you),
    HitPhaseEndedPayload() => const JuiceBeat(
      <JuiceCue>[SfxCue(Sfx.phase)],
      immediate: true,
      label: 'HitPhaseEnded',
    ),
    ShowdownRevealedPayload() => JuiceBeat(
      <JuiceCue>[
        const SfxCue(Sfx.reveal),
        for (var i = 0; i < p.hands.length && i < 6; i++)
          SfxCue(Sfx.flip, delay: kShowdownStagger * i),
      ],
      immediate: true,
      label: 'ShowdownRevealed',
    ),
    // Durante a contagem do Showdown (D-305), nenhum sinal do desfecho toca no PotsAwarded:
    // a batida de pagamento só dispara ao cruzar `payoutAt` (ou direto por W.O.).
    PotsAwardedPayload() =>
      isCountingShowdown(after) ? null : payoutBeatFor(after),
    _ => null,
  };
}

/// Fichas de [seats] ao pote; com [collect], a cascata de "potes formados" quando elas pousam.
JuiceBeat _chipsToPot(
  List<int> seats, {
  required String label,
  bool collect = false,
}) => JuiceBeat(
  <JuiceCue>[
    for (final s in seats) ChipFlightCue(fromSeat: s, count: 1),
    if (collect) const SfxCue(Sfx.chipsCollect, delay: kChipFlight),
  ],
  occupancy: kChipFlight + const Duration(milliseconds: 100),
  label: label,
);

JuiceBeat _dealt(TableState? before, TableState after, CardsDealtPayload p) {
  // Quantas cartas saíram do baralho (só para o número de "fsst"; o estado vem do evento).
  final out = (before?.view.deckCount ?? 0) - p.deckCount;
  final count = out <= 0 ? 3 : out.clamp(1, 18);
  return JuiceBeat(
    <JuiceCue>[
      for (var i = 0; i < count; i++) SfxCue(Sfx.deal, delay: kDealStagger * i),
      if (p.yourCards?.isNotEmpty ?? false) const HapticCue(HapticKind.light),
    ],
    occupancy: kDealStagger * count + const Duration(milliseconds: 150),
    label: 'CardsDealt',
  );
}

JuiceBeat? _bet(TableState after, BetPlacedPayload p, int you) {
  final yours = p.seat == you;
  final chips = _chipCount(p.chipsAdded, after.view.ante);
  return switch (p.action) {
    BetAction.fold => const JuiceBeat(
      <JuiceCue>[SfxCue(Sfx.fold)],
      occupancy: Duration(milliseconds: 220),
      label: 'BetPlaced.fold',
    ),
    BetAction.check => const JuiceBeat(
      <JuiceCue>[SfxCue(Sfx.check)],
      occupancy: Duration(milliseconds: 150),
      label: 'BetPlaced.check',
    ),
    BetAction.allIn => JuiceBeat(
      <JuiceCue>[
        const SfxCue(Sfx.allin),
        if (yours) ShakeCue.allInYours else ShakeCue.allInOther,
        if (yours) const HapticCue(HapticKind.heavy),
        if (chips > 0) ChipFlightCue(fromSeat: p.seat, count: chips),
      ],
      occupancy: kChipFlight + const Duration(milliseconds: 100),
      label: 'BetPlaced.allIn',
    ),
    BetAction.bet || BetAction.call || BetAction.raise => JuiceBeat(
      <JuiceCue>[
        if (chips > 0) ChipFlightCue(fromSeat: p.seat, count: chips),
        // a ficha "bate" quando pousa no pote
        const SfxCue(Sfx.chip, delay: kChipFlight),
        if (yours) const HapticCue(HapticKind.light, delay: kChipFlight),
      ],
      occupancy: kChipFlight + const Duration(milliseconds: 100),
      label: 'BetPlaced.${p.action.wire}',
    ),
  };
}

/// 1 a 6 fichas, uma por ante apostado (enfeite).
int _chipCount(int chipsAdded, int ante) {
  if (chipsAdded <= 0) return 0;
  final per = ante <= 0 ? 1 : ante;
  return ((chipsAdded + per - 1) ~/ per).clamp(1, kMaxFlyingChips);
}

JuiceBeat _hit(
  TableState? before,
  TableState after,
  PlayerHitPayload p,
  int you,
) {
  final cues = <JuiceCue>[
    const SfxCue(Sfx.deal),
    const SfxCue(Sfx.flip, delay: Duration(milliseconds: 150)),
  ];
  if (p.seat == you) {
    cues.add(const HapticCue(HapticKind.light));
    final limit = after.view.limit;
    final was = before == null ? null : ownSum(before);
    final now = ownSum(after);
    if (limit != null && was != null && now != null) {
      const at = Duration(milliseconds: 200);
      if (was <= limit && now > limit) {
        cues.addAll(const <JuiceCue>[
          SfxCue(Sfx.bust, delay: at),
          HapticCue(HapticKind.bust, delay: at),
          ShakeCue(Duration(milliseconds: 280), 4, delay: at),
          PulseCue(
            LimiarColors.crimson800,
            0.6,
            Duration(milliseconds: 350),
            delay: at,
          ),
        ]);
      } else if (was > limit && now <= limit) {
        cues.addAll(const <JuiceCue>[
          SfxCue(Sfx.save, delay: at),
          ToastCue('SALVO!', delay: at),
          SavedGlowCue(delay: at),
        ]);
      }
    }
  }
  return JuiceBeat(
    cues,
    occupancy: const Duration(milliseconds: 300),
    label: 'PlayerHit',
  );
}

/// Soma das **suas** cartas abertas para você (a mesma da `HandInfo`, só para exibir/enfeitar).
int? ownSum(TableState s) {
  final cards = s.you?.cards;
  if (cards == null || cards.isEmpty) return null;
  var sum = 0;
  for (final c in cards) {
    switch (c) {
      case OwnCardDto(:final value):
        sum += value;
      case PublicCardDto(:final value):
        sum += value;
      default:
        return null;
    }
  }
  return sum;
}

/// Batida de pagamento (`Payout`, D-305): fichas voando para os premiados, `chipsCollect` e —
/// somente quando o servidor enviou `results` com vitória local (`outcome == 'Win'`) e ganho
/// líquido positivo (`net > 0`) — `Sfx.win`, vibração forte, faíscas e pulso dourado. Sem
/// `results`, nunca infere vitória nem ganho líquido.
JuiceBeat payoutBeatFor(TableState after, {bool immediate = false}) {
  final winners = <int>{};
  final awards = after.awards;
  if (awards != null) {
    for (final pot in awards.pots) {
      for (final w in pot.winners) {
        winners.add(w.seat);
      }
    }
  } else if (after.view.results case final results?) {
    for (final r in results) {
      if (r.received > 0) winners.add(r.seat);
    }
  }
  final local = handResultFor(after, after.yourSeat);
  final celebrate = local != null && local.outcome == 'Win' && local.net > 0;
  return JuiceBeat(
    <JuiceCue>[
      for (final w in winners) ChipFlightCue(toSeat: w, count: 3),
      const SfxCue(Sfx.chipsCollect),
      if (celebrate) ...const <JuiceCue>[
        SfxCue(Sfx.win, delay: kChipFlight),
        HapticCue(HapticKind.heavy, delay: kChipFlight),
        SparksCue(),
        PulseCue.win,
      ],
    ],
    occupancy: const Duration(milliseconds: 600),
    immediate: immediate,
    label: 'PotsAwarded',
  );
}
