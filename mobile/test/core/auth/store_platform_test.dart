/// O canal com o sistema (`docs/05` §4.8.5): prazo, falha vira "indisponível", prova inteira.
library;

import 'package:fake_async/fake_async.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/auth/store_platform.dart';

void main() {
  final binding = TestWidgetsFlutterBinding.ensureInitialized();
  const channel = MethodChannel(kStoreChannelName);

  void reply(Future<Object?> Function(MethodCall call)? handler) =>
      binding.defaultBinaryMessenger.setMockMethodCallHandler(channel, handler);

  tearDown(() => reply(null));

  ChannelStorePlatform platform() => ChannelStorePlatform(StoreProvider.google);

  test('sem a parte nativa: indisponível, sem prova', () async {
    expect(await platform().signedIn(), StoreEntry.unavailable);
    expect(await platform().signIn(), StoreEntry.unavailable);
    expect(await platform().proof(), isNull);
  });

  test('respostas do canal', () async {
    for (final (raw, entry) in <(Object?, StoreEntry)>[
      ('signedIn', StoreEntry.signedIn),
      ('declined', StoreEntry.declined),
      ('unavailable', StoreEntry.unavailable),
      ('outra', StoreEntry.unavailable),
      (null, StoreEntry.unavailable),
    ]) {
      reply((call) async => raw);
      expect(await platform().signedIn(), entry, reason: '$raw');
    }
  });

  test('a prova passa como veio; pela metade não passa', () async {
    reply((call) async => <String, Object?>{'authCode': '4/0Ab'});
    expect(await platform().proof(), <String, Object>{'authCode': '4/0Ab'});
    reply(
      (call) async => <String, Object?>{'teamPlayerId': 'T:_1', 'salt': null},
    );
    expect(await platform().proof(), isNull);
    reply((call) async => <String, Object?>{});
    expect(await platform().proof(), isNull);
    reply((call) async => throw PlatformException(code: 'x', message: 'dado'));
    expect(await platform().proof(), isNull);
  });

  test('entrada que não responde é cortada no prazo', () {
    fakeAsync((async) {
      reply((call) => Future<Object?>.delayed(const Duration(minutes: 5)));
      StoreEntry? got;
      platform().signedIn().then((v) => got = v);
      async.elapse(kStoreSilentTimeout - const Duration(seconds: 1));
      expect(got, isNull);
      async.elapse(const Duration(seconds: 2));
      expect(got, StoreEntry.unavailable);
    });
  });
}
