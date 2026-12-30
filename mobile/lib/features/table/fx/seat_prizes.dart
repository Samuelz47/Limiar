/// Quem ganhou a mão e quanto, para o destaque do assento (`docs/05` §4.4, D-049; P-61).
///
/// Só **repassa** o que o servidor mandou em `PotsAwarded.pots[*].winners` (`AGENTS.md` §4, regra
/// 1): um valor por pote em que o assento ganhou, na ordem do pote. O cliente não soma prêmios de
/// potes diferentes nem decide quem ganhou.
library;

import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../state/table_reducer.dart' show TablePhases;
import '../state/table_state.dart';
import '../state/table_store.dart';

/// Prêmios do assento, um por pote (vazio = não ganhou nada). Tem igualdade por valor para o
/// `select` do Riverpod só notificar quando a lista muda.
@immutable
final class SeatPrizes {
  const SeatPrizes(this.amounts);

  static const SeatPrizes none = SeatPrizes(<int>[]);

  /// `winners[].amount` do servidor, na ordem do `index` do pote.
  final List<int> amounts;

  bool get isEmpty => amounts.isEmpty;
  bool get isNotEmpty => amounts.isNotEmpty;

  @override
  bool operator ==(Object other) =>
      other is SeatPrizes && listEquals(other.amounts, amounts);

  @override
  int get hashCode => Object.hashAll(amounts);
}

/// Prêmios de [seat] no pagamento (nunca durante a contagem do Showdown, D-305).
SeatPrizes prizesFor(TableState? s, int seat) {
  if (s == null || isCountingShowdown(s)) return SeatPrizes.none;
  final awards = s.awards;
  if (awards != null) {
    final ordered = awards.pots.toList()
      ..sort((a, b) => a.index.compareTo(b.index));
    final amounts = <int>[
      for (final pot in ordered)
        for (final w in pot.winners)
          if (w.seat == seat) w.amount,
    ];
    return amounts.isEmpty ? SeatPrizes.none : SeatPrizes(amounts);
  }
  // Reconexão em Payout: `TableSnapshot` traz `results` (com `received` do servidor).
  if (s.view.phase == TablePhases.payout) {
    final r = handResultFor(s, seat);
    if (r != null && r.received > 0) return SeatPrizes(<int>[r.received]);
  }
  return SeatPrizes.none;
}

/// Prêmios do assento [seat] (ver [prizesFor]).
final seatPrizesProvider = Provider.family<SeatPrizes, int>(
  (ref, seat) =>
      ref.watch(tableStoreProvider.select((s) => prizesFor(s, seat))),
);
