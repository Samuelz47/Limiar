/// Par de tokens da conta guest (docs/03 §3.7, D-050).
library;

import 'dart:convert';

/// Resposta de `POST /api/auth/guest` e `POST /api/auth/refresh`.
///
/// O cliente só guarda e repassa: não decodifica o JWT nem decide nada com ele (regra de ouro 1).
/// `accessExpiresAt` é epoch ms UTC, como o servidor manda.
class AuthTokens {
  const AuthTokens({
    required this.userId,
    required this.accessToken,
    required this.accessExpiresAt,
    required this.refreshToken,
  });

  final String userId;
  final String accessToken;
  final int accessExpiresAt;
  final String refreshToken;

  /// Lê o corpo do servidor ou o JSON do armazenamento. Qualquer campo faltando ou de tipo errado
  /// → [FormatException] (nunca um par pela metade).
  factory AuthTokens.fromJson(Object? json) {
    if (json is! Map<String, dynamic>) {
      throw const FormatException('tokens: objeto esperado');
    }
    final userId = json['userId'];
    final access = json['accessToken'];
    final expires = json['accessExpiresAt'];
    final refresh = json['refreshToken'];
    if (userId is! String ||
        userId.isEmpty ||
        access is! String ||
        access.isEmpty ||
        expires is! int ||
        refresh is! String ||
        refresh.isEmpty) {
      throw const FormatException('tokens: campos inválidos');
    }
    return AuthTokens(
      userId: userId,
      accessToken: access,
      accessExpiresAt: expires,
      refreshToken: refresh,
    );
  }

  /// Lê o JSON gravado no armazenamento seguro; `null` se estiver corrompido.
  static AuthTokens? tryDecode(String? raw) {
    if (raw == null || raw.isEmpty) return null;
    try {
      return AuthTokens.fromJson(jsonDecode(raw));
    } on FormatException {
      return null;
    }
  }

  Map<String, Object> toJson() => <String, Object>{
        'userId': userId,
        'accessToken': accessToken,
        'accessExpiresAt': accessExpiresAt,
        'refreshToken': refreshToken,
      };

  String encode() => jsonEncode(toJson());

  /// Nunca imprime token (nem em log, nem em falha de teste).
  @override
  String toString() => 'AuthTokens(userId: $userId)';

  @override
  bool operator ==(Object other) =>
      other is AuthTokens &&
      other.userId == userId &&
      other.accessToken == accessToken &&
      other.accessExpiresAt == accessExpiresAt &&
      other.refreshToken == refreshToken;

  @override
  int get hashCode =>
      Object.hash(userId, accessToken, accessExpiresAt, refreshToken);
}
