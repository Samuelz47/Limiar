/// Armazenamento dos tokens e do identificador do aparelho (docs/03 §3.7: o refresh fica no
/// Keychain/Keystore via `flutter_secure_storage`).
library;

import 'dart:math';

import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import 'auth_tokens.dart';

abstract interface class TokenStore {
  /// Par gravado, ou `null` (nunca entrou, foi apagado ou está corrompido).
  Future<AuthTokens?> readTokens();

  /// Grava o par inteiro numa operação só (o refresh novo substitui o antigo).
  Future<void> writeTokens(AuthTokens tokens);

  Future<void> clearTokens();

  /// Lembrete local sobre a conta (M4-T34): pedido de exclusão sem resposta e conflito que o jogador
  /// já resolveu com "continuar nesta". `value` nulo apaga.
  Future<String?> readNote(String key);

  Future<void> writeNote(String key, String? value);

  /// Identificador estável deste aparelho para `deviceId` do `POST /api/auth/guest`.
  Future<String?> readDeviceId();

  Future<void> writeDeviceId(String deviceId);
}

/// `deviceId` novo: 32 caracteres hex de 16 bytes do CSPRNG (`03` §3.7 aceita 8–128 ASCII visíveis).
/// O servidor só guarda o SHA-256 com pepper (`device_hash`).
String generateDeviceId([Random? random]) {
  final rng = random ?? Random.secure();
  final buffer = StringBuffer();
  for (var i = 0; i < 16; i++) {
    buffer.write(rng.nextInt(256).toRadixString(16).padLeft(2, '0'));
  }
  return buffer.toString();
}

/// [TokenStore] sobre `flutter_secure_storage` (Keychain no iOS, Keystore no Android).
///
/// iOS: `first_unlock_this_device`, sem iCloud Keychain e sem migrar para outro aparelho: a conta
/// guest pertence a este aparelho (`device_hash`). O Keychain sobrevive à reinstalação, o que
/// mantém a conta.
class SecureTokenStore implements TokenStore {
  SecureTokenStore({FlutterSecureStorage? storage})
      : _storage = storage ??
            const FlutterSecureStorage(
              iOptions: IOSOptions(
                accessibility: KeychainAccessibility.first_unlock_this_device,
              ),
            );

  static const String tokensKey = 'limiar.auth.tokens';
  static const String deviceIdKey = 'limiar.auth.device_id';
  static const String notePrefix = 'limiar.auth.note.';

  final FlutterSecureStorage _storage;

  @override
  Future<AuthTokens?> readTokens() async =>
      AuthTokens.tryDecode(await _storage.read(key: tokensKey));

  @override
  Future<void> writeTokens(AuthTokens tokens) =>
      _storage.write(key: tokensKey, value: tokens.encode());

  @override
  Future<void> clearTokens() => _storage.delete(key: tokensKey);

  @override
  Future<String?> readNote(String key) =>
      _storage.read(key: '$notePrefix$key');

  @override
  Future<void> writeNote(String key, String? value) => value == null
      ? _storage.delete(key: '$notePrefix$key')
      : _storage.write(key: '$notePrefix$key', value: value);

  @override
  Future<String?> readDeviceId() => _storage.read(key: deviceIdKey);

  @override
  Future<void> writeDeviceId(String deviceId) =>
      _storage.write(key: deviceIdKey, value: deviceId);
}
