import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/auth_tokens.dart';

void main() {
  final json = <String, Object>{
    'userId': 'u-1',
    'accessToken': 'a',
    'accessExpiresAt': 1796320830000,
    'refreshToken': 'r',
  };

  test('lê o corpo do servidor (03 §3.7)', () {
    final t = AuthTokens.fromJson(json);
    expect(t.userId, 'u-1');
    expect(t.accessToken, 'a');
    expect(t.accessExpiresAt, 1796320830000);
    expect(t.refreshToken, 'r');
  });

  test('encode/tryDecode volta o mesmo par', () {
    final t = AuthTokens.fromJson(json);
    expect(AuthTokens.tryDecode(t.encode()), t);
  });

  test('corpo pela metade, vazio ou de tipo errado não vira par', () {
    for (final key in json.keys) {
      expect(
        () => AuthTokens.fromJson(<String, Object?>{...json}..remove(key)),
        throwsFormatException,
        reason: 'sem $key',
      );
    }
    expect(
      () => AuthTokens.fromJson(<String, Object?>{...json, 'refreshToken': ''}),
      throwsFormatException,
    );
    expect(
      () => AuthTokens.fromJson(<String, Object?>{
        ...json,
        'accessExpiresAt': '1',
      }),
      throwsFormatException,
    );
    expect(() => AuthTokens.fromJson('x'), throwsFormatException);
  });

  test('JSON corrompido no armazenamento vira null, não erro', () {
    expect(AuthTokens.tryDecode(null), isNull);
    expect(AuthTokens.tryDecode(''), isNull);
    expect(AuthTokens.tryDecode('{nao e json'), isNull);
    expect(AuthTokens.tryDecode('{"userId":"u"}'), isNull);
  });

  test('toString nunca mostra token', () {
    final text = AuthTokens.fromJson(json).toString();
    expect(text, isNot(contains('a,')));
    expect(text, isNot(contains('refreshToken')));
    expect(text, contains('u-1'));
  });
}
