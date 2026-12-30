/// Coreografia das cartas no fim da mão (`docs/05` §5.1, M3-T18): quem vira primeiro na revelação
/// e no showdown, e quem tem a melhor mão. Funções puras, testadas sem widget.
///
/// Só **enfeita** (`AGENTS.md` §4, regra 1): a ordem do flip é cosmética (o evento é único) e a
/// melhor mão é a que o servidor premiou no `PotsAwarded`; o cliente não ranqueia mãos.
library;

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../contracts/contracts.dart';
import '../state/table_reducer.dart' show TablePhases;
import '../state/table_state.dart';
import '../state/table_store.dart';
import 'juice_cues.dart';

/// Atraso do flip das cartas do assento [seat] causado pelo **último evento** de [s]:
/// - `CardsRevealed`: 40 ms por posição, em ordem horária a partir do jogador local;
/// - `ShowdownRevealed`: 120 ms por assento, na mesma ordem;
/// - qualquer outro evento: zero (e o assento fora do evento também).
///
/// O jogador local não conta na fila (as cartas dele já estão abertas para ele e não viram), então
/// o primeiro oponente a virar não espera por ninguém.
Duration flipDelayFor(TableState? s, int seat) {
  final e = s?.lastEvent;
  if (s == null || e == null) return Duration.zero;
  final (List<int> seats, Duration stagger) = switch (e.payload) {
    CardsRevealedPayload(:final reveals) => (
      <int>[for (final r in reveals) r.seat],
      kRevealStagger,
    ),
    ShowdownRevealedPayload(:final hands) => (
      <int>[for (final h in hands) h.seat],
      kShowdownStagger,
    ),
    _ => (const <int>[], Duration.zero),
  };
  if (!seats.contains(seat)) return Duration.zero;
  final you = s.yourSeat;
  final n = s.view.seats.length;
  int clockwise(int x) => n == 0 ? x : (x - you + n) % n;
  final ahead = seats
      .where((x) => x != you && clockwise(x) < clockwise(seat))
      .length;
  return stagger * ahead;
}

/// Os assentos da "melhor mão" do showdown: quem o servidor premiou no pote principal. Vazio
/// durante a contagem do Showdown (D-305), sem showdown (`byForfeit`) e antes do pagamento.
Set<int> bestHandSeats(TableState? s) {
  if (s == null || isCountingShowdown(s)) return const {};
  final awards = s.awards;
  final showdown = s.showdown;
  if (awards != null && showdown != null && !awards.byForfeit) {
    if (awards.pots.isEmpty) return const {};
    final main = awards.pots.reduce((a, b) => a.index <= b.index ? a : b);
    final shown = <int>{for (final h in showdown.hands) h.seat};
    return <int>{
      for (final w in main.winners)
        if (shown.contains(w.seat)) w.seat,
    };
  }
  // Reconexão em Payout: sem `awards`/`showdown` em memória, usa `results` do snapshot se houve
  // disputa (mais de um participante não desistiu).
  final results = s.view.results;
  if (s.view.phase == TablePhases.payout && results != null) {
    final contenders = results.where((r) => r.outcome != 'Fold').length;
    if (contenders < 2) return const {};
    return <int>{
      for (final r in results)
        if (r.outcome == 'Win' || r.outcome == 'Split') r.seat,
    };
  }
  return const {};
}

/// Atraso de flip do assento [seat] (ver [flipDelayFor]).
final flipDelayProvider = Provider.family<Duration, int>(
  (ref, seat) =>
      ref.watch(tableStoreProvider.select((s) => flipDelayFor(s, seat))),
);

/// Se o assento [seat] tem a melhor mão do showdown (ver [bestHandSeats]).
final isBestHandProvider = Provider.family<bool, int>(
  (ref, seat) => ref.watch(
    tableStoreProvider.select((s) => bestHandSeats(s).contains(seat)),
  ),
);
