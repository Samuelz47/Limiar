/// Estado de interface da barra de ações e envio dos comandos (M3-T8).
///
/// Guarda só o que é da tela (carta tocada ainda não enviada, sheet aberto, botão "enviando",
/// toast). Legalidade, valores e prazos vêm do `TableStore` (snapshot/eventos do servidor); o
/// cliente nunca decide o que é permitido (`AGENTS.md` §4, regra 1). Cada toque cria **um**
/// `commandId` (`newCommandId`), e é esse id que o `CommandOutbox` reaproveita no reenvio.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../contracts/contracts.dart';
import '../../../core/lifecycle/command_outbox.dart';
import '../../../core/net/hub_client.dart' show newCommandId;
import '../../private_room/match_texts.dart';
import '../state/table_commands.dart';
import '../state/table_store.dart';

/// Quanto o toast de erro fica na tela.
const Duration kToastDuration = Duration(seconds: 3);

/// Identifica a ação em andamento (o botão fica "enviando").
abstract final class ActionKeys {
  static const String reveal = 'reveal';
  static const String fold = 'fold';
  static const String check = 'check';
  static const String call = 'call';
  static const String bet = 'bet';
  static const String hit = 'hit';
  static const String stay = 'stay';
  static const String rebuy = 'rebuy';
}

/// Quanto fica o toast com motivo (`error.reason`): é sobre dinheiro e tem duas frases.
const Duration kReasonToastDuration = Duration(seconds: 6);

/// Texto do `error.reason` (`docs/03` §3.4), ou `null` para motivo ausente ou desconhecido (aí vale
/// o texto do `code`).
String? actionReasonText(String? reason) => switch (reason) {
  ErrorReasons.rebuyPending => 'A recompra não entrou na mesa. Se o valor saiu da carteira, ele volta sozinho.',
  ErrorReasons.tableSuspended =>
    'Esta mesa vai encerrar. Não há recompra nela.',
  _ => null,
};

/// Texto PT-BR de um erro de comando de mesa (`docs/03` §3.4). Texto próprio do app: a mensagem
/// do servidor não vai direto para a tela.
String actionErrorText(String code) => switch (code) {
  ErrorCodes.staleTurn ||
  ErrorCodes.notYourTurn => 'Essa vez já passou. Aguarde a mesa.',
  ErrorCodes.wrongPhase => 'Essa ação não vale agora.',
  ErrorCodes.illegalAction => 'Ação indisponível agora.',
  ErrorCodes.invalidAmount => 'Valor inválido. Ajuste e tente de novo.',
  ErrorCodes.rateLimited => 'Calma! Muitos toques seguidos.',
  ErrorCodes.notSeated => 'Você não está mais nessa mesa.',
  ErrorCodes.insufficientBalance => 'Fichas insuficientes.',
  ErrorCodes.clientOutdated => 'Atualize o app para continuar jogando.',
  ErrorCodes.serverDraining => 'Servidor em manutenção. Tente em instantes.',
  // recompra recusada na partida entre amigos (`03` §3.12.10)
  'PRIVATE_LOSS_LIMIT' ||
  'STORE_ACCOUNT_REQUIRED' ||
  'CHIP_DEBT' ||
  'ENTRY_NOT_ALLOWED' => rebuyRefusalText(code)!,
  _ => 'Não foi possível concluir. Tente de novo.',
};

const String kNotConfirmedText = 'Sem confirmação do servidor. Aguarde a mesa.';
const String kConnectionText = 'Sem conexão com o servidor. Tente de novo.';

typedef HandTurn = ({String handId, int turnId});

@immutable
final class ActionUiState {
  const ActionUiState({
    this.pendingReveal,
    this.sheetTurn,
    this.sending,
    this.actedTurn,
    this.leaveAfterHandPending = false,
    this.toast,
  });

  /// Carta tocada para mostrar e ainda não enviada (ou já enviada; o servidor confirma pelo ack).
  final ({String handId, int slot})? pendingReveal;

  /// Turno para o qual o sheet de aposta foi aberto (some sozinho se o turno mudar).
  final HandTurn? sheetTurn;

  /// Ação em andamento (um [ActionKeys]); enquanto houver uma, nenhuma outra sai.
  final String? sending;

  /// Último turno em que o servidor já aceitou uma ação: os botões ficam desligados até o turno
  /// mudar (o evento seguinte pode chegar depois do ack).
  final HandTurn? actedTurn;

