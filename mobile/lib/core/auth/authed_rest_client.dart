/// O "interceptor" de refresh das chamadas REST autenticadas (M4-T4): põe o `Bearer` e, se o
/// servidor responde `401`, renova **uma** vez (junto com qualquer outra chamada que também levou
/// `401`) e repete a chamada **uma** vez.
library;

import 'auth_session.dart';
import 'rest_client.dart';

class AuthedRestClient {
  AuthedRestClient({required RestClient rest, required AuthSession session})
      : _rest = rest,
        _session = session;

  final RestClient _rest;
  final AuthSession _session;

  /// Quem chama passa só método, caminho e corpo; o token é com o cliente. Erros de
  /// [AuthSession.accessToken] e de rede sobem como são.
  Future<RestResponse> send(String method, String path, {Object? body}) async {
    final token = await _session.accessToken();
    final first = await _rest.send(
      RestRequest(method, path, body: body, bearer: token),
    );
    if (first.status != 401) return first;
    // `staleAccess`: se outra chamada já renovou, usa o token novo dela em vez de renovar de novo.
    final renewed = await _session.accessToken(staleAccess: token);
    return _rest.send(RestRequest(method, path, body: body, bearer: renewed));
  }
}
