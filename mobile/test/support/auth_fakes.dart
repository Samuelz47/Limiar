import 'dart:async';

import 'package:limiar/core/auth/auth_api.dart';
import 'package:limiar/core/auth/auth_tokens.dart';
import 'package:limiar/core/auth/rest_client.dart';
import 'package:limiar/core/auth/token_store.dart';

/// Par de tokens de teste (nada parecido com um JWT de verdade).
AuthTokens fakeTokens(
  int n, {
  int expiresAt = 1000000000000,
  String userId = 'user-1',
}) =>
    AuthTokens(
      userId: userId,
      accessToken: 'access-$n',
      accessExpiresAt: expiresAt,
      refreshToken: 'refresh-$n',
    );

/// Armazenamento em memória com ganchos para falhar e para segurar a escrita.
class MemoryTokenStore implements TokenStore {
  MemoryTokenStore({this.tokens, this.deviceId});

  AuthTokens? tokens;
  String? deviceId;

  /// Falhas a injetar nas próximas chamadas.
  int failWrites = 0;
  int failReads = 0;
  int failClears = 0;

  /// Se definido, `writeTokens` só termina quando for completado.
  Completer<void>? holdWrite;

  final List<String> log = <String>[];

  @override
  Future<AuthTokens?> readTokens() async {
    log.add('readTokens');
    if (failReads > 0) {
      failReads--;
      throw StateError('keychain bloqueado');
    }
    return tokens;
  }

  @override
  Future<void> writeTokens(AuthTokens value) async {
    log.add('writeTokens:${value.refreshToken}');
    final gate = holdWrite;
    if (gate != null) await gate.future;
    if (failWrites > 0) {
      failWrites--;
      throw StateError('disco cheio');
    }
    tokens = value;
  }

  @override
  Future<void> clearTokens() async {
    log.add('clearTokens');
    if (failClears > 0) {
      failClears--;
      throw StateError('não apagou');
    }
    tokens = null;
  }

  final Map<String, String> notes = <String, String>{};

  @override
  Future<String?> readNote(String key) async => notes[key];

  @override
  Future<void> writeNote(String key, String? value) async {
    if (value == null) {
      notes.remove(key);
    } else {
      notes[key] = value;
    }
  }

  @override
  Future<String?> readDeviceId() async => deviceId;

  @override
  Future<void> writeDeviceId(String value) async {
    log.add('writeDeviceId');
    deviceId = value;
  }
}

/// Servidor de auth falso: cada chamada responde com o próximo item da fila, ou com o padrão.
class FakeAuthApi implements AuthApi {
  /// Pedidos recebidos, na ordem: `guest:<deviceId>` e `refresh:<token>`.
  final List<String> calls = <String>[];

  int _next = 1;

  /// `accessExpiresAt` dos tokens que o servidor falso emite (padrão: bem longe).
  int expiresAt = 5000000000000;

  /// Respostas a dar (tokens ou [AuthException]), consumidas em ordem. Vazio → tokens novos.
  final List<Object> script = <Object>[];

  /// Se definido, o pedido só responde quando for completado.
  Completer<void>? hold;

  /// Último `deviceId`/`platform`/`appVersion` do cadastro.
  String? lastDeviceId;
  String? lastPlatform;
  String? lastAppVersion;

  Iterable<String> get refreshesSent => calls
      .where((c) => c.startsWith('refresh:'))
      .map((c) => c.substring('refresh:'.length));

  int get guestCalls => calls.where((c) => c.startsWith('guest:')).length;

  Future<AuthTokens> _answer() async {
    final gate = hold;
    if (gate != null) await gate.future;
    if (script.isNotEmpty) {
      final item = script.removeAt(0);
      if (item is AuthException) throw item;
      return item as AuthTokens;
    }
    final n = _next++;
    return fakeTokens(n, expiresAt: expiresAt, userId: 'user-$n');
  }

  @override
  Future<AuthTokens> createGuest({
    required String deviceId,
    required String platform,
    required String appVersion,
  }) {
    calls.add('guest:$deviceId');
    lastDeviceId = deviceId;
    lastPlatform = platform;
    lastAppVersion = appVersion;
    return _answer();
  }

  @override
  Future<AuthTokens> refresh(String refreshToken) {
    calls.add('refresh:$refreshToken');
    return _answer();
  }
}

/// [RestClient] falso que registra os pedidos e responde pelo roteiro.
class FakeRestClient implements RestClient {
  final List<RestRequest> requests = <RestRequest>[];
  final List<Object> script = <Object>[];

  @override
  Future<RestResponse> send(RestRequest request) async {
    requests.add(request);
    if (script.isEmpty) return const RestResponse(200, <String, Object>{});
    final item = script.removeAt(0);
    if (item is RestNetworkException) throw item;
    return item as RestResponse;
  }
}
