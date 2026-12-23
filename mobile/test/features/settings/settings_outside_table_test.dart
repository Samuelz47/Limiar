import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:limiar/core/audio/sfx_service.dart';
import 'package:limiar/core/net/hub_client.dart';
import 'package:limiar/core/time/server_clock.dart';
import 'package:limiar/features/lobby/lobby_flow.dart';
import 'package:limiar/features/profile/profile_screen.dart';
import 'package:limiar/features/table/fx/juice_settings.dart';
import 'package:limiar/features/table/widgets/settings_sheet.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fx_fakes.dart';
import '../../support/hub_fakes.dart' show FakeTransport, snapshotFrame;
import '../../support/shop_fakes.dart';
import '../../support/table_harness.dart' show loadAppFonts, useScreen;

/// P-422: os ajustes abrem também fora da mesa, pelo Perfil.
void main() {
  setUpAll(loadAppFonts);

  late RecordingSfxBackend sfx;
  late JuiceSettingsStore store;
  late FakeTransport transport;

  Future<void> open(
    WidgetTester tester, {
    bool sound = true,
    double textScale = 1,
    Size size = const Size(360, 640),
  }) async {
    SharedPreferences.setMockInitialValues(<String, Object>{
      JuiceSettingsStore.soundKey: sound,
    });
    store = JuiceSettingsStore();
    await store.load();
    sfx = RecordingSfxBackend();
    transport = FakeTransport();
    final hub = HubClient(
      transport: transport,
      clock: ServerClock(),
      clockSamplesOnConnect: 0,
    );
    await hub.start();
    addTearDown(hub.dispose);
    useScreen(tester, logical: size, dpr: 2);
    await tester.pumpWidget(
      Directionality(
        textDirection: TextDirection.ltr,
        child: MediaQuery(
          data: MediaQueryData.fromView(tester.view)
              .copyWith(textScaler: TextScaler.linear(textScale)),
          // o voltar do sistema precisa de uma rota para o `PopScope`
          child: WidgetsApp(
            color: const Color(0xFF000000),
            onGenerateRoute: (settings) => PageRouteBuilder<void>(
              settings: settings,
              pageBuilder: (context, animation, secondary) => LobbyFlow(
                hub: hub,
                settings: store,
                rest: authedFor(FakeShopServer(balance: 100)),
                sfxBackend: sfx,
              ),
            ),
          ),
        ),
      ),
    );
    // o lobby já estoura 4 px em 360×640 com texto 1,3, antes desta tarefa (P-443)
    if (textScale > 1) expect(tester.takeException(), isNotNull);
    await tester.tap(find.text('PERFIL'));
    await tester.pump();
    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    await tester.pump();
    sfx.played.clear();
  }

  Future<void> tap(WidgetTester tester, Key key) async {
    await tester.tap(find.byKey(key));
    await tester.pump();
  }

  Future<bool> systemBack(WidgetTester tester) async {
    final handled = await tester.binding.handlePopRoute();
    await tester.pump();
    return handled;
  }

  testWidgets('abre pelo Perfil, muda na hora e fica guardado', (tester) async {
    await open(tester);
    expect(find.byType(SettingsSheet), findsNothing);
    await tap(tester, SettingsKeys.open);
    expect(find.byType(SettingsSheet), findsOneWidget);

    await tap(tester, SettingsKeys.vibration);
    await tap(tester, SettingsKeys.reduceMotion);
    expect(find.text('VIBRAÇÃO: DESLIGADO'), findsOneWidget);
    expect(find.text('REDUZIR MOVIMENTO: LIGADO'), findsOneWidget);
    // vale na hora, no app inteiro
    expect(
      MediaQuery.disableAnimationsOf(
        tester.element(find.byType(ProfileScreen)),
      ),
      isTrue,
    );
    await tap(tester, SettingsKeys.sound);

    await tester.runAsync(() => Future<void>.delayed(Duration.zero));
    final reopened = JuiceSettingsStore();
    await reopened.load();
    expect(
      reopened.current,
      const JuiceSettings(sound: false, vibration: false, reduceMotion: true),
    );

    await tap(tester, SettingsKeys.close);
    expect(find.byType(SettingsSheet), findsNothing);
    expect(find.byType(ProfileScreen), findsOneWidget);
  });

  testWidgets('tocar fora fecha; VOLTAR do sistema fecha antes de sair',
      (tester) async {
    await open(tester);
    await tap(tester, SettingsKeys.open);
    await tester.tapAt(const Offset(10, 10));
    await tester.pump();
    expect(find.byType(SettingsSheet), findsNothing);

    await tap(tester, SettingsKeys.open);
    expect(await systemBack(tester), isTrue);
    expect(find.byType(SettingsSheet), findsNothing);
    expect(find.byType(ProfileScreen), findsOneWidget);

    expect(await systemBack(tester), isTrue);
    expect(find.byType(ProfileScreen), findsNothing);
    expect(find.text('JOGAR'), findsOneWidget);
  });

  testWidgets('Som ligado: um sfx_ui por toque', (tester) async {
    await open(tester);
    var taps = 0;
    for (final key in <Key>[
      SettingsKeys.open,
      SettingsKeys.vibration,
      SettingsKeys.reduceMotion,
      SettingsKeys.close,
    ]) {
      await tap(tester, key);
      expect(sfx.sounds, List<Sfx>.filled(++taps, Sfx.ui), reason: '$key');
    }
  });

  testWidgets('Som desligado: mudo; o toque que liga já soa', (tester) async {
    await open(tester, sound: false);
    await tap(tester, SettingsKeys.open);
    await tap(tester, SettingsKeys.vibration);
    expect(sfx.sounds, isEmpty);
    await tap(tester, SettingsKeys.sound);
    expect(sfx.sounds, <Sfx>[Sfx.ui]);
    await tap(tester, SettingsKeys.sound);
    expect(sfx.sounds, <Sfx>[Sfx.ui]);
  });

  testWidgets('sentou com o sheet aberto: fecha, e a mesa abre o dela',
      (tester) async {
    await open(tester, size: const Size(540, 1000));
    await tap(tester, SettingsKeys.open);
    transport.push(snapshotFrame(1));
    await tester.pump();
    expect(find.byKey(const Key('table-screen')), findsOneWidget);
    expect(find.byType(SettingsSheet), findsNothing);
    await tap(tester, SettingsKeys.open);
    expect(find.byType(SettingsSheet), findsOneWidget);
  });

  for (final scale in <double>[1.0, 1.3]) {
    testWidgets('360x640, texto $scale: sem estouro', (tester) async {
      await open(tester, textScale: scale);
      expect(tester.takeException(), isNull);
      final gear = tester.getSize(find.byKey(SettingsKeys.open));
      expect(gear.shortestSide, greaterThanOrEqualTo(48));
      await tap(tester, SettingsKeys.open);
      expect(tester.takeException(), isNull);
      final sheet = tester.getRect(find.byType(SettingsSheet));
      expect(sheet.top, greaterThanOrEqualTo(0));
      expect(sheet.bottom, lessThanOrEqualTo(640));
    });
  }
}
