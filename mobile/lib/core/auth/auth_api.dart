/// Rotas `/api/auth/*` do servidor (docs/03 §3.7, D-050). O cliente só envia o pedido e repassa a
/// resposta; quem decide é o servidor (regra de ouro 1).
library;

import 'auth_tokens.dart';
import 'rest_client.dart';

/// Por que o servidor (ou a rede) não entregou tokens.
enum AuthFailure {
  /// `401 INVALID_REFRESH`: refresh desconhecido, vencido ou **já usado** (o servidor revogou tudo).
  invalidRefresh,

  /// `403 ACCOUNT_BANNED`.
  accountBanned,

  /// `429 GUEST_LIMIT`: contas novas demais nesta rede.
  guestLimit,

  /// `429 RATE_LIMITED`.
  rateLimited,

  /// `400 INVALID_REQUEST` ou corpo que não é o contrato: bug do cliente ou da versão.
  invalidRequest,

  /// Sem resposta: o pedido pode ou não ter chegado ao servidor.
  network,

  /// Qualquer outra resposta do servidor (5xx, 404 de rotas desligadas, …).
  server,
}

class AuthException implements Exception {
  const AuthException(this.failure, {this.status});

  final AuthFailure failure;

  /// HTTP status, quando houve resposta.
  final int? status;

  @override
  String toString() => 'AuthException($failure, status: $status)';
}

/// A sessão está travada pela checagem de idade (`docs/05` §4.9): nenhum pedido foi feito e nenhum
/// token foi entregue. Para quem chama, é como estar sem rede ([AuthFailure.network]).
class SessionLockedException extends AuthException {
  const SessionLockedException() : super(AuthFailure.network);
}

abstract interface class AuthApi {
  /// `POST /api/auth/guest`. Cria a conta; o servidor dá o bônus 1× por aparelho.
  Future<AuthTokens> createGuest({
    required String deviceId,
    required String platform,
    required String appVersion,
  });

  /// `POST /api/auth/refresh`. **Rotaciona:** o refresh enviado morre em qualquer resposta 2xx.
  Future<AuthTokens> refresh(String refreshToken);
}

class HttpAuthApi implements AuthApi {
  HttpAuthApi(this._rest);

  final RestClient _rest;

  @override
  Future<AuthTokens> createGuest({
    required String deviceId,
    required String platform,
    required String appVersion,
  }) =>
      _call(
        RestRequest(
          'POST',
          '/api/auth/guest',
          body: <String, String>{
            'deviceId': deviceId,
            'platform': platform,
            'appVersion': appVersion,
          },
        ),
      );

  @override
  Future<AuthTokens> refresh(String refreshToken) => _call(
        RestRequest(
          'POST',
          '/api/auth/refresh',
          body: <String, String>{'refreshToken': refreshToken},
        ),
      );

  Future<AuthTokens> _call(RestRequest request) async {
    final RestResponse response;
    try {
      response = await _rest.send(request);
    } on RestNetworkException {
      throw const AuthException(AuthFailure.network);
    }
    if (response.ok) {
      try {
        return AuthTokens.fromJson(response.json);
      } on FormatException {
        // 2xx sem o par de tokens: o servidor pode ter rotacionado, mas nada a fazer com isso aqui.
        throw AuthException(AuthFailure.server, status: response.status);
      }
    }
    final status = response.status;
    final code = response.errorCode;
    final failure = switch ((status, code)) {
      (401, 'INVALID_REFRESH') => AuthFailure.invalidRefresh,
      (403, 'ACCOUNT_BANNED') => AuthFailure.accountBanned,
      (429, 'GUEST_LIMIT') => AuthFailure.guestLimit,
      (429, _) => AuthFailure.rateLimited,
      (400, _) => AuthFailure.invalidRequest,
      _ => AuthFailure.server,
    };
    throw AuthException(failure, status: status);
  }
}
