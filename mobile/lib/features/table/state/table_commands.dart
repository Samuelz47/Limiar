/// Porta dos comandos de mesa (`PlaceBet`, `HitOrStay`, `ChooseReveal`, `Rebuy`) usada pela barra
/// de ações (M3-T8). A UI só entrega **intenções**; o servidor valida tudo (`AGENTS.md` §4, regra 1).
///
/// O `commandId` chega pronto de quem chama: a UI o cria **uma vez por toque** e a implementação
/// real o repassa ao [CommandOutbox], que reenvia o mesmo comando (mesmo `commandId`, mesmo JSON)
/// depois de uma queda de conexão, sem duplicar a ação (`docs/03` §3.3, MOB-05).
library;

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../../contracts/contracts.dart';
import '../../../core/lifecycle/command_outbox.dart';
import '../../../core/net/hub_client.dart';

abstract interface class TableCommands {
  Future<CommandAck> chooseReveal({
    required String commandId,
    required String tableId,
    required String handId,
    required int slot,
  });

  Future<CommandAck> placeBet({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required BetAction action,
    int? amount,
  });

  Future<CommandAck> hitOrStay({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required HitDecision decision,
  });

  Future<CommandAck> rebuy({
    required String commandId,
    required String tableId,
    required int amount,
  });

  Future<CommandAck> setLeaveAfterHand({
    required String commandId,
    required String tableId,
    required String handId,
    required bool enabled,
  });
}

/// Comandos pelo [HubClient], todos via [CommandOutbox.send]. Cada método monta o comando **uma
/// vez** e o closure entregue ao outbox o reenvia igual.
final class HubTableCommands implements TableCommands {
  HubTableCommands({required this.hub, required this.outbox});

  final HubClient hub;
  final CommandOutbox outbox;

  @override
  Future<CommandAck> chooseReveal({
    required String commandId,
    required String tableId,
    required String handId,
    required int slot,
  }) {
    final cmd = ChooseRevealCommand(
      commandId: commandId,
      tableId: tableId,
      handId: handId,
      slot: slot,
    );
    return outbox.send(commandId, () => hub.chooseReveal(cmd));
  }

  @override
  Future<CommandAck> placeBet({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required BetAction action,
    int? amount,
  }) {
    final cmd = PlaceBetCommand(
      commandId: commandId,
      tableId: tableId,
      handId: handId,
      turnId: turnId,
      action: action,
      amount: amount,
    );
    return outbox.send(commandId, () => hub.placeBet(cmd));
  }

  @override
  Future<CommandAck> hitOrStay({
    required String commandId,
    required String tableId,
    required String handId,
    required int turnId,
    required HitDecision decision,
  }) {
    final cmd = HitOrStayCommand(
      commandId: commandId,
      tableId: tableId,
      handId: handId,
      turnId: turnId,
      decision: decision,
    );
    return outbox.send(commandId, () => hub.hitOrStay(cmd));
  }

  @override
  Future<CommandAck> rebuy({
    required String commandId,
    required String tableId,
    required int amount,
  }) {
    final cmd = RebuyCommand(
      commandId: commandId,
      tableId: tableId,
      amount: amount,
    );
    return outbox.send(commandId, () => hub.rebuy(cmd));
  }

  @override
  Future<CommandAck> setLeaveAfterHand({
    required String commandId,
    required String tableId,
    required String handId,
    required bool enabled,
  }) {
    // Não passa pelo CommandOutbox: na reconexão o snapshot já traz o estado real
    // de `leaveAfterHand` e prevalece sobre um ack atrasado (docs/03 §3.3, D-305).
    final cmd = SetLeaveAfterHandCommand(
      commandId: commandId,
      tableId: tableId,
      handId: handId,
      enabled: enabled,
    );
    return hub.setLeaveAfterHand(cmd);
  }
}

/// Comandos de mesa. O app sobrescreve com [HubTableCommands]; sem isso (testes de layout), os
/// botões aparecem mas os toques não enviam nada.
final tableCommandsProvider = Provider<TableCommands?>((ref) => null);