  /// `SetLeaveAfterHand` enviado e aguardando ack do servidor (evita repetir o comando, D-305).
  final bool leaveAfterHandPending;

  /// Mensagem curta de erro, ou `null`.
  final String? toast;

  ActionUiState copyWith({
    Object? pendingReveal = _keep,
    Object? sheetTurn = _keep,
    Object? sending = _keep,
    Object? actedTurn = _keep,
    bool? leaveAfterHandPending,
    Object? toast = _keep,
  }) => ActionUiState(
    pendingReveal: identical(pendingReveal, _keep)
        ? this.pendingReveal
        : pendingReveal as ({String handId, int slot})?,
    sheetTurn: identical(sheetTurn, _keep)
        ? this.sheetTurn
        : sheetTurn as HandTurn?,
    sending: identical(sending, _keep) ? this.sending : sending as String?,
    actedTurn: identical(actedTurn, _keep)
        ? this.actedTurn
        : actedTurn as HandTurn?,
    leaveAfterHandPending:
        leaveAfterHandPending ?? this.leaveAfterHandPending,
    toast: identical(toast, _keep) ? this.toast : toast as String?,
  );
}

const Object _keep = Object();

final actionControllerProvider =
    NotifierProvider<ActionController, ActionUiState>(ActionController.new);

class ActionController extends Notifier<ActionUiState> {
  Timer? _toastTimer;

  @override
  ActionUiState build() {
    ref.onDispose(() => _toastTimer?.cancel());
    return const ActionUiState();
  }

  // ------------------------------------------------------------------ sheet

  /// Abre o sheet de aposta para o turno aberto (só do seu turno).
  void openBetSheet() {
    final t = ref.read(tableStoreProvider);
    final turn = t?.view.turn;
    final handId = t?.handId;
    if (t == null || turn == null || handId == null) return;
    if (turn.seat != t.yourSeat || state.sending != null) return;
    state = state.copyWith(sheetTurn: (handId: handId, turnId: turn.turnId));
  }

  void closeBetSheet() {
    if (state.sheetTurn != null) state = state.copyWith(sheetTurn: null);
  }

  // ----------------------------------------------------------- escolha da revelada

  /// Toque numa carta sua durante a janela de revelação: só marca a seleção (a carta sobe);
  /// o envio é do `MOSTRAR`. Dá para trocar até o fim do tempo.
  void selectSlot(int slot) {
    final t = ref.read(tableStoreProvider);
    final handId = t?.handId;
    if (t == null || handId == null || t.view.reveal?.yourChoice == null) {
      return;
    }
    state = state.copyWith(pendingReveal: (handId: handId, slot: slot));
  }

  /// `ChooseReveal` com a carta selecionada. No ack `ok`, registra a escolha no store.
  Future<void> confirmReveal() async {
    final t = ref.read(tableStoreProvider);
    final pending = state.pendingReveal;
    if (t == null || pending == null || pending.handId != t.handId) return;
    final slot = pending.slot;
    final ok = await _send(
      ActionKeys.reveal,
      (id, cmds) => cmds.chooseReveal(
        commandId: id,
        tableId: t.tableId,
        handId: pending.handId,
        slot: slot,
      ),
    );
    if (ok && ref.mounted) {
      ref.read(tableStoreProvider.notifier).recordRevealChoice(slot);
    }
  }

  // ------------------------------------------------------------------ apostas

  /// `PlaceBet`. [amount] só vai em `bet`/`raise` (total da aposta na rodada, como no contrato).
  Future<void> placeBet(String key, BetAction action, {int? amount}) async {
    final t = ref.read(tableStoreProvider);
    final turn = t?.view.turn;
    final handId = t?.handId;
    if (t == null || turn == null || handId == null) return;
    if (turn.seat != t.yourSeat) return;
    final ok = await _send(
      key,
      (id, cmds) => cmds.placeBet(
        commandId: id,
        tableId: t.tableId,
        handId: handId,
        turnId: turn.turnId,
        action: action,
        amount: amount,
      ),
      turn: (handId: handId, turnId: turn.turnId),
    );
    if (ok && ref.mounted) closeBetSheet();
  }

