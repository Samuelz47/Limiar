import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/lobby/lobby_screen.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/hub_fakes.dart' hide Invocation;

/// P-45: os ajustes ficam no aparelho.
void main() {
  setUp(() => SharedPreferences.setMockInitialValues(<String, Object>{}));

  /// "Abre o app": store novo, carregado do aparelho, e um container como o do `LobbyFlow`.
  Future<ProviderContainer> openApp([JuiceSettingsStore? store]) async {
    final s = store ?? JuiceSettingsStore();
    await s.load();
    final c = ProviderContainer(
      overrides: [juiceSettingsStoreProvider.overrideWithValue(s)],
    );
    addTearDown(c.dispose);
    return c;
  }

  test('sem nada salvo valem os padrões (movimento segue o sistema)', () async {
    final c = await openApp();
    expect(c.read(juiceSettingsProvider), const JuiceSettings());
  });

  for (final (name, change, expected)
      in <(String, void Function(JuiceSettingsNotifier), JuiceSettings)>[
        ('Som', (n) => n.setSound(false), const JuiceSettings(sound: false)),
        ('Música', (n) => n.setMusic(false), const JuiceSettings(music: false)),
        (
          'Música desligada e Som desligado',
          (n) => n
            ..setMusic(false)
            ..setSound(false),
          const JuiceSettings(sound: false, music: false),
        ),
        (
          'Vibração',
          (n) => n.setVibration(false),
          const JuiceSettings(vibration: false),
        ),
        (
          'Reduzir movimento ligado',
          (n) => n.setReduceMotion(true),
          const JuiceSettings(reduceMotion: true),
        ),
        (
          'Reduzir movimento desligado',
          (n) => n.setReduceMotion(false),
          const JuiceSettings(reduceMotion: false),
        ),
      ]) {
    test('$name volta depois de recriar o app', () async {
      change((await openApp()).read(juiceSettingsProvider.notifier));
      await pumpEventQueue();
      expect((await openApp()).read(juiceSettingsProvider), expected);
    });
  }

  test('voltar a seguir o sistema apaga o que estava salvo', () async {
    final n = (await openApp()).read(juiceSettingsProvider.notifier);
    n.setReduceMotion(true);
    n.setReduceMotion(null);
    await pumpEventQueue();
    expect((await openApp()).read(juiceSettingsProvider).reduceMotion, isNull);
  });

  test(
    'armazenamento que não abre: padrões, e o ajuste vale na sessão',
    () async {
      final store = JuiceSettingsStore(open: () async => throw StateError('x'));
      final c = await openApp(store);
      expect(c.read(juiceSettingsProvider), const JuiceSettings());
      c.read(juiceSettingsProvider.notifier).setSound(false);
      await pumpEventQueue();
      expect(c.read(juiceSettingsProvider).sound, isFalse);
      expect(store.current.sound, isFalse);
    },
  );

  testWidgets('armazenamento travado não segura a abertura', (tester) async {
    final store = JuiceSettingsStore(
      open: () => Completer<SharedPreferences>().future,
    );
    var done = false;
    unawaited(store.load().then((_) => done = true));
    await tester.pump(const Duration(seconds: 3));
    expect(done, isTrue);
    expect(store.current, const JuiceSettings());
  });

  test('valor de tipo errado cai no padrão só naquele ajuste', () async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.soundKey: 'não',
      JuiceSettingsStore.vibrationKey: false,
    });
    final c = await openApp();
    expect(
      c.read(juiceSettingsProvider),
      const JuiceSettings(vibration: false),
    );
  });

  test('gravação que falha não lança', () async {
    final store = JuiceSettingsStore(open: () async => _ReadOnlyPrefs());
    await store.load();
    await store.save(const JuiceSettings(sound: false));
    expect(store.current.sound, isFalse);
  });

  testWidgets('reduzir movimento salvo já vale no 1º quadro do lobby', (
    tester,
  ) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.reduceMotionKey: true,
    });
    final store = JuiceSettingsStore();
    await store.load();
    final hub = HubClient(
      transport: FakeTransport(),
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    addTearDown(hub.dispose);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery.fromView(
          view: tester.view,
          child: LobbyFlow(hub: hub, settings: store),
        ),
      ),
    );
    expect(
      MediaQuery.disableAnimationsOf(tester.element(find.byType(LobbyScreen))),
      isTrue,
    );
  });
}

class _ReadOnlyPrefs implements SharedPreferences {
  @override
  bool? getBool(String key) => null;

  @override
  Future<bool> setBool(String key, bool value) async => throw StateError('x');

  @override
  dynamic noSuchMethod(Invocation invocation) => super.noSuchMethod(invocation);
}
