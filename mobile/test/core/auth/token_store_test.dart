import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/token_store.dart';

import '../../support/auth_fakes.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  setUp(() => FlutterSecureStorage.setMockInitialValues(<String, String>{}));

  test('guarda e devolve o par de tokens, e apaga', () async {
    final store = SecureTokenStore();
    expect(await store.readTokens(), isNull);

    await store.writeTokens(fakeTokens(7));
    expect(await store.readTokens(), fakeTokens(7));
    // outra instância (app reaberto) enxerga o mesmo
    expect(await SecureTokenStore().readTokens(), fakeTokens(7));

    await store.writeTokens(fakeTokens(8));
    expect((await store.readTokens())?.refreshToken, 'refresh-8');

    await store.clearTokens();
    expect(await store.readTokens(), isNull);
  });

  test('valor corrompido no armazenamento é lido como "sem tokens"', () async {
    FlutterSecureStorage.setMockInitialValues(<String, String>{
      SecureTokenStore.tokensKey: '{nao e json',
    });
    expect(await SecureTokenStore().readTokens(), isNull);
  });

  test('o deviceId fica gravado e sobrevive a apagar os tokens', () async {
    final store = SecureTokenStore();
    expect(await store.readDeviceId(), isNull);
    await store.writeDeviceId('abc12345');
    await store.writeTokens(fakeTokens(1));
    await store.clearTokens();
    expect(await store.readDeviceId(), 'abc12345');
  });

  test(
      'generateDeviceId: 32 hex, dentro de 03 §3.7 (8–128 ASCII visíveis), sem repetir',
      () {
    final ids = <String>{for (var i = 0; i < 50; i++) generateDeviceId()};
    expect(ids, hasLength(50));
    for (final id in ids) {
      expect(id, matches(RegExp(r'^[0-9a-f]{32}$')));
      expect(id, matches(RegExp(r'^[\x21-\x7E]{8,128}$')));
    }
  });
}
