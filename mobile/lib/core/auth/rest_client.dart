/// Cliente REST mínimo sobre `dart:io` (sem pacote novo): JSON dentro, JSON fora, timeout.
library;

import 'dart:async';
import 'dart:convert';
import 'dart:io';

class RestRequest {
  const RestRequest(this.method, this.path, {this.body, this.bearer});

  final String method;

  /// Caminho com `/` inicial (`/api/auth/guest`), relativo à base do cliente.
  final String path;

  /// Objeto JSON (ou `null`).
  final Object? body;

  /// Access JWT do `Authorization: Bearer`.
  final String? bearer;
}

class RestResponse {
  const RestResponse(this.status, this.json);

  final int status;

  /// Corpo decodificado; `null` se vazio ou se não for JSON.
  final Object? json;

  bool get ok => status >= 200 && status < 300;

  /// `error.code` do corpo de erro do servidor (`{"error":{"code","message"}}`, `03` §3.7).
  String? get errorCode {
    final body = json;
    if (body is Map<String, dynamic>) {
      final error = body['error'];
      if (error is Map<String, dynamic>) {
        final code = error['code'];
        if (code is String) return code;
      }
    }
    return null;
  }
}

/// A requisição não produziu resposta (sem rede, DNS, TLS, timeout, conexão cortada).
///
/// **Não** diz se o servidor chegou a processar o pedido: para o `refresh`, isso é o risco da P-74.
class RestNetworkException implements Exception {
  const RestNetworkException(this.reason);

  /// Texto curto para teste e diagnóstico; sem URL com segredo, sem token.
  final String reason;

  @override
  String toString() => 'RestNetworkException($reason)';
}

abstract interface class RestClient {
  Future<RestResponse> send(RestRequest request);
}

/// [RestClient] real. Uma conexão por requisição (as de auth são raras; sem keep-alive para não
/// reaproveitar um socket meio morto depois de o app voltar do segundo plano).
class IoRestClient implements RestClient {
  IoRestClient({
    required this.baseUrl,
    this.timeout = const Duration(seconds: 15),
    HttpClient Function()? clientFactory,
  }) : _clientFactory = clientFactory ?? HttpClient.new;

  final Uri baseUrl;

  /// Prazo da requisição inteira. Folgado de propósito: abortar um `refresh` que o servidor ainda
  /// processa é a fonte mais comum de refresh repetido (P-74).
  final Duration timeout;

  final HttpClient Function() _clientFactory;

  @override
  Future<RestResponse> send(RestRequest request) async {
    final client = _clientFactory()
      ..idleTimeout = Duration.zero
      ..connectionTimeout = timeout;
    try {
      return await _exchange(client, request).timeout(timeout);
    } on TimeoutException {
      throw const RestNetworkException('timeout');
    } on SocketException catch (e) {
      throw RestNetworkException('socket: ${e.message}');
    } on HandshakeException {
      throw const RestNetworkException('tls');
    } on HttpException catch (e) {
      throw RestNetworkException('http: ${e.message}');
    } finally {
      client.close(force: true);
    }
  }

  Future<RestResponse> _exchange(HttpClient client, RestRequest r) async {
    final base = baseUrl.toString();
    final uri = Uri.parse(
      '${base.endsWith('/') ? base.substring(0, base.length - 1) : base}${r.path}',
    );
    final req = await client.openUrl(r.method, uri);
    req.headers.set(HttpHeaders.acceptHeader, 'application/json');
    if (r.bearer != null) {
      req.headers.set(HttpHeaders.authorizationHeader, 'Bearer ${r.bearer}');
    }
    if (r.body != null) {
      final bytes = utf8.encode(jsonEncode(r.body));
      req.headers.contentType = ContentType.json;
      req.contentLength = bytes.length;
      req.add(bytes);
    }
    final res = await req.close();
    final raw = await res.transform(utf8.decoder).join();
    Object? json;
    if (raw.isNotEmpty) {
      try {
        json = jsonDecode(raw);
      } on FormatException {
        json = null;
      }
    }
    return RestResponse(res.statusCode, json);
  }
}
