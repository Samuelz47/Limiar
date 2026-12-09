/// `TableStore` (Riverpod): cache do snapshot da mesa, atualizado pelos eventos do hub.
///
/// A ordem dos eventos é do `HubClient`/`EventSequencer` (M3-T4): o stream `events` só entrega
/// `v == last+1` ou um `TableSnapshot` (que repõe a base, inclusive o do `Resync`). O store aplica
/// cada um com `reduceTable` (table_reducer.dart) e expõe seletores por assento para a mesa reconstruir só o que mudou.
library;

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../contracts/contracts.dart';
import 'table_reducer.dart' as reducer;
import 'table_state.dart';

/// Eventos de mesa já ordenados. O app sobrescreve com `HubClient.events`:
///
/// ```dart
/// ProviderScope(overrides: [tableEventsProvider.overrideWithValue(hub.events)], child: …)
/// ```
final tableEventsProvider = Provider<Stream<EventEnvelope>>(
  (ref) => throw UnimplementedError(
    'tableEventsProvider: sobrescreva com HubClient.events no ProviderScope',
  ),
);

/// Estado da mesa (`null` até o primeiro `TableSnapshot`).
final tableStoreProvider =
    NotifierProvider<TableStore, TableState?>(TableStore.new);

class TableStore extends Notifier<TableState?> {
  @override
  TableState? build() {
    final sub = ref.watch(tableEventsProvider).listen(apply);
    ref.onDispose(sub.cancel);
    return null;
  }

  /// Aplica um evento já ordenado (ou um snapshot, que substitui tudo).
  void apply(EventEnvelope e) {
    final next = reducer.reduceTable(state, e);
    if (!identical(next, state)) state = next;
  }

  /// Registra a escolha da própria carta depois do ack `ok` do `ChooseReveal`.
  void recordRevealChoice(int slot) {
    final s = state;
    if (s != null) state = reducer.recordRevealChoice(s, slot);
  }

  /// Esquece a mesa (saiu, foi removido, `Resync` → `NOT_SEATED`).
  void clear() => state = null;
}

// ---------------------------------------------------------------- seletores

/// Assento [seat] (0..5). Só notifica quando esse assento muda.
final seatProvider = Provider.family<SeatDto?, int>(
  (ref, seat) => ref.watch(tableStoreProvider.select((s) => s?.seat(seat))),
);

/// Assento do próprio jogador.
final yourSeatProvider = Provider<int?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.yourSeat)),
);

/// Turno aberto (`Betting`/`HitOrStay`), ou `null`.
final turnProvider = Provider<TurnDto?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.turn)),
);

/// Turno aberto do assento [seat] (anel do timer em volta do avatar), ou `null`.
final seatTurnProvider = Provider.family<TurnDto?, int>((ref, seat) {
  final turn = ref.watch(turnProvider);
  return turn != null && turn.seat == seat ? turn : null;
});

/// `legal` do próprio turno, como o servidor mandou (`null` fora da vez ou se ele não mandou).
final yourLegalProvider = Provider<LegalDto?>((ref) {
  final you = ref.watch(yourSeatProvider);
  final turn = ref.watch(turnProvider);
  return turn != null && turn.seat == you ? turn.legal : null;
});

/// Fase e passo do snapshot (`Dealing`/`ChoosingReveal`, `Betting`, …).
final phaseProvider = Provider<({String phase, String? step})?>(
  (ref) => ref.watch(
    tableStoreProvider.select(
      (s) => s == null ? null : (phase: s.view.phase, step: s.view.step),
    ),
  ),
);

/// Limite da mão (grande no centro da mesa).
final limitProvider = Provider<int?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.limit)),
);

/// Potes do último `BuildPots` do servidor.
final potsProvider = Provider<List<PotDto>>(
  (ref) => ref.watch(
    tableStoreProvider.select((s) => s?.view.pots ?? const <PotDto>[]),
  ),
);

/// `BetPlaced.potTotal` da rodada em curso, ou `null`.
final potTotalProvider = Provider<int?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.potTotal)),
);

/// Aposta atual da rodada.
final currentBetProvider = Provider<int>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.currentBet ?? 0)),
);

/// Cartas no baralho.
final deckCountProvider = Provider<int>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.deckCount ?? 0)),
);

/// Janela de revelação (`Dealing.ChoosingReveal`), ou `null`.
final revealProvider = Provider<RevealWindowDto?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.reveal)),
);

/// Resultado do showdown da mão (totais, estouro, ranking: só do servidor).
final showdownProvider = Provider<ShowdownRevealedPayload?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.showdown)),
);

/// Prêmios da mão.
final awardsProvider = Provider<PotsAwardedPayload?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.awards)),
);

/// Oferta de recompra para este assento.
final rebuyOfferProvider = Provider<RebuyOfferPayload?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.rebuyOffer)),
);
