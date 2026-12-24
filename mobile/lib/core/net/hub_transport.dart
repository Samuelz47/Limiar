/// Fio do `HubClient`: abre a conexão, entrega os frames do método `Event` e invoca métodos do hub.
///
/// A interface existe para o `HubClient` ser testado sem servidor (fixtures `.jsonl` da M2-T11 num
/// transporte falso). A implementação real é [SignalRTransport].
library;

import 'dart:io' show HttpStatus, WebSocketException;

import 'package:signalr_netcore/signalr_client.dart';

/// Único método de cliente do hub (docs/03 §3.2).
const String kHubEventMethod = 'Event';

abstract interface class HubTransport {
  /// Abre uma conexão nova. [onEvent] recebe cada argumento do método `Event` (JSON já decodificado)
  /// e [onClosed] é chamado uma vez quando ela cai sem [disconnect]. Lança se não conectar.
  Future<void> connect({
    required void Function(Object? frame) onEvent,
    required void Function(Object? error) onClosed,
  });

  /// Chama um método do hub com um argumento e devolve o resultado (JSON decodificado).
  Future<Object?> invoke(String method, Map<String, dynamic> argument);

  /// Fecha a conexão atual, se houver. Não chama `onClosed`.
  Future<void> disconnect();
}

/// [HubTransport] sobre `signalr_netcore` (WebSocket, protocolo JSON, sem negociação).
///
/// O JWT vai pelo `accessTokenFactory`. No Android/iOS o `signalr_netcore` o manda em
/// `Authorization: Bearer` (o servidor aceita esse header e também `?access_token=`; docs/03 §3.1).
/// O log do pacote fica desligado (nenhum logger): nem token nem carta vão para log.
/// A reconexão automática do pacote fica desligada: o `HubClient` cuida do backoff. Isso pede uma lista
/// de esperas vazia: sem política nenhuma, o `HubConnection` usa a padrão dele e reconecta sozinho,
/// sem `onclose` e sem ninguém ver o `401` (P-90, P-517).
class SignalRTransport implements HubTransport {
  SignalRTransport({
    required this.hubUri,
    required this.accessToken,
    this.onUnauthorized,
  });

  /// `https://<host>/hubs/table?pv=1` (o SignalR troca para `wss`).
  final Uri hubUri;

  /// JWT da conexão; lido a cada conexão nova.
  final Future<String> Function() accessToken;

  /// O servidor recusou a conexão com `401`; recebe o JWT que ela levou (P-90). Qualquer outra falha
  /// (rede, TLS, `5xx`, drain) não chama. A tentativa seguinte é do backoff do `HubClient`.
  final void Function(String token)? onUnauthorized;

  HubConnection? _connection;

  @override
  Future<void> connect({
    required void Function(Object? frame) onEvent,
    required void Function(Object? error) onClosed,
  }) async {
    await disconnect();
    String? sent;
    final connection = HubConnectionBuilder()
        .withUrl(
          hubUri.toString(),
          options: HttpConnectionOptions(
            transport: HttpTransportType.WebSockets,
            skipNegotiation: true,
            accessTokenFactory: () async => sent = await accessToken(),
          ),
        )
        .withAutomaticReconnect(retryDelays: const <int>[])
        .build();
    connection.on(kHubEventMethod, (args) {
      if (!identical(_connection, connection)) return;
      if (args == null) return;
      for (final frame in args) {
        onEvent(frame);
      }
    });
    connection.onclose(({Exception? error}) {
      if (!identical(_connection, connection)) {
        return; // fechada por disconnect()
      }
      _connection = null;
      onClosed(error);
    });
    _connection = connection;
    try {
      await connection.start();
    } catch (e) {
      if (identical(_connection, connection)) _connection = null;
      final token = sent;
      if (token != null &&
          e is WebSocketException &&
          e.httpStatusCode == HttpStatus.unauthorized) {
        onUnauthorized?.call(token);
      }
      rethrow;
    }
  }

  @override
  Future<Object?> invoke(String method, Map<String, dynamic> argument) {
    final connection = _connection;
    if (connection == null ||
        connection.state != HubConnectionState.Connected) {
      return Future<Object?>.error(StateError('hub desconectado'));
    }
    return connection.invoke(method, args: <Object>[argument]);
  }

  @override
  Future<void> disconnect() async {
    final connection = _connection;
    _connection = null;
    if (connection != null) await connection.stop();
  }
}
