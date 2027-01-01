/// Estado do fluxo Lobby → fila → mesa → sair (M3-T11).
///
/// Só envia intenções (`JoinMatchmaking`, `CancelMatchmaking`, `LeaveTable`) e reage ao que o
/// servidor diz: ack com erro vira mensagem; `TableSnapshot` significa "sentado". Nada de saldo ou
/// regra aqui (`AGENTS.md` §4, regra 1). A mesa de verdade é a M3-T6.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../contracts/contracts.dart';
import '../../core/net/hub_client.dart';
import '../table/state/table_reducer.dart' show TablePhases;

enum LobbyPhase {
  /// No lobby, nada em andamento.
  idle,

  /// `JoinMatchmaking` enviado, ack pendente.
  joining,

  /// Ack ok, esperando o assento (o `TableSnapshot` chega ao sentar).
  queued,

  /// Cancelamento enviado, ack pendente.
  cancelling,

  /// Sentado numa mesa.
  seated,

  /// `LeaveTable` enviado, ack pendente.
  leaving,
}

/// Texto PT-BR de um código de erro do contrato (`docs/03` §3.4). Texto próprio do app: a
/// mensagem do servidor não vai direto para a tela.
String lobbyErrorText(String code) => switch (code) {
  ErrorCodes.insufficientBalance => 'Fichas insuficientes para essa entrada. Escolha um valor menor ou outra faixa.',
  ErrorCodes.invalidBuyIn =>
    'Entrada fora dos limites da faixa. Ajuste o valor e tente de novo.',
  ErrorCodes.alreadySeated => 'Você já está em uma mesa.',
  ErrorCodes.notSeated => kNotSeatedNotice,
  ErrorCodes.staleTurn => 'Essa mão já encerrou.',
  ErrorCodes.wrongPhase => 'Essa saída só vale no fim da mão.',
  ErrorCodes.rateLimited => 'Calma! Muitos toques seguidos. Tente de novo.',
  ErrorCodes.serverDraining =>
    'O servidor está em manutenção. Tente de novo em instantes.',
  ErrorCodes.clientOutdated => 'Atualize o app para continuar jogando.',
  _ => 'Não foi possível concluir. Tente de novo.',
};

/// Aviso de volta ao lobby quando o servidor diz que o jogador não está mais na mesa (docs/05 §4.3).
const String kNotSeatedNotice = 'Você não está mais nessa mesa.';

const String kLobbyConnectionError =
    'Sem conexão com o servidor. Tente de novo.';

class LobbyController extends ChangeNotifier {
  LobbyController({required HubClient hub, String Function()? newId})
    : _hub = hub,
      _newId = newId ?? newCommandId {
    _sub = hub.events.listen(_onEvent);
    _notSeatedSub = hub.notSeated.listen(_onNotSeated);
  }

  final HubClient _hub;
  final String Function() _newId;
  late final StreamSubscription<EventEnvelope> _sub;
  late final StreamSubscription<String> _notSeatedSub;

  LobbyPhase _phase = LobbyPhase.idle;
  String? _error;
  String? _tableId;
  int? _yourSeat;
  String? _tier;
  int _buyIn = 0;
  bool _awaitingFirstHand = false;
  bool _private = false;
  bool _seatLost = false;
  String? _leftTable;
  bool _disposed = false;

  LobbyPhase get phase => _phase;

  /// Motivo para não entrar em sala agora (compra abrindo), ou `null`.
  String? Function()? joinBlocker;

  /// Última mensagem de erro (PT-BR), ou `null`.
  String? get error => _error;

  /// Mesa em que o jogador está sentado (válida em [LobbyPhase.seated] e [LobbyPhase.leaving]).
  String? get tableId => _tableId;

  /// A mesa (ou, no lobby, a última) é a da sala de amigos: a volta é para a sala (`03` §3.12.10).
  bool get privateTable => _private;

