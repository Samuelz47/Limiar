/// Chamadas REST presas à conta que as começou (S1-T13): resposta de conta anterior não passa.
library;

import '../age/age_controller.dart';
import '../auth/auth_api.dart';
import '../auth/auth_session.dart';
import '../auth/authed_rest_client.dart';
import '../auth/rest_client.dart';

typedef AccountOwner = ({int generation, String id});

/// Conta em uso e as duas condições para falar com o servidor: idade liberada e sessão pronta.
class AccountScope {
  const AccountScope({
    required this.session,
    required this.age,
    required this.rest,
  });

  final AuthSession session;
  final AgeController age;
  final RestClient rest;

  AccountOwner? get owner {
    final id = session.userId;
    return session.status != AuthStatus.signedIn || id == null
        ? null
        : (generation: session.accountGeneration, id: id);
  }

  bool get ready => age.entered && owner != null;
  bool get blocked => age.stage == AgeStage.blocked;

  void addListener(void Function() listener) {
    session.addListener(listener);
    age.addListener(listener);
  }

  void removeListener(void Function() listener) {
    session.removeListener(listener);
    age.removeListener(listener);
  }

  ScopedCaller caller(bool Function() isCurrent) => ScopedCaller(
    AuthedRestClient(rest: _ScopedRest(rest, isCurrent), session: session),
  );
}

enum CallFailure { network, sessionUnavailable, rateLimited, server }

/// O pedido não teve resposta do servidor que valha para a conta atual.
class CallException implements Exception {
  const CallException(this.failure);

  final CallFailure failure;

  @override
  String toString() => 'CallException($failure)';
}

class ScopedCaller {
  const ScopedCaller(this._client);

  final AuthedRestClient _client;

  /// Devolve qualquer resposta, inclusive recusa. Lança só [CallException].
  Future<RestResponse> send(String method, String path, {Object? body}) async {
    try {
      return await _client.send(method, path, body: body);
    } on RestNetworkException {
      throw const CallException(CallFailure.network);
    } on AuthException catch (error) {
      throw CallException(switch (error.failure) {
        AuthFailure.network => CallFailure.network,
        AuthFailure.rateLimited => CallFailure.rateLimited,
        AuthFailure.server => CallFailure.server,
        _ => CallFailure.sessionUnavailable,
      });
    } on FormatException {
      throw const CallException(CallFailure.server);
    }
  }
}

/// A conta pode mudar enquanto o token é obtido ou enquanto o REST espera: confere antes de enviar e
/// antes de permitir a repetição.
class _ScopedRest implements RestClient {
  _ScopedRest(this._rest, this._isCurrent);

  final RestClient _rest;
  final bool Function() _isCurrent;

  @override
  Future<RestResponse> send(RestRequest request) async {
    _ensureCurrent();
    final response = await _rest.send(request);
    _ensureCurrent();
    return response;
  }

  void _ensureCurrent() {
    if (!_isCurrent()) {
      throw const CallException(CallFailure.sessionUnavailable);
    }
  }
}
