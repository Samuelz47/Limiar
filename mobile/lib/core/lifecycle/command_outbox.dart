/// Reenvio de comando sem duplicar ação (M3-T12; teste MOB-05; docs/03 §3.3).
///
/// Se a conexão cai com um comando no ar, o cliente não sabe se o servidor o aplicou. O contrato
/// resolve: `commandId` é idempotente por 60 s, e repetir devolve o mesmo ack sem repetir o efeito.
/// Então o reenvio usa **o mesmo `commandId`**: quem chama monta o comando uma vez (com `id` novo)
/// e entrega a [CommandOutbox.send] uma função que o invoca; o reenvio chama a mesma função, logo o
/// mesmo JSON, o mesmo `commandId`.
///
/// ```dart
/// final cmd = PlaceBetCommand(commandId: newCommandId(), …);
/// final ack = await outbox.send(cmd.commandId, () => hub.placeBet(cmd));
/// ```
///
/// Passada a janela de 60 s, o servidor já esqueceu o id: reenviar seria um comando novo. Então
/// desiste com [CommandNotConfirmedException] (o estado verdadeiro vem do snapshot).
library;

import 'dart:async';

import '../../contracts/contracts.dart';
import '../net/hub_client.dart';

/// Janela em que o servidor trata o mesmo `commandId` como repetição (docs/03 §3.3).
const Duration kCommandRetryWindow = Duration(seconds: 60);

/// Não deu para confirmar o comando: sem ack, e a conexão não voltou dentro da janela (ou o
/// servidor mandou parar de vez). O comando pode ou não ter sido aplicado; o snapshot diz.
class CommandNotConfirmedException implements Exception {
  CommandNotConfirmedException(this.commandId);

  final String commandId;

  @override
  String toString() => 'CommandNotConfirmedException($commandId)';
}

class CommandOutbox {
  CommandOutbox({required this.hub, this.window = kCommandRetryWindow});

  final HubClient hub;
  final Duration window;
  final Map<String, Future<CommandAck>> _inFlight =
      <String, Future<CommandAck>>{};

  /// Comandos enviados e ainda sem ack.
  int get pendingCount => _inFlight.length;

  /// Envia o comando por [invoke] e o reenvia, igual, depois de reconectar. Devolve o ack.
  ///
  /// Um [commandId] já no ar devolve o mesmo `Future` (toque duplo não vira dois envios).
  /// Lança [CommandNotConfirmedException] se não conseguir confirmar dentro da [window]; outros
  /// erros (hub descartado, ack fora do contrato, chamada recusada com a conexão de pé) sobem como
  /// vieram.
  Future<CommandAck> send(
    String commandId,
    Future<CommandAck> Function() invoke,
  ) {
    return _inFlight[commandId] ??= _run(commandId, invoke).whenComplete(() {
      _inFlight.remove(
        commandId,
      ); // sem `=>`: devolver o Future faria o `whenComplete` esperar por ele
    });
  }

  Future<CommandAck> _run(
    String commandId,
    Future<CommandAck> Function() invoke,
  ) async {
    final expired = Completer<void>();
    final timer = Timer(window, expired.complete);
    try {
      while (true) {
        final epoch = hub.connectionEpoch;
        try {
          return await invoke();
        } on TimeoutException {
          // Sem resposta: o socket provavelmente morreu. Derruba e reabre.
          if (hub.status == HubStatus.connected) unawaited(hub.reconnectNow());
        } on HubInvokeException {
          // O erro de uma chamada pendente pode chegar um instante antes do aviso de queda.
          await Future<void>.delayed(Duration.zero);
          // Conexão de pé **e a mesma** de quando a chamada saiu: o hub recusou a chamada,
          // repetir não muda nada. Se a conexão foi trocada no meio (caiu e a reconexão já
          // terminou antes deste ponto), o erro foi da queda: reenvia com o mesmo `commandId`
          // (idempotente por 60 s) em vez de relançar (M3-T17, P-43).
          if (hub.status == HubStatus.connected &&
              hub.connectionEpoch == epoch) {
            rethrow;
          }
        }
        if (!await _waitConnected(expired.future)) {
          throw CommandNotConfirmedException(commandId);
        }
      }
    } finally {
      timer.cancel();
    }
  }

  Future<bool> _waitConnected(Future<void> expired) async {
    switch (hub.status) {
      case HubStatus.connected:
        return true;
      case HubStatus.idle:
      case HubStatus.closed:
        return false;
      case HubStatus.connecting:
      case HubStatus.reconnecting:
        break;
    }
    final done = Completer<bool>();
    final sub = hub.statusChanges.listen((s) {
      if (done.isCompleted) return;
      if (s == HubStatus.connected) {
        done.complete(true);
      } else if (s == HubStatus.closed || s == HubStatus.idle) {
        done.complete(false);
      }
    });
    unawaited(
      expired.then((_) {
        if (!done.isCompleted) done.complete(false);
      }),
    );
    try {
      return await done.future;
    } finally {
      unawaited(sub.cancel());
    }
  }
}