  /// Saí da última mesa sem pedir nem ser tirado por AFK ou falta de fichas: o servidor a encerrou.
  bool get seatLost => _seatLost;

  /// Mesa de que saí: a reserva por `Resync` não a reabre enquanto o servidor ainda acerta a saída.
  String? get leftTable => _leftTable;

  /// Sala e buy-in do último pedido de entrada, para a tela de procura.
  String? get requestedTier => _tier;
  int get requestedBuyIn => _buyIn;

  /// Sentou pelo `JOGAR` e a mesa ainda não começou nenhuma mão: o servidor senta na hora e só
  /// depois chama os bots (`docs/03` §4), então a espera acontece aqui, e não em
  /// [LobbyPhase.queued]. A tela de procura fica por cima da mesa (`docs/05` §4.2, D-242).
  bool get awaitingFirstHand => !inLobby && _awaitingFirstHand;

  bool get inLobby =>
      _phase == LobbyPhase.idle ||
      _phase == LobbyPhase.joining ||
      _phase == LobbyPhase.queued ||
      _phase == LobbyPhase.cancelling;

  void clearError() {
    if (_error == null) return;
    _error = null;
    _notify();
  }

  /// Entra na fila da sala [tier] com [buyIn]. O servidor valida saldo e limites.
  Future<void> join(String tier, int buyIn) async {
    if (_phase != LobbyPhase.idle) return;
    final blocked = joinBlocker?.call();
    if (blocked != null) {
      _error = blocked;
      _notify();
      return;
    }
    _error = null;
    _tier = tier;
    _buyIn = buyIn;
    _phase = LobbyPhase.joining;
    _notify();
    final ack = await _send(
      () => _hub.joinMatchmaking(
        JoinMatchmakingCommand(commandId: _newId(), tier: tier, buyIn: buyIn),
      ),
    );
    if (_phase != LobbyPhase.joining) return; // o snapshot já nos sentou
    if (ack != null && ack.ok) {
      _phase = LobbyPhase.queued;
    } else {
      _phase = LobbyPhase.idle;
      _error = _errorFrom(ack);
    }
    _notify();
  }

  /// Sai da fila.
  Future<void> cancel() async {
    if (_phase != LobbyPhase.queued) return;
    _phase = LobbyPhase.cancelling;
    _notify();
    final ack = await _send(
      () =>
          _hub.cancelMatchmaking(CancelMatchmakingCommand(commandId: _newId())),
    );
    if (_phase != LobbyPhase.cancelling) return;
    _phase = LobbyPhase.idle;
    if (ack == null || !ack.ok) _error = _errorFrom(ack);
    _notify();
  }

  /// Levanta da mesa e volta ao lobby.
  Future<void> leave() async {
    final table = _tableId;
    if (_phase != LobbyPhase.seated || table == null) return;
    _phase = LobbyPhase.leaving;
    _notify();
    final ack = await _send(
      () => _hub.leaveTable(
        LeaveTableCommand(commandId: _newId(), tableId: table),
      ),
    );
    if (_phase != LobbyPhase.leaving) return;
    if (ack != null && ack.ok) {
      _backToLobby();
    } else if (ack?.error?.code == ErrorCodes.notSeated) {
      _backToLobby(); // já não estava na mesa: o lobby é o lugar certo
    } else {
      _phase = LobbyPhase.seated;
      _error = _errorFrom(ack);
    }
    _notify();
  }

