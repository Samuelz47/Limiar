import '../auth/rest_client.dart';
import '../social/account_scope.dart';
import 'push_platform.dart';

enum PushFailure {
  /// Push desligado no servidor.
  unavailable,
  rateLimited,
  invalidRequest,
  sessionUnavailable,
  network,
  server,
}

class PushException implements Exception {
  const PushException(this.failure, {this.status});

  final PushFailure failure;
  final int? status;

  @override
  String toString() => 'PushException($failure, status: $status)';
}

/// Preferências da conta, guardadas no servidor.
class PushPreferences {
  const PushPreferences({
    required this.invitesEnabled,
    required this.showNickname,
  });

  final bool invitesEnabled;

  /// Se a notificação que eu recebo mostra o nick de quem convida.
  final bool showNickname;
}

/// Rotas `/api/me/push` de `03` §3.11.2.
class PushApi {
  PushApi(ScopedCaller caller, {required this.os}) : _sendRequest = caller.send;

  /// Usa o access capturado da conta de saída, sem disparar refresh nem tomar o cadeado da sessão.
  PushApi.withAccess(RestClient rest, String access, {required this.os})
    : _sendRequest = ((method, path, {body}) =>
          rest.send(RestRequest(method, path, body: body, bearer: access)));

  final Future<RestResponse> Function(String, String, {Object? body})
  _sendRequest;

  /// `android` ou `ios`.
  final String os;
  static const _push = '/api/me/push';

  Future<PushPreferences> preferences() async {
    final res = await _send('GET', _push);
    if (res case RestResponse(
      status: 200,
      json: {
        'invitesEnabled': final bool invitesEnabled,
        'showNickname': final bool showNickname,
      },
    )) {
      return PushPreferences(
        invitesEnabled: invitesEnabled,
        showNickname: showNickname,
      );
    }
    throw PushException(PushFailure.server, status: res.status);
  }

  Future<void> setPreferences(PushPreferences value) =>
      _noContent('PUT', '$_push/invites', {
        'invitesEnabled': value.invitesEnabled,
        'showNickname': value.showNickname,
      });

  Future<void> register(PushDeviceToken token) => _noContent('PUT', _push, {
    'platform': os,
    'environment': token.environment,
    'token': token.value,
  });

  Future<void> remove(String token) =>
      _noContent('POST', '$_push/remove', {'token': token});

  Future<void> _noContent(String method, String path, Object body) async {
    final res = await _send(method, path, body: body);
    if (res.status != 204) {
      throw PushException(PushFailure.server, status: res.status);
    }
  }

  Future<RestResponse> _send(String method, String path, {Object? body}) async {
    final RestResponse res;
    try {
      res = await _sendRequest(method, path, body: body);
    } on RestNetworkException {
      throw const PushException(PushFailure.network);
    } on CallException catch (error) {
      throw PushException(switch (error.failure) {
        CallFailure.network => PushFailure.network,
        CallFailure.sessionUnavailable => PushFailure.sessionUnavailable,
        CallFailure.rateLimited => PushFailure.rateLimited,
        CallFailure.server => PushFailure.server,
      });
    }
    if (res.ok) return res;
    throw PushException(switch (res.status) {
      400 => PushFailure.invalidRequest,
      401 => PushFailure.sessionUnavailable,
      404 => PushFailure.unavailable,
      429 => PushFailure.rateLimited,
      _ => PushFailure.server,
    }, status: res.status);
  }
}