  /// `HitOrStay`.
  Future<void> hitOrStay(HitDecision decision) async {
    final t = ref.read(tableStoreProvider);
    final turn = t?.view.turn;
    final handId = t?.handId;
    if (t == null || turn == null || handId == null) return;
    if (turn.seat != t.yourSeat) return;
    await _send(
      decision == HitDecision.hit ? ActionKeys.hit : ActionKeys.stay,
      (id, cmds) => cmds.hitOrStay(
        commandId: id,
        tableId: t.tableId,
        handId: handId,
        turnId: turn.turnId,
        decision: decision,
      ),
      turn: (handId: handId, turnId: turn.turnId),
    );
  }

  /// `Rebuy` com o valor escolhido no sheet de recompra.
  Future<void> rebuy(int amount) async {
    final t = ref.read(tableStoreProvider);
    if (t == null) return;
    await _send(
      ActionKeys.rebuy,
      (id, cmds) =>
          cmds.rebuy(commandId: id, tableId: t.tableId, amount: amount),
    );
  }

  /// `SetLeaveAfterHand`: agenda (`enabled: true`) ou cancela (`enabled: false`) a saída ao fim
  /// da mão identificada (D-305). Não repete enquanto aguarda ack; só confirma após ack `ok`, e
  /// um `TableSnapshot` recebido no meio prevalece sobre ack atrasado. Erro nunca vira `LeaveTable`.
  Future<void> setLeaveAfterHand(bool enabled) async {
    final cmds = ref.read(tableCommandsProvider);
    final store = ref.read(tableStoreProvider.notifier);
    final t = ref.read(tableStoreProvider);
    final handId = t?.handId;
    if (cmds == null ||
        t == null ||
        handId == null ||
        t.view.leaveAfterHand == null ||
        state.leaveAfterHandPending) {
      return;
    }
    final epoch = store.snapshotEpoch;
    final id = newCommandId();
    state = state.copyWith(leaveAfterHandPending: true, toast: null);
    CommandAck? ack;
    String? error;
    try {
      ack = await cmds.setLeaveAfterHand(
        commandId: id,
        tableId: t.tableId,
        handId: handId,
        enabled: enabled,
      );
    } on CommandNotConfirmedException {
      error = kNotConfirmedText;
    } catch (_) {
      error = kConnectionText;
    }
    if (!ref.mounted) return;
    final ok = ack != null && ack.ok;
    var duration = kToastDuration;
    if (!ok && error == null) {
      final code = ack?.error?.code ?? '';
      final reason = actionReasonText(ack?.error?.reason);
      if (reason != null || rebuyRefusalText(code) != null) {
        duration = kReasonToastDuration;
      }
      error = reason ?? actionErrorText(code);
    }
    state = state.copyWith(leaveAfterHandPending: false);
    if (ok) {
      store.confirmLeaveAfterHand(
        handId: handId,
        enabled: enabled,
        epoch: epoch,
      );
    } else if (error != null) {
      _showToast(error, duration);
    }
  }

  // ------------------------------------------------------------------ envio

  /// Cria o `commandId` **uma vez**, marca [key] como "enviando" até o ack e devolve se o
  /// servidor aceitou. Com erro, volta ao normal e mostra um toast curto.
  Future<bool> _send(
    String key,
    Future<CommandAck> Function(String commandId, TableCommands cmds) call, {
    HandTurn? turn,
  }) async {
    final cmds = ref.read(tableCommandsProvider);
    if (cmds == null || state.sending != null) return false;
    final id = newCommandId();
    state = state.copyWith(sending: key, toast: null);
    CommandAck? ack;
    String? error;
    try {
      ack = await call(id, cmds);
    } on CommandNotConfirmedException {
      error = kNotConfirmedText;
    } catch (_) {
      error = kConnectionText;
    }
    if (!ref.mounted) return false;
    final ok = ack != null && ack.ok;
    var duration = kToastDuration;
    if (!ok && error == null) {
      final code = ack?.error?.code ?? '';
      final reason = actionReasonText(ack?.error?.reason);
      if (reason != null || rebuyRefusalText(code) != null) {
        duration = kReasonToastDuration;
      }
      error = reason ?? actionErrorText(code);
    }
    state = state.copyWith(
      sending: null,
      actedTurn: ok && turn != null ? turn : state.actedTurn,
    );
    if (error != null) _showToast(error, duration);
    return ok;
  }

  void _showToast(String text, Duration duration) {
    _toastTimer?.cancel();
    state = state.copyWith(toast: text);
    _toastTimer = Timer(duration, () {
      if (ref.mounted) state = state.copyWith(toast: null);
    });
  }
}