  /// Sai em um toque no intervalo de uma mão liquidada (`HandComplete`), condicionado a [handId]
  /// (`docs/03` §3.3, D-305). Erro ou ack perdido NUNCA dispara `LeaveTable`.
  Future<void> leaveSettledHand(String handId) async {
    final table = _tableId;
    if (_phase != LobbyPhase.seated || table == null) return;
    _phase = LobbyPhase.leaving;
    _notify();
    final ack = await _send(
      () => _hub.leaveSettledHand(
        LeaveSettledHandCommand(
          commandId: _newId(),
          tableId: table,
          handId: handId,
        ),
      ),
    );
    if (_phase != LobbyPhase.leaving) return;
    if (ack != null && ack.ok) {
      _backToLobby();
    } else if (ack?.error?.code == ErrorCodes.notSeated) {
      // `NOT_SEATED` em `LeaveSettledHand` pode significar apenas que o jogador não participou
      // da mão liquidada (ex.: sentou como `waiting`), continuando sentado com fichas na mesa
      // (SEC-D305-01). Nunca ejeta ao lobby nem chama `LeaveTable`: mantém sentado e pede
      // `Resync` para que só o servidor confirme o estado autoritativo.
      _phase = LobbyPhase.seated;
      _error = _errorFrom(ack);
      if (_hub.status == HubStatus.connected) {
        unawaited(_hub.resync(table).then<void>((_) {}, onError: (Object _) {}));
      }
    } else {
      _phase = LobbyPhase.seated;
      _error = _errorFrom(ack);
    }
    _notify();
  }

  void _backToLobby({bool lost = false}) {
    _seatLost = lost;
    _leftTable = lost ? null : _tableId;
    _phase = LobbyPhase.idle;
    _tableId = null;
    _yourSeat = null;
    _awaitingFirstHand = false;
  }

  void _onEvent(EventEnvelope e) {
    final p = e.payload;
    if (p is TableSnapshotPayload) {
      // só a entrada por este app abre a espera; reabrir ou reconectar entre duas mãos, não
      if (p.phase != TablePhases.waitingForPlayers) {
        _awaitingFirstHand = false;
      } else if (inLobby && _phase != LobbyPhase.idle) {
        _awaitingFirstHand = true;
      }
      _tableId = e.tableId;
      _private = p.privateTable ?? false;
      _yourSeat = p.yourSeat;
      if (_phase != LobbyPhase.leaving) {
        _phase = LobbyPhase.seated;
        _error = null;
      }
      _notify();
    } else if (p is HandStartedPayload && _awaitingFirstHand) {
      _awaitingFirstHand = false;
      _notify();
    } else if (p is PlayerRemovedPayload &&
        e.tableId == _tableId &&
        p.seat == _yourSeat) {
      // saiu (ou foi removido): volta ao lobby
      _backToLobby(
        lost:
            _phase == LobbyPhase.seated &&
            p.reason != RemovalReason.afk &&
            p.reason != RemovalReason.broke,
      );
      _error = switch (p.reason) {
        RemovalReason.afk => 'Você foi removido da mesa por inatividade.',
        RemovalReason.broke => 'Você ficou sem fichas e saiu da mesa.',
        _ => null,
      };
      _notify();
    }
  }

  /// `Resync` respondeu `NOT_SEATED` para a mesa em que achávamos estar (o `PlayerRemoved` se
  /// perdeu offline, P-33): quem manda é o servidor, então descarta a mesa e volta ao lobby com o
  /// aviso (docs/05 §4.3). Se o próprio jogador estava saindo, volta sem aviso.
  void _onNotSeated(String tableId) {
    if (tableId != _tableId) return;
    if (_phase == LobbyPhase.seated) {
      _backToLobby(lost: true);
      _error = kNotSeatedNotice;
      _notify();
    } else if (_phase == LobbyPhase.leaving) {
      _backToLobby();
      _notify();
    }
  }

  Future<CommandAck?> _send(Future<CommandAck> Function() call) async {
    try {
      return await call();
    } catch (_) {
      return null; // timeout, hub desconectado ou chamada inválida
    }
  }

  String _errorFrom(CommandAck? ack) {
    final code = ack?.error?.code;
    return code == null ? kLobbyConnectionError : lobbyErrorText(code);
  }

  void _notify() {
    if (!_disposed) notifyListeners();
  }

  @override
  void dispose() {
    _disposed = true;
    unawaited(_sub.cancel());
    unawaited(_notSeatedSub.cancel());
    super.dispose();
  }
}
