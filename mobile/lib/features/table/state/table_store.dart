/// `TableStore` (Riverpod): cache do snapshot da mesa, atualizado pelos eventos do hub.
///
/// A ordem dos eventos é do `HubClient`/`EventSequencer` (M3-T4): o stream `events` só entrega
/// `v == last+1` ou um `TableSnapshot` (que repõe a base, inclusive o do `Resync`). O store aplica
/// cada um com `reduceTable` (table_reducer.dart) e expõe seletores por assento para a mesa reconstruir só o que mudou.
library;

import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../contracts/contracts.dart';
import '../layout/table_clock.dart';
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

/// Maior espera entre duas olhadas no relógio até o `payoutAt`: o `offset` pode mudar no meio
/// (amostras de `SyncClock` chegam depois do snapshot).
const Duration kPayoutPoll = Duration(milliseconds: 250);

/// Estado da mesa (`null` até o primeiro `TableSnapshot`).
final tableStoreProvider = NotifierProvider<TableStore, TableState?>(
  TableStore.new,
);

class TableStore extends Notifier<TableState?> {
  Timer? _payout;
  int _snapshotEpoch = 0;

  /// Increments on every `TableSnapshot` (and `clear`), so delayed command acks from before a
  /// resync/reconnect never overwrite the snapshot's `leaveAfterHand` (docs/03 §3.3, D-305).
  int get snapshotEpoch => _snapshotEpoch;

  @override
  TableState? build() {
    final sub = ref.watch(tableEventsProvider).listen(apply);
    ref.onDispose(sub.cancel);
    ref.onDispose(() => _payout?.cancel());
    return null;
  }

  /// Aplica um evento já ordenado (ou um snapshot, que substitui tudo).
  void apply(EventEnvelope e) {
    if (e.payload is TableSnapshotPayload) _snapshotEpoch++;
    var next = reducer.reduceTable(state, e);
    if (e.payload is TableSnapshotPayload &&
        next != null &&
        next.view.phase == reducer.TablePhases.showdown &&
        next.view.ending != null &&
        ref.read(serverClockProvider).remaining(next.view.ending!.payoutAt) ==
            Duration.zero) {
      next = reducer.enterPayout(next);
    }
    if (!identical(next, state)) state = next;
    _watchPayout();
  }

  /// Passa a fase a `Payout` quando o relógio do servidor chega no `ending.payoutAt`.
  void _watchPayout() {
    _payout?.cancel();
    _payout = null;
    final s = state;
    final ending = s?.view.ending;
    if (s == null ||
        ending == null ||
        s.view.phase != reducer.TablePhases.showdown) {
      return;
    }
    final left = ref.read(serverClockProvider).remaining(ending.payoutAt);
    if (left == Duration.zero) {
      state = reducer.enterPayout(s);
      return;
    }
    _payout = Timer(left < kPayoutPoll ? left : kPayoutPoll, _watchPayout);
  }

  /// Registra a escolha da própria carta depois do ack `ok` do `ChooseReveal`.
  void recordRevealChoice(int slot) {
    final s = state;
    if (s != null) state = reducer.recordRevealChoice(s, slot);
  }

  /// Registra a saída ao fim depois do ack `ok` do `SetLeaveAfterHand`, somente se nenhum
  /// `TableSnapshot` chegou depois de o comando sair (D-305).
  void confirmLeaveAfterHand({
    required String handId,
    required bool enabled,
    required int epoch,
  }) {
    if (epoch != _snapshotEpoch) return;
    final s = state;
    if (s != null) state = reducer.recordLeaveAfterHand(s, handId, enabled);
  }

  /// Esquece a mesa (saiu, foi removido, `Resync` → `NOT_SEATED`).
  void clear() {
    _snapshotEpoch++;
    state = null;
    _watchPayout();
  }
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

/// Horários de fim de mão (`payoutAt` e `nextHandAt`) enviados pelo servidor.
final endingProvider = Provider<HandEndingDto?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.ending)),
);

/// Resumos congelados da mão liquidada (`TableSnapshot.results` / `PotsAwarded.results`).
final resultsProvider = Provider<List<HandResultDto>?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.results)),
);

/// Resultado do próprio jogador, somente na fase `Payout` e nunca inferido sem `results`.
final localHandResultProvider = Provider<HandResultDto?>((ref) {
  return ref.watch(
    tableStoreProvider.select((s) {
      if (s == null || s.view.phase != reducer.TablePhases.payout) return null;
      return handResultFor(s, s.yourSeat);
    }),
  );
});

/// Marca privada de saída ao fim da mão (`null` = servidor antigo sem suporte).
final leaveAfterHandProvider = Provider<bool?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.view.leaveAfterHand)),
);

/// `true` se o jogador local participa da mão atual (D-305, SEC-D305-01).
final localInCurrentHandProvider = Provider<bool>(
  (ref) => ref.watch(tableStoreProvider.select(isLocalInCurrentHand)),
);

/// Rodada de apostas atual (1 ou 2), ou `null`.
final bettingRoundProvider = Provider<int?>(
  (ref) => ref.watch(tableStoreProvider.select((s) => s?.bettingRound)),
);

/// Stack a exibir para o assento [seat]: `stackBeforePayout` na contagem do Showdown, `stack` final
/// em Payout e nas demais fases (D-305).
final displayStackProvider = Provider.family<int?, int>(
  (ref, seat) =>
      ref.watch(tableStoreProvider.select((s) => displayStackFor(s, seat))),
);
